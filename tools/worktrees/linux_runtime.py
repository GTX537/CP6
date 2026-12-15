"""仅在宿主用户服务中准备派发、每席位 PostgreSQL、巡检和备份。"""

import datetime
import gzip
import json
import os
from pathlib import Path
import re
import stat
import subprocess
import sys
import tempfile
import time

import linux_seat as seat
import process_scan
import registry_config


PG_SETUP_SQL = """CREATE ROLE cp6_seat LOGIN CREATEDB NOSUPERUSER NOCREATEROLE NOREPLICATION NOBYPASSRLS;
CREATE DATABASE cp6_dev OWNER cp6_seat;
SELECT 'CP6_SEAT_ROLE_READY' AS verified WHERE EXISTS (SELECT 1 FROM pg_roles WHERE rolname='cp6_seat' AND rolcanlogin AND rolcreatedb AND NOT (rolsuper OR rolcreaterole OR rolreplication OR rolbypassrls)) AND EXISTS (SELECT 1 FROM pg_database WHERE datname='cp6_dev' AND pg_get_userbyid(datdba)='cp6_seat');
"""


def checked_file(path, kind=stat.S_ISREG, private=False):
    seat.exact_directory(path.parent)
    info = path.lstat()
    if not kind(info.st_mode) or info.st_nlink != 1:
        raise ValueError('宿主入口拒绝链接或类型不符的文件')
    if private and (info.st_uid != os.getuid() or info.st_mode & 0o077):
        raise ValueError('席位专用文件权限应仅限当前用户')
    return path


def read_file(path, limit=65536):
    checked_file(path)
    with os.fdopen(seat.open_protected(path), 'rb') as file:
        contents = file.read(limit + 1)
    if len(contents) > limit:
        raise ValueError('宿主登记超过读取上限')
    return contents


def private_directory(path):
    path = seat.exact_directory(path)
    info = path.stat()
    if info.st_uid != os.getuid() or info.st_mode & 0o077:
        raise ValueError('席位宿主目录权限应仅限当前用户')
    return path


def active_unit(name):
    unit = process_scan.systemd_unit(name, os.getuid())
    if (not unit or unit.main_pid != os.getpid() or unit.invocation != os.environ.get('INVOCATION_ID')
            or process_scan.read_cgroup(Path('/proc/self')) != unit.cgroup):
        raise ValueError('必须由已登记的 systemd 用户服务启动')
    return unit


def git_common(policy, repository):
    checkout = next(item for item in policy['primary_checkouts'] if item['repository'] == repository)
    return seat.exact_directory(Path(checkout['path']) / '.git')


def state_file(policy):
    return git_common(policy, 'CP6') / 'cp6-workspaces/state.json'


def linked_metadata(workspace, common):
    pointer = read_file(workspace / '.git').decode().rstrip('\n')
    if not pointer.startswith('gitdir: ') or '\n' in pointer:
        raise ValueError('席位应是由总控登记的 Git 工作树')
    metadata = (workspace / pointer.removeprefix('gitdir: ')).resolve()
    if metadata.parent != common / 'worktrees' or seat.exact_directory(metadata) != metadata:
        raise ValueError('席位 Git 元数据不归属当前仓库')
    backlink = read_file(metadata / 'gitdir').decode().rstrip('\n')
    shared = read_file(metadata / 'commondir').decode().rstrip('\n')
    if (metadata / backlink).resolve() != workspace / '.git' or (metadata / shared).resolve() != common:
        raise ValueError('席位 Git 元数据归属不一致')
    return metadata


def git_revision(task, common, metadata):
    head = read_file(metadata / 'HEAD').decode().strip()
    if task['branch']:
        ref = 'refs/heads/codex/' + task['task'].lower()
        if task['branch'] != ref.removeprefix('refs/heads/') or head != f'ref: {ref}':
            raise ValueError('席位 Git 分支与登记不符')
    else:
        if not re.fullmatch(r'[0-9a-f]{40}', head) or task.get('source') != head:
            raise ValueError('席位验证提交与登记不符')
        ref = head
    response = subprocess.run(['/usr/bin/git', '--git-dir', str(common), 'rev-parse', '--verify', ref + '^{commit}'],
                              env={**seat.HOST_ENV, 'HOME': '/nonexistent', 'GIT_CONFIG_NOSYSTEM': '1'},
                              stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, text=True, timeout=20, check=False)
    revision = response.stdout.strip()
    if response.returncode or not re.fullmatch(r'[0-9a-f]{40}', revision):
        raise ValueError('无法核实席位 Git 提交')
    return revision


def reject_tree_error(error):
    raise error


