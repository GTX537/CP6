"""按 UID 和当前用户单元的 cgroup 识别 Linux 席位进程。"""

from dataclasses import dataclass
import os
from pathlib import Path, PurePosixPath
import posixpath
import re
import subprocess

from registry_config import LINUX_SEATS, validate_seat_ids


SERVICE = re.compile(r'cp6-(?:seat|pg)@(' + '|'.join(map(re.escape, sorted(LINUX_SEATS))) + r')\.service')
SSH_AGENT_CGROUP = '/user.slice/user-{uid}.slice/user@{uid}.service/app.slice/ssh-agent.service'
INVOCATION = re.compile(r'(?!0{32})[0-9a-f]{32}')
CMDLINE_LIMIT = 64 * 1024
MISSING_LINK = object()


@dataclass(frozen=True)
class Unit:
    name: str
    cgroup: str
    main_pid: int
    invocation: str
    state: str


def systemd_unit(name, uid):
    runtime = f'/run/user/{uid}'
    result = subprocess.run(
        ['/usr/bin/systemctl', '--user', 'show', '--property=Id,ActiveState,MainPID,InvocationID,ControlGroup', name],
        env={'PATH': '/usr/bin:/bin', 'LANG': 'C', 'XDG_RUNTIME_DIR': runtime,
             'DBUS_SESSION_BUS_ADDRESS': f'unix:path={runtime}/bus'},
        capture_output=True, text=True, encoding='utf-8', timeout=5,
    )
    if result.returncode:
        return None
    fields = dict(line.split('=', 1) for line in result.stdout.splitlines() if '=' in line)
    if (fields.get('Id') != name or fields.get('ActiveState') not in {'active', 'activating', 'deactivating'}
            or not INVOCATION.fullmatch(fields.get('InvocationID', ''))
            or not fields.get('MainPID', '').isdecimal() or int(fields['MainPID']) <= 0):
        return None
    cgroup = fields.get('ControlGroup', '')
    if not cgroup.startswith(f'/user.slice/user-{uid}.slice/user@{uid}.service/') or PurePosixPath(cgroup).name != name:
        return None
    return Unit(name, cgroup, int(fields['MainPID']), fields['InvocationID'], fields['ActiveState'])


def read_cgroup(process):
    with (process / 'cgroup').open(encoding='utf-8') as stream:
        return next((line[3:].rstrip('\n') for line in stream if line.startswith('0::/')), '')


def process_uid(process):
    # 内核可把不可转储进程的 /proc 目录属主标成 root，身份应取进程的有效 UID。
    with (process / 'status').open(encoding='utf-8', errors='replace') as stream:
        for line in stream:
            if line.startswith('Uid:'):
                fields = line.split()
                if len(fields) == 5:
                    return int(fields[2])
    raise ValueError('无法核对进程 UID')


def read_cmdline(path):
    with path.open('rb') as stream:
        data = stream.read(CMDLINE_LIMIT + 1)
    if len(data) > CMDLINE_LIMIT:
        raise ValueError('参数超过扫描上限')
    return (os.fsdecode(item) for item in data.split(b'\0') if item)


def link(path, *, allow_permission_error=False):
    try:
        return os.readlink(path).removesuffix(' (deleted)')
    except FileNotFoundError:
        return MISSING_LINK
    except PermissionError:
        if not allow_permission_error:
            raise
        return None


def process_disappeared(process):
    try:
        process.stat()
    except FileNotFoundError:
        return True
    except OSError:
        pass
    return False


def is_single_threaded_zombie(process):
    try:
        tail = (process / 'stat').read_bytes().rpartition(b') ')[2]
    except OSError:
        return False
    fields = tail.split()
    # comm 可含右括号。最后一个分隔符之后始于字段 3，字段 20 是线程组总数。
    return len(fields) > 17 and fields[0] == b'Z' and fields[17] == b'1'


def inside(path, root):
    return bool(path) and (path == root or path.startswith(root + '/'))


