"""Linux 席位派发参数和沙箱内入口。宿主入口只从受保护的安装目录执行。"""

import asyncio
from dataclasses import dataclass
import errno
import json
import os
from pathlib import Path
import re
import stat
import sys


INSTALL = Path('/opt/cp6-seat')
SEATS = {'DEV-1', 'DEV-2', 'INTEGRATION-1'}
TASK_ID = re.compile(r'[A-Za-z0-9][A-Za-z0-9_.-]{1,79}')
NAMESPACES = ('pid', 'net', 'user', 'mnt', 'ipc', 'uts', 'cgroup')
PROTECTED_PROBES = ('codex-home', 'git-common', 'other-seat', 'dispatch-registry')
HOST_ENV = {'PATH': '/usr/bin:/bin', 'LANG': 'C.UTF-8'}


@dataclass(frozen=True)
class Dispatch:
    seat: dict
    task: dict
    mode: str
    workspace: Path
    dispatch: Path
    repositories: tuple
    other_seats: tuple
    control: Path
    data: Path


@dataclass(frozen=True)
class Mounts:
    git: Path
    objects: Path
    marker: Path
    prompt: Path
    result: Path
    auth: Path
    pg_socket: Path
    probe: Path
    codex: Path
    program: Path
    passwd: Path
    group: Path
    proxy: Path | None


def exact_directory(path):
    path = Path(path)
    if not path.is_absolute() or path.resolve() != path or not path.is_dir():
        raise ValueError('派发目录必须存在且路径不能包含链接或跳转')
    return path


def overlaps(first, second):
    return first == second or first in second.parents or second in first.parents


def validate_ports(slots):
    ranges = []
    for slot in slots:
        first, last = slot['port_range']
        pg, proxy = slot['pg_port'], slot['proxy_port']
        if not all(type(port) is int for port in (first, last, pg, proxy)) or not (
                1024 <= first <= min(pg, proxy) < max(pg, proxy) <= last <= 65535):
            raise ValueError('席位端口和保留区间无效')
        if any(first <= upper and lower <= last for lower, upper in ranges):
            raise ValueError('席位端口区间重叠')
        ranges.append((first, last))


def plan_dispatch(policy, state, slot, request):
    if slot not in SEATS or not isinstance(request, dict) or request.keys() != {'task', 'mode', 'dispatch'}:
        raise ValueError('派发请求或席位无效')
    task, mode, requested_path = (request[key] for key in ('task', 'mode', 'dispatch'))
    if (not isinstance(task, str) or not TASK_ID.fullmatch(task) or mode not in ('seat', 'review')
            or not isinstance(requested_path, str)):
        raise ValueError('派发卡号、模式或路径无效')

    validate_ports(policy['slots'])
    seat = next(seat for seat in policy['slots'] if seat['id'] == slot)
    binding = state['slots'][slot]
    if (state['schema_version'] != 2 or binding['id'] != slot or Path(binding['path']) != Path(seat['path'] or '')
            or not binding['task']):
        raise ValueError('派发席位与实时登记不符')
    record = state['tasks'][binding['task']]
    if (binding['task'] != binding['repository'] + ':' + task or record['repository'] != binding['repository']
            or record['task'] != task or record['slot'] != slot or record['status'] != 'active'
            or Path(record['workspace']) != Path(seat['path'])):
        raise ValueError('派发请求必须对应当前席位的活动任务')

    workspace = exact_directory(seat['path'])
    others = tuple(Path(item['path']).resolve() for item in policy['slots'] if item['id'] != slot)
    repositories = tuple(Path(item['path']).resolve() for item in policy['primary_checkouts'])
    runtime = policy['linux_runtime']
    control, data, dispatch_root = (exact_directory(runtime[key]) for key in ('control', 'data', 'dispatch'))
    boundaries = (workspace, *others, *repositories)
    if (any(overlaps(workspace, root) for root in (*others, *repositories))
            or any(overlaps(root, protected) for root in (dispatch_root, data, control) for protected in boundaries)
            or any(overlaps(left, right) for left, right in ((control, data), (control, dispatch_root), (data, dispatch_root)))):
        raise ValueError('派发、工作树、仓库或席位运行目录重叠')
    dispatch = dispatch_root / slot / task
    if Path(requested_path) != dispatch or exact_directory(dispatch) != dispatch:
        raise ValueError('派发路径必须是登记根目录下对应席位及卡号的目录')
    return Dispatch(seat, record, mode, workspace, dispatch, repositories, others, control, data)