def check_worktree(workspace):
    with open('/proc/self/mountinfo', encoding='utf-8') as stream:
        for line in stream:
            mount = re.sub(r'\\([0-7]{3})', lambda part: chr(int(part[1], 8)), line.split()[4])
            if workspace in Path(mount).parents:
                raise ValueError('席位工作树不能包含子挂载')
    # bind 会公开目录下已有的路径型 socket、特殊文件及共享硬链接。
    for parent, dirs, files in os.walk(workspace, followlinks=False, onerror=reject_tree_error):
        for name in (*dirs, *files):
            info = (Path(parent) / name).lstat()
            if stat.S_ISREG(info.st_mode) and info.st_nlink == 1:
                continue
            if not (stat.S_ISDIR(info.st_mode) or stat.S_ISLNK(info.st_mode)):
                raise ValueError('席位工作树包含特殊文件或共享硬链接')


def git_view(path, head, metadata):
    path.mkdir()
    (path / 'objects').mkdir()
    (path / 'refs').mkdir()
    (path / 'HEAD').write_text(head + '\n', encoding='ascii')
    (path / 'config').write_text('[core]\n\trepositoryFormatVersion = 0\n\tbare = false\n'
                                 '\tfsmonitor = false\n\thooksPath = /dev/null\n', encoding='ascii')
    # 读取索引原件供只读比较，翻取同一工作树自己的 split-index 文件。
    for index in (metadata / 'index', *metadata.glob('sharedindex.*')):
        if index.exists():
            (path / index.name).write_bytes(read_file(index, 128 * 1024 * 1024))


def launch(policy, slot):
    import pwd

    invocation = active_unit(f'cp6-seat@{slot}.service').invocation
    control = private_directory(Path(policy['linux_runtime']['control']))
    request = json.loads(read_file(control / 'requests' / f'{slot}.json'))
    state = json.loads(read_file(state_file(policy), 64 * 1024 * 1024))
    plan = seat.plan_dispatch(policy, state, slot, request)
    prompt = checked_file(plan.dispatch / 'PROMPT.md')
    auth = checked_file(control / 'credentials' / slot / 'auth.json', private=True)
    proxy = control / 'proxy' / f'{slot}.sock'
    if proxy.exists() or proxy.is_symlink():
        checked_file(proxy, kind=stat.S_ISSOCK, private=True)
    else:
        proxy = None
    codex = seat.INSTALL / 'bin/codex'
    seat.trusted_file(codex)
    common = git_common(policy, plan.task['repository'])
    metadata = linked_metadata(plan.workspace, common)
    head = git_revision(plan.task, common, metadata)
    objects = seat.exact_directory(common / 'objects')
    check_worktree(plan.workspace)
    pg_socket = private_directory(plan.data / slot / 'socket')
    checked_file(pg_socket / f".s.PGSQL.{plan.seat['pg_port']}", kind=stat.S_ISSOCK, private=True)
    if process_scan.systemd_unit(f'cp6-pg@{slot}.service', os.getuid()) is None:
        raise ValueError('当前席位的 PostgreSQL 用户服务未就绪')

    # 完成请求、席位、路径、Git 和服务校验后，才为当前启动实例创建专用目录。
    log_root = private_directory(control / 'runs' / slot)
    output = private_directory(plan.dispatch) / invocation
    run = log_root / invocation
    run.mkdir(mode=0o700)
    output.mkdir(mode=0o700)
    git = run / 'git'
    git_view(git, head, metadata)
    marker = run / 'gitfile'
    marker.write_text('gitdir: /cp6/git\n', encoding='ascii')
    probe = run / 'probe'
    probe.mkdir()
    for name in seat.PROTECTED_PROBES:
        (probe / name).mkdir()
    user = pwd.getpwuid(os.getuid())
    passwd, group = run / 'passwd', run / 'group'
    passwd.write_text(f'{user.pw_name}:x:{user.pw_uid}:{user.pw_gid}:CP6:/cp6/home:/bin/sh\n', encoding='utf-8')
    group.write_text(f'{user.pw_name}:x:{user.pw_gid}:\n', encoding='utf-8')
    paths = seat.Mounts(git, objects, marker, prompt, output, auth, pg_socket, probe, codex,
                        seat.INSTALL / 'linux_seat.py', passwd, group, proxy)
    bwrap = seat.sandbox_arguments(plan, paths) + ['/usr/bin/python3', '-I', '-B', '/cp6/program.py']
    protected = [Path(user.pw_dir) / '.codex', Path(user.pw_dir) / '.cache', common, control,
                 *plan.other_seats, *plan.repositories, Path(f'/run/user/{user.pw_uid}'), plan.data]
    check = {'host': {name: os.readlink(f'/proc/self/ns/{name}') for name in seat.NAMESPACES},
             'protected': [str(path) for path in protected], 'writable': plan.mode == 'seat'}
    port = plan.seat['proxy_port'] if proxy else None
    return run_sandbox(bwrap, check, plan.mode, port, run / 'console.log')


def run_sandbox(bwrap, check, mode, proxy_port, log):
    with log.open('xb') as console:
        preflight = subprocess.run([*bwrap, 'probe', json.dumps(check)], env=seat.HOST_ENV, stdin=subprocess.DEVNULL,
                                   stdout=console, stderr=subprocess.STDOUT, timeout=30, check=False)
        if preflight.returncode:
            raise ValueError('席位沙箱预检拒绝启动，检查当前实例的宿主日志')
        print('席位预检通过', file=sys.stderr, flush=True)
        result = subprocess.run([*bwrap, 'run', json.dumps([mode, proxy_port])], env=seat.HOST_ENV,
                                stdin=subprocess.DEVNULL, stdout=console, stderr=subprocess.STDOUT, check=False)
    return result.returncode


