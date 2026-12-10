"""生成 Linux 派发挂载，并由 bwrap 运行 Codex。"""
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import registry
import unit_records

BWRAP = '/usr/bin/bwrap'


def checked_path(path):
    path = Path(path)
    if not path.is_absolute() or path != path.resolve() or path == Path('/'):
        raise ValueError(f'沙箱路径须为规范绝对路径：{path}')
    return path


def mount_arguments(writable_paths, hidden_paths, workdir, tmp, read_only_paths=(), *, allow_tmp_children=False):
    writable = [checked_path(path) for path in writable_paths]
    hidden = {Path(path) for path in hidden_paths}
    if any(not path.is_absolute() or path != Path(os.path.normpath(path)) or path.parent == Path('/')
           for path in hidden):
        raise ValueError('隐藏项须为非根目录下的规范绝对路径')
    if any(path in hidden for mask in hidden for path in mask.parents):
        raise ValueError('隐藏项不可互为祖先')
    parents = {checked_path(path.parent) for path in hidden}
    virtual_tmp = Path('/tmp')
    for path in writable:
        if any(path.is_relative_to(mask) or mask.is_relative_to(path)
               for mask in hidden | {Path('/dev'), Path('/proc')}):
            raise ValueError(f'沙箱可写目录与隐藏项或保留挂载重叠：{path}')
        if virtual_tmp.is_relative_to(path) or (path.is_relative_to(virtual_tmp) and not allow_tmp_children):
            raise ValueError(f'沙箱可写目录与隐藏项或保留挂载重叠：{path}')

    args = ['--die-with-parent', '--ro-bind', '/', '/', '--dev', '/dev', '--unshare-pid', '--proc', '/proc']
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

    writable = list(dict.fromkeys(writable))
    for path in writable:
        if not path.is_relative_to(virtual_tmp):
            args.extend(('--bind', str(path), str(path)))
    args.extend(('--bind', str(tmp), str(virtual_tmp)))
    # 非席位工作目录可位于宿主 /tmp 的子目录，须在私有 /tmp 上恢复这些入口。
    for path in writable:
        if path.is_relative_to(virtual_tmp):
            args.extend(('--bind', str(path), str(path)))
    for path in read_only_paths:
        args.extend(('--ro-bind', str(path), str(path)))
    for parent in reversed(ordered_parents):
        args.extend(('--remount-ro', str(parent)))
    args.extend(('--chdir', str(workdir)))
    return args


def preflight(mounts, allow_shared, reason):
    if '--unshare-pid' not in mounts:
        raise ValueError('派发预检必须从独立 PID 挂载开始')
    isolated = subprocess.run([BWRAP, *mounts, '--', '/bin/true'], capture_output=True, text=True)
    if isolated.returncode == 0:
        return dict(mounts=mounts, shared_pid=False, shared_pid_reason=None)

    failure = isolated.stderr.strip() or f'退出码 {isolated.returncode}'
    reason = reason.strip()
    if allow_shared != '1' or not reason:
        raise RuntimeError('独立 PID 沙箱预检失败，派发已拒绝。共享模式须设置 '
                           'CP6_SANDBOX_ALLOW_SHARED_PID=1 和非空 CP6_SANDBOX_SHARED_PID_REASON。\n'
                           + failure)

    shared_mounts = [arg for arg in mounts if arg != '--unshare-pid']
    shared = subprocess.run([BWRAP, *shared_mounts, '--', '/bin/true'], capture_output=True, text=True)
    if shared.returncode:
        detail = shared.stderr.strip() or f'退出码 {shared.returncode}'
        raise RuntimeError(f'共享 PID 沙箱预检失败，派发已拒绝。\n{detail}')
    print('警告：独立 PID 沙箱预检失败，按显式授权使用共享 PID。', file=sys.stderr)
    return dict(mounts=shared_mounts, shared_pid=True, shared_pid_reason=reason)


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


def write_run_script(path, shared_pid, reason):
    # 理由按 JSON 编码为一行注释。该脚本仅在已建立的 bwrap 中执行。
    header = f'# shared_pid={json.dumps(shared_pid)}\n# shared_pid_reason={json.dumps(reason, ensure_ascii=False)}\n'
    with open_log(path) as script:
        script.write(f'#!/bin/bash\n{header}set -euo pipefail\nprompt=$1\nshift\nexec "$@" < "$prompt"\n'.encode())