def codex_arguments(mode):
    sandbox = 'workspace-write' if mode == 'seat' else 'read-only'
    return ['/cp6/codex', '--ask-for-approval', 'never', 'exec', '--sandbox', sandbox,
            '--skip-git-repo-check', '--output-last-message', '/result/RECEIPT.md', '-']


def sandbox_arguments(dispatch, paths):
    args = ['/usr/bin/bwrap', '--die-with-parent', '--new-session', '--unshare-user',
            '--unshare-pid', '--unshare-net', '--unshare-ipc', '--unshare-uts', '--unshare-cgroup',
            '--cap-drop', 'ALL', '--clearenv', '--dev', '/dev', '--proc', '/proc', '--tmpfs', '/tmp',
            '--tmpfs', '/cp6/home']
    for directory in ('/usr/bin', '/usr/lib', '/usr/share'):
        args.extend(('--ro-bind', directory, directory))
    for directory in ('/usr/lib64', '/etc/ssl/certs'):
        args.extend(('--ro-bind-try', directory, directory))
    for directory in ('bin', 'lib', 'lib64'):
        args.extend(('--symlink', f'/usr/{directory}', f'/{directory}'))
    args.extend(('--bind' if dispatch.mode == 'seat' else '--ro-bind', str(dispatch.workspace), '/work',
                 '--bind', str(paths.result), '/result'))
    readonly = {
        '/work/.git': paths.marker, '/cp6/git': paths.git, '/cp6/git/objects': paths.objects,
        '/cp6/prompt': paths.prompt, '/cp6/home/.codex/auth.json': paths.auth, '/cp6/pg': paths.pg_socket,
        '/cp6/probe': paths.probe, '/cp6/codex': paths.codex, '/cp6/program.py': paths.program,
        '/etc/passwd': paths.passwd, '/etc/group': paths.group,
    }
    if paths.proxy:
        readonly['/cp6/egress.sock'] = paths.proxy
    for target, source in readonly.items():
        args.extend(('--ro-bind', str(source), target))
    env = {**HOST_ENV, 'HOME': '/cp6/home', 'CODEX_HOME': '/cp6/home/.codex', 'TMPDIR': '/tmp',
           'GIT_DIR': '/cp6/git', 'GIT_WORK_TREE': '/work', 'GIT_CONFIG_NOSYSTEM': '1', 'GIT_OPTIONAL_LOCKS': '0',
           'PGHOST': '/cp6/pg', 'PGPORT': str(dispatch.seat['pg_port']), 'PGUSER': 'cp6_seat', 'PGDATABASE': 'cp6_dev'}
    if paths.proxy:
        env['HTTPS_PROXY'] = f"http://127.0.0.1:{dispatch.seat['proxy_port']}"
    for key, value in env.items():
        args.extend(('--setenv', key, value))
    args.extend(('--remount-ro', '/', '--chdir', '/work', '--'))
    return args


def check_mount_access(writable):
    readonly = ('/', '/usr/bin', '/work/.git', '/cp6/git', '/cp6/git/objects', '/cp6/probe',
                '/cp6/home/.codex/auth.json', '/cp6/pg', '/cp6/prompt', '/cp6/codex', '/cp6/program.py')
    if not writable:
        readonly += ('/work',)
    if not all(os.statvfs(path).f_flag & os.ST_RDONLY for path in readonly):
        raise ValueError('沙箱预检发现应只读的挂载可写')
    mutable = ('/cp6/home', '/tmp', '/result') + (('/work',) if writable else ())
    if any(os.statvfs(path).f_flag & os.ST_RDONLY for path in mutable):
        raise ValueError('沙箱预检发现必要的工作目录不可写')


def probe_isolation(host, protected, writable):
    for name in NAMESPACES:
        if os.readlink(f'/proc/self/ns/{name}') == host[name]:
            raise ValueError(f'沙箱预检未隔离 {name} 命名空间')
    # /proc/self 的链接值来自该 proc 挂载使用的 PID 命名空间。
    if os.readlink('/proc/self') != str(os.getpid()):
        raise ValueError('沙箱预检的 /proc 不属于席位 PID 命名空间')
    if any(os.path.lexists(path) for path in protected):
        raise ValueError('沙箱预检发现宿主保护路径可见')
    check_mount_access(writable)
    for name in PROTECTED_PROBES:
        attempt = Path('/cp6/probe') / name / 'must-not-exist'
        try:
            with attempt.open('xb'):
                raise ValueError(f'沙箱预检允许写入保护探针 {name}')
        except OSError as exc:
            if exc.errno not in (errno.EROFS, errno.EACCES, errno.EPERM):
                raise


