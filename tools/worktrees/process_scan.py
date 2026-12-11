"""按 UID 和当前用户单元的 cgroup 识别 Linux 席位进程。"""

from dataclasses import dataclass
import os
from pathlib import Path, PurePosixPath
import posixpath
import re
import subprocess


SERVICE = re.compile(r'cp6-(?:seat|pg)@(DEV-1|DEV-2|INTEGRATION-1)\.service')
INVOCATION = re.compile(r'(?!0{32})[0-9a-f]{32}')
CMDLINE_LIMIT = 64 * 1024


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


def link(path):
    try:
        return os.readlink(path).removesuffix(' (deleted)')
    except FileNotFoundError:
        return ''


def inside(path, root):
    return bool(path) and (path == root or path.startswith(root + '/'))


def linux_matches(seats, proc_root=Path('/proc'), *, uid=None, owner=None, excluded=None, unit_query=None):
    uid = os.getuid() if uid is None else uid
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
                cwd, executable = link(process / 'cwd'), link(process / 'exe')
                slots = {slot for slot, root in roots.items() if inside(cwd, root) or inside(executable, root)}
                if len(slots) < len(roots):
                    for argument in read_cmdline(process / 'cmdline'):
                        path = argument.partition('=')[2] if argument.startswith('-') and '=' in argument else argument
                        # 只匹配独立参数里的路径，不把任意文本或凭据带入结果。
                        if '/' in path and (path.startswith('/') or cwd):
                            candidate = posixpath.normpath(posixpath.join(cwd, path))
                            slots.update(slot for slot, root in roots.items() if inside(candidate, root))
            if slots:
                name = (process / 'comm').read_text(encoding='utf-8', errors='replace').strip()
                for slot in slots:
                    matches[slot].append({'pid': pid, 'name': name})
        except FileNotFoundError:
            if process.exists():
                errors.append(pid)
        except (OSError, ValueError, subprocess.SubprocessError):
            errors.append(pid)
    return matches, errors