def postgres(policy, slot):
    import pwd

    active_unit(f'cp6-pg@{slot}.service')
    config = next(item for item in policy['slots'] if item['id'] == slot)
    root = private_directory(Path(policy['linux_runtime']['data']) / slot)
    if ',' in str(root):
        raise ValueError('PostgreSQL socket 路径不能包含逗号')
    private_directory(root / 'socket')
    pgdata = root / 'pgdata'
    argv = seat.postgres_arguments(policy, config)
    initdb = Path(argv[0]).with_name('initdb')
    seat.trusted_file(initdb)
    seat.trusted_file(Path(argv[0]))
    hba, ident = pg_access_rules(pwd.getpwuid(os.getuid()).pw_name)
    if not pgdata.exists():
        if pgdata.is_symlink():
            raise ValueError('席位数据目录不能是链接')
        stage = Path(tempfile.mkdtemp(prefix='pg-init-', dir=root))
        subprocess.run([str(initdb), '-D', str(stage), '--username=cp6_cluster_admin', '--encoding=UTF8', '--locale=C.UTF-8',
                        '--auth-local=peer', '--auth-host=reject'], env=seat.HOST_ENV, check=True)
        setup = subprocess.run([argv[0], '--single', '-D', str(stage), 'postgres'], input=PG_SETUP_SQL,
                               env=seat.HOST_ENV, text=True, capture_output=True, check=False)
        if setup.returncode or not re.search(r'verified\s*=\s*"CP6_SEAT_ROLE_READY"', setup.stdout):
            raise ValueError('无法确认席位 PostgreSQL 最小权限角色和开发库')
        stage.rename(pgdata)
    private_directory(pgdata)
    if read_file(pgdata / 'PG_VERSION', 32).strip() != b'18':
        raise ValueError('席位 PostgreSQL 数据版本不符')
    for filename, rules in (('seat_hba.conf', hba), ('seat_ident.conf', ident)):
        with tempfile.NamedTemporaryFile(mode='w', encoding='utf-8', dir=root, delete=False) as temporary:
            temporary.write(rules)
        Path(temporary.name).replace(root / filename)
    os.execve(argv[0], argv, seat.HOST_ENV)


def pg_access_rules(user):
    if not re.fullmatch(r'[A-Za-z_][A-Za-z0-9_.-]*\$?', user) or user in {'all', 'sameuser', 'samerole'}:
        raise ValueError('无法为当前宿主用户名生成席位 peer 规则')
    return 'local all cp6_seat peer map=cp6_seat_local\nlocal all all reject\n', f'cp6_seat_local {user} cp6_seat\n'


def watchdog(policy, slot):
    active_unit(f'cp6-seat-watchdog@{slot}.service')
    running = process_scan.systemd_unit(f'cp6-seat@{slot}.service', os.getuid())
    if running:
        control = private_directory(Path(policy['linux_runtime']['control']))
        log = control / 'runs' / slot / running.invocation / 'console.log'
        try:
            age = seat.watchdog_age(log, time.time())
        except FileNotFoundError:
            print(f'{slot} 当前启动实例尚无日志')
        else:
            if age > 900:
                print(f'{slot} 当前启动实例超过 15 分钟无日志更新')
    return 0


def backup(policy):
    active_unit('cp6-seat-backup.service')
    control = private_directory(Path(policy['linux_runtime']['control']))
    target = private_directory(control / 'backups')
    state = state_file(policy)
    contents = read_file(state, 64 * 1024 * 1024)
    stamp = datetime.datetime.now(datetime.timezone.utc).strftime('%Y%m%dT%H%M%SZ')
    with tempfile.NamedTemporaryFile(dir=target, prefix='.backup-', delete=False) as temporary:
        staging = Path(temporary.name)
        try:
            with gzip.GzipFile(fileobj=temporary, mode='wb') as archive:
                archive.write(contents)
            temporary.flush()
            os.fsync(temporary.fileno())
            os.link(staging, target / f'state-{stamp}.json.gz')
        finally:
            staging.unlink()
    return 0


def main(args):
    policy = registry_config.load(seat.INSTALL / 'registry.json')
    if (policy['schema_version'] != 3 or policy['current_platform'] != 'linux'
            or not policy.get('linux_runtime')):
        raise ValueError('用户服务须使用 schema 3 的 Linux 席位登记')
    if args == ['backup']:
        return backup(policy)
    commands = {'launch': launch, 'postgres': postgres, 'watchdog': watchdog}
    if len(args) != 2 or args[0] not in commands:
        raise ValueError('用户服务入口或席位无效')
    registry_config.registered_seat(policy, args[1])
    return commands[args[0]](policy, args[1])