def linux_matches(seats, proc_root=Path('/proc'), *, uid=None, owner=None, excluded=None, unit_query=None):
    # 盘点还会用目录的绝对路径作为键，检查主目录和未登记工作树的进程。
    validate_seat_ids((key for key in seats if not posixpath.isabs(key)), LINUX_SEATS)
    uid = os.getuid() if uid is None else uid
    ssh_agent_cgroup = SSH_AGENT_CGROUP.format(uid=uid)
    login_cgroup = re.compile(
        rf'/user\.slice/user-{uid}\.slice/(?:session-[0-9]+\.scope|user@{uid}\.service/init\.scope)'
    )
    owner = owner or process_uid
    excluded = {os.getpid(), os.getppid()} if excluded is None else excluded
    unit_query = unit_query or (lambda name: systemd_unit(name, uid))
    roots = {key: posixpath.normpath(path) for key, path in seats.items()}
    matches = {key: [] for key in seats}
    errors = []
    units = {}
    for process in sorted(proc_root.iterdir(), key=lambda path: path.name):
        if not process.name.isascii() or not process.name.isdecimal() or int(process.name) in excluded:
            continue
        pid = int(process.name)
        try:
            if owner(process) != uid:
                continue
            cgroup = read_cgroup(process)
            if not cgroup:
                errors.append(pid)
                continue
            services = [component for component in PurePosixPath(cgroup).parts if SERVICE.fullmatch(component)]
            if services:
                service = services[0]
                slot = SERVICE.fullmatch(service)[1]
                if service not in units:
                    unit = unit_query(service)
                    units[service] = unit if (unit and unit.name == service and INVOCATION.fullmatch(unit.invocation)
                                              and owner(proc_root / str(unit.main_pid)) == uid
                                              and read_cgroup(proc_root / str(unit.main_pid)) == unit.cgroup) else None
                unit = units[service]
                if not unit or not inside(cgroup, unit.cgroup):
                    errors.append(pid)
                    continue
                slots = [slot] if slot in matches else []
            else:
                is_ssh_agent = cgroup == ssh_agent_cgroup
                allow_permission_error = is_ssh_agent or login_cgroup.fullmatch(cgroup) is not None
                cwd = link(process / 'cwd', allow_permission_error=allow_permission_error)
                executable = link(process / 'exe', allow_permission_error=allow_permission_error)
                missing_link = cwd is MISSING_LINK or executable is MISSING_LINK
                permission_denied = cwd is None or executable is None
                cwd = '' if cwd is MISSING_LINK else cwd
                executable = '' if executable is MISSING_LINK else executable
                slots = {slot for slot, root in roots.items() if inside(cwd, root) or inside(executable, root)}
                # 宿主 ssh-agent 不可转储。仅豁免精确用户单元的权限拒绝，保留可读的席位证据。
                if is_ssh_agent and permission_denied and not missing_link and not slots:
                    continue
                if missing_link and not slots and is_single_threaded_zombie(process):
                    continue
                # 仍用可读链接和命令行参数确认席位归属。
                if permission_denied or len(slots) < len(roots):
                    for argument in read_cmdline(process / 'cmdline'):
                        path = argument.partition('=')[2] if argument.startswith('-') and '=' in argument else argument
                        # 只匹配独立参数里的路径，不把任意文本或凭据带入结果。
                        if '/' in path and (path.startswith('/') or cwd):
                            candidate = posixpath.normpath(posixpath.join(cwd or '', path))
                            slots.update(slot for slot, root in roots.items() if inside(candidate, root))
                if missing_link and not slots and not process_disappeared(process):
                    errors.append(pid)
            if slots:
                name = (process / 'comm').read_text(encoding='utf-8', errors='replace').strip()
                for slot in slots:
                    matches[slot].append({'pid': pid, 'name': name})
        except (FileNotFoundError, ProcessLookupError):
            if not process_disappeared(process):
                errors.append(pid)
        except (OSError, ValueError, subprocess.SubprocessError):
            errors.append(pid)
    return matches, errors