def open_protected(path):
    fd = os.open(path, os.O_RDONLY | getattr(os, 'O_NOFOLLOW', 0) | getattr(os, 'O_NONBLOCK', 0))
    info = os.fstat(fd)
    if stat.S_ISREG(info.st_mode) and info.st_nlink == 1:
        return fd
    os.close(fd)
    raise ValueError('路径必须指向单链接的普通文件')


def watchdog_age(path, now):
    if path.parent.resolve() != path.parent:
        raise ValueError('看门狗拒绝链接目录')
    with os.fdopen(open_protected(path), 'rb') as file:
        return max(0, now - os.fstat(file.fileno()).st_mtime)


def postgres_arguments(policy, seat):
    root = Path(policy['linux_runtime']['data']) / seat['id']
    postgres = Path(policy['linux_runtime']['postgres_bin']) / 'postgres'
    return [str(postgres), '-D', str(root / 'pgdata'), '-c', 'listen_addresses=', '-c', f"port={seat['pg_port']}",
            '-c', f'unix_socket_directories={root / "socket"}', '-c', 'unix_socket_permissions=0700',
            '-c', f'hba_file={root / "seat_hba.conf"}', '-c', f'ident_file={root / "seat_ident.conf"}']


async def copy_stream(reader, writer):
    while data := await reader.read(65536):
        writer.write(data)
        await writer.drain()
    if writer.can_write_eof():
        writer.write_eof()


async def forward_proxy(reader, writer):
    try:
        upstream, remote = await asyncio.open_unix_connection('/cp6/egress.sock')
        transfers = [asyncio.create_task(copy_stream(reader, remote)), asyncio.create_task(copy_stream(upstream, writer))]
        try:
            await asyncio.gather(*transfers)
        finally:
            for transfer in transfers:
                transfer.cancel()
            remote.close()
    except OSError:
        # 单条代理连接失败时结束该连接，调用方按连接失败处理。
        pass
    finally:
        writer.close()


async def run_codex(mode, proxy_port):
    server = await asyncio.start_server(forward_proxy, '127.0.0.1', proxy_port) if proxy_port else None
    try:
        with open('/cp6/prompt', 'rb') as prompt:
            process = await asyncio.create_subprocess_exec(*codex_arguments(mode), stdin=prompt)
            return await process.wait()
    finally:
        if server:
            server.close()
            await server.wait_closed()


def trusted_file(path):
    if path.resolve(strict=True) != path:
        raise ValueError('可信安装路径不能包含链接')
    for part in (path, *path.parents):
        info = part.stat()
        if info.st_uid != 0 or info.st_mode & 0o022:
            raise ValueError('可信安装路径必须归 root 且普通用户不可写')
    if not path.is_file():
        raise ValueError('可信入口必须是普通文件')


def main():
    program = Path(__file__)
    if program == Path('/cp6/program.py'):
        action, payload = sys.argv[1:]
        if action == 'probe':
            probe_isolation(**json.loads(payload))
            return 0
        if action == 'run':
            mode, port = json.loads(payload)
            return asyncio.run(run_codex(mode, port))
        raise ValueError('沙箱内入口无效')
    if program != INSTALL / 'linux_seat.py' or os.getuid() == 0:
        raise ValueError('仅允许非 root 用户执行可信安装目录中的 Linux 席位入口')
    for name in ('linux_seat.py', 'linux_runtime.py', 'registry_config.py', 'process_scan.py', 'registry.json'):
        trusted_file(INSTALL / name)
    # -I 禁用用户路径。只在核实安装目录后导入宿主模块。
    sys.path.insert(0, str(INSTALL))
    import linux_runtime
    return linux_runtime.main(sys.argv[1:])


if __name__ == '__main__':
    try:
        sys.exit(main())
    except (OSError, ValueError, RuntimeError, KeyError) as exc:
        print(str(exc), file=sys.stderr)
        sys.exit(2)
