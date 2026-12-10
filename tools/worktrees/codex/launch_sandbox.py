"""生成 Linux 派发挂载，并由 bwrap 运行 Codex。"""
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile


BWRAP = '/usr/bin/bwrap'


def checked_path(path):
    path = Path(path)
    if not path.is_absolute() or path != path.resolve() or path == Path('/'):
        raise ValueError(f'沙箱路径须为规范绝对路径：{path}')
    return path


def mount_arguments(writable_paths, hidden_paths, seat, tmp):
    writable = [checked_path(path) for path in writable_paths]
    hidden = {Path(path) for path in hidden_paths}
    if any(not path.is_absolute() or path != Path(os.path.normpath(path)) or path.parent == Path('/')
           for path in hidden):
        raise ValueError('隐藏项须为非根目录下的规范绝对路径')
    if any(path in hidden for mask in hidden for path in mask.parents):
        raise ValueError('隐藏项不可互为祖先')
    parents = {checked_path(path.parent) for path in hidden}
    for path in writable:
        if any(path.is_relative_to(mask) or mask.is_relative_to(path)
               for mask in hidden | {Path('/tmp'), Path('/dev'), Path('/proc')}):
            raise ValueError(f'沙箱可写目录与隐藏项或保留挂载重叠：{path}')

    args = ['--die-with-parent', '--ro-bind', '/', '/', '--dev', '/dev', '--proc', '/proc']
    ordered_parents = sorted(parents, key=lambda path: (len(path.parts), str(path)))
    for parent in ordered_parents:
        # 在父目录投影可见项，使隐藏项本身也无法 stat。
        args.extend(('--tmpfs', str(parent)))
        if not parent.exists():
            continue
        for entry in sorted(parent.iterdir()):
            if entry in hidden or entry in parents:
                continue
            if entry.is_symlink():
                args.extend(('--symlink', os.readlink(entry), str(entry)))
            else:
                args.extend(('--ro-bind', str(entry), str(entry)))

    for path in dict.fromkeys(writable):
        args.extend(('--bind', str(path), str(path)))
    args.extend(('--bind', str(tmp), '/tmp'))
    for parent in reversed(ordered_parents):
        args.extend(('--remount-ro', str(parent)))
    args.extend(('--chdir', str(seat)))
    return args


def open_log(path):
    # 原子换入普通文件，避免派发目录中的旧软链接影响宿主日志写入。
    stream = tempfile.NamedTemporaryFile(dir=path.parent, prefix='.codex-run.', delete=False)
    try:
        os.replace(stream.name, path)
    except OSError:
        stream.close()
        Path(stream.name).unlink(missing_ok=True)
        raise
    return stream


def run(dispatch, model, effort, serialized_mounts, session):
    dispatch = Path(dispatch)
    done = dispatch / 'run.done'
    done.unlink(missing_ok=True)
    last = dispatch / 'codex-last.txt'
    open_log(last).close()

    command = ['codex', 'exec']
    if session:
        command.extend(('resume', session))
    command.extend(('-m', model, '-c', f'model_reasoning_effort={effort}',
                    '-c', 'service_tier=default', '--dangerously-bypass-approvals-and-sandbox'))
    if not session:
        command.extend(('--skip-git-repo-check', '-C', os.getcwd()))
    command.extend(('--json', '-o', str(last), '-'))
    # 提示词在隔离之后打开。bwrap 挂载失败时不会执行内层命令。
    bootstrap = ['--', '/bin/bash', '-c', 'prompt=$1; shift; exec "$@" < "$prompt"',
                 'cp6-codex', str(dispatch / 'prompt.md')]
    with open_log(dispatch / 'codex-run.jsonl') as stdout, open_log(dispatch / 'codex-run.err') as stderr:
        try:
            result = subprocess.run([BWRAP, *json.loads(serialized_mounts), *bootstrap, *command],
                                    stdout=stdout, stderr=stderr)
            code = result.returncode
            if code < 0:
                code = 128 - code
        except OSError:
            stderr.write('无法启动外层 bwrap，派发已拒绝。\n'.encode())
            code = 2
    with tempfile.NamedTemporaryFile(dir=dispatch, prefix='.run.done.', delete=False) as marker:
        marker.write(f'{code}\n'.encode())
    os.replace(marker.name, done)
    return code


def plan(slot_id, dispatch, common):
    sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
    import registry

    policy = registry.load(registry.default_path())
    settings = registry.shell_settings(policy, slot_id, 'launch')
    if 'sandbox' not in policy:
        raise ValueError('当前主机未登记 Linux 派发隔离')
    seat = Path(settings['seat_path'])
    tmp = Path(settings['CP6_SEAT_TMP'])
    common = checked_path(common)
    known_common_dirs = {Path(root['path']) / '.git' for root in policy['primary_checkouts']}
    if common not in known_common_dirs:
        raise ValueError(f'席位 Git 公共目录未登记：{common}')
    writable = [Path(path) for path in policy['sandbox']['writable_paths']]
    hidden = [path.replace('{uid}', str(os.getuid())) for path in policy['sandbox']['hidden_paths']]
    args = mount_arguments([seat, common, Path(dispatch), tmp, *writable], hidden, seat, tmp)
    for path in [tmp, *writable]:
        path.mkdir(parents=True, exist_ok=True)
    print(json.dumps(args, ensure_ascii=False))


if __name__ == '__main__':
    try:
        if sys.argv[1] == 'plan':
            plan(*sys.argv[2:])
        elif sys.argv[1] == 'run':
            sys.exit(run(*sys.argv[2:]))
        else:
            sys.exit('未知的 Linux 派发操作')
    except (OSError, RuntimeError, ValueError) as exc:
        sys.exit(str(exc))