def run(dispatch, model, effort, serialized_plan, session, units_directory, unit, slot_id):
    pid_plan = json.loads(serialized_plan)
    mounts = pid_plan['mounts']
    shared_pid = pid_plan['shared_pid']
    reason = pid_plan['shared_pid_reason']
    if (not isinstance(shared_pid, bool) or shared_pid == ('--unshare-pid' in mounts)
            or (shared_pid and not (isinstance(reason, str) and reason.strip()))):
        raise ValueError('PID 挂载方案与派发登记不一致')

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
    script = dispatch / 'run.sh'
    bootstrap = ['--', '/bin/bash', str(script), str(dispatch / 'prompt.md')]
    with open_log(dispatch / 'codex-run.jsonl') as stdout, open_log(dispatch / 'codex-run.err') as stderr:
        try:
            write_run_script(script, shared_pid, reason)
            unit_records.write(Path(units_directory), unit, slot_id or None, dispatch,
                               shared_pid=shared_pid, shared_pid_reason=reason)
        except (OSError, ValueError) as exc:
            stderr.write(f'无法保存派发记录，派发已拒绝：{exc}\n'.encode())
            code = 2
        else:
            try:
                result = subprocess.run([BWRAP, *mounts, *bootstrap, *command], stdout=stdout, stderr=stderr)
                code = result.returncode if result.returncode >= 0 else 128 - result.returncode
            except OSError:
                stderr.write('无法启动外层 bwrap，派发已拒绝。\n'.encode())
                code = 2
    with tempfile.NamedTemporaryFile(dir=dispatch, prefix='.run.done.', delete=False) as marker:
        marker.write(f'{code}\n'.encode())
    os.replace(marker.name, done)
    return code


def protected_checkout_paths(policy):
    paths = [root['path'] for root in policy['primary_checkouts']]
    paths.extend(seat[key] for seat in policy['slots'] for key in ('path', 'replacement_path') if key in seat)
    paths.extend(policy.get('coordinator_trees', ()))
    paths.extend(policy.get('scan_containers', ()))
    return {Path(path).resolve() for path in paths}


def git_boundary(path):
    return (path / '.git').exists() or (
        (path / 'HEAD').is_file() and (path / 'objects').is_dir() and (path / 'refs').is_dir()
    )


def require_review_paths(scratch_paths, protected):
    for path in scratch_paths:
        if any(path.is_relative_to(repo) or repo.is_relative_to(path) for repo in protected):
            raise ValueError(f'非席位派发可写目录与仓库或席位重叠：{path}')
        if any(git_boundary(parent) for parent in (path, *path.parents)):
            raise ValueError(f'非席位派发目录位于 Git 仓库内：{path}')
        for root, _, _ in os.walk(path):
            if git_boundary(Path(root)):
                raise ValueError(f'非席位派发目录包含 Git 仓库：{root}')


def prepare_mounts(policy, slot_id, dispatch, workdir, common):
    if 'sandbox' not in policy:
        raise ValueError('当前主机未登记 Linux 派发隔离')
    workdir = checked_path(workdir)
    dispatch = checked_path(dispatch)
    caches = [checked_path(path) for path in policy['sandbox']['writable_paths']]
    hidden = [path.replace('{uid}', str(os.getuid())) for path in policy['sandbox']['hidden_paths']]
    if slot_id:
        settings = registry.shell_settings(policy, slot_id, 'launch')
        if workdir != Path(settings['seat_path']):
            raise ValueError(f'工作目录与席位登记不一致：{workdir}')
        common = checked_path(common)
        if common not in {Path(root['path']) / '.git' for root in policy['primary_checkouts']}:
            raise ValueError(f'席位 Git 公共目录未登记：{common}')
        tmp = Path(settings['CP6_SEAT_TMP'])
        args = mount_arguments([workdir, common, dispatch, tmp, *caches], hidden, workdir, tmp)
    else:
        tmp = dispatch / 'tmp'
        protected = protected_checkout_paths(policy)
        read_only = sorted(path for path in protected if path.exists()
                           and any(path.is_relative_to(cache) for cache in caches))
        scratch = [workdir, dispatch]
        args = mount_arguments([*scratch, tmp, *caches], hidden, workdir, tmp, read_only, allow_tmp_children=True)
        require_review_paths(scratch, protected)
    for path in [tmp, *caches]:
        path.mkdir(parents=True, exist_ok=True)
    return args


def plan(slot_id, dispatch, workdir, common):
    policy = registry.load(registry.default_path())
    args = prepare_mounts(policy, slot_id, dispatch, workdir, common)
    print(json.dumps(args, ensure_ascii=False))


if __name__ == '__main__':
    try:
        if sys.argv[1] == 'plan':
            plan(*sys.argv[2:])
        elif sys.argv[1] == 'preflight':
            pid_plan = preflight(json.loads(sys.argv[2]), *sys.argv[3:])
            print(json.dumps(pid_plan, ensure_ascii=False))
        elif sys.argv[1] == 'run':
            sys.exit(run(*sys.argv[2:]))
        else:
            sys.exit('未知的 Linux 派发操作')
    except (OSError, RuntimeError, ValueError) as exc:
        sys.exit(str(exc))
