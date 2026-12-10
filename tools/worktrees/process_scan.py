"""工作树进程扫描。报告不包含命令行参数值。"""
from dataclasses import dataclass, field
import json
import os
from pathlib import Path
import re
import subprocess

import unit_records


class ProcessScanError(RuntimeError):
    pass


PARTIAL_MESSAGE = '部分不可读的派发进程缺少有效单元归属，请由总控在沙箱外执行'


@dataclass
class Scan:
    rows: list
    unverified_processes: list
    unverified_outside_dispatch: list = field(default_factory=list)
    processes_by_seat: dict = field(default_factory=dict)


def exclude_ancestors(pid, parent_of):
    excluded = set()
    while pid and pid not in excluded:
        excluded.add(pid)
        pid = parent_of(pid)
    return excluded


def windows_processes():
    code = ('Get-CimInstance Win32_Process | Select-Object '
            'ProcessId,ParentProcessId,Name,CommandLine,ExecutablePath | ConvertTo-Json -Compress')
    result = subprocess.run(['powershell', '-NoProfile', '-Command', code],
                            capture_output=True, text=True, encoding='utf-8', errors='replace', timeout=60)
    if result.returncode:
        raise ProcessScanError('无法读取 Windows 进程')
    rows = json.loads(result.stdout or '[]')
    if isinstance(rows, dict):
        rows = [rows]
    parents = {row['ProcessId']: row['ParentProcessId'] for row in rows}
    excluded = exclude_ancestors(os.getpid(), parents.get)
    return [row for row in rows if row['ProcessId'] not in excluded]


def same_uid(entry):
    # 不用 /proc 目录所有者推断。同 UID 的不可转储进程也可能显示为 root 所有。
    try:
        for line in (entry / 'status').read_bytes().splitlines():
            if line.startswith(b'Uid:'):
                return int(line.split()[1]) == os.getuid()
    except (OSError, IndexError, ValueError):
        pass
    return False


def process_name(entry, fallback=''):
    try:
        return (entry / 'comm').read_text(encoding='utf-8', errors='replace').rstrip('\n')
    except OSError:
        return fallback


def process_unit(entry):
    try:
        lines = (entry / 'cgroup').read_text(encoding='utf-8', errors='replace').splitlines()
    except OSError:
        return None
    # 优先匹配当前 cgroup 视图，再兼容旧 systemd 专用控制器。
    lines.sort(key=lambda line: not (line.startswith('0::') or ':name=systemd:' in line))
    other = None
    for line in lines:
        fields = line.split(':', 2)
        if len(fields) != 3:
            continue
        for component in reversed(fields[2].split('/')):
            if unit_records.is_dispatch(component):
                return component
            if other is None and component.endswith(('.service', '.scope', '.slice')):
                other = component
    return other


def posix_processes(proc_root, units_directory, seat_ids):
    def parent_of(pid):
        try:
            stat = (proc_root / str(pid) / 'stat').read_bytes()
            # 进程名可以含空格和右括号，PPID 位于最终括号后的第二个字段。
            return int(stat.rsplit(b')', 1)[1].split()[1])
        except (OSError, IndexError, ValueError):
            return None

    try:
        # /proc 挂载与当前进程可使用不同的 PID 命名空间，按扫描视图确定自身 PID。
        current_pid = int(os.readlink(proc_root / 'self'))
    except (OSError, ValueError):
        current_pid = os.getpid()
    excluded = exclude_ancestors(current_pid, parent_of)
    scan = Scan([], [])
    unit_cache = {}
    for entry in proc_root.iterdir():
        if not entry.name.isascii() or not entry.name.isdecimal() or int(entry.name) in excluded:
            continue
        try:
            args = (entry / 'cmdline').read_bytes().split(b'\0')
            cwd = os.readlink(entry / 'cwd')
            exe = os.readlink(entry / 'exe')
        except PermissionError:
            if not same_uid(entry):
                continue
            unit = process_unit(entry)
            row = dict(pid=int(entry.name), comm=process_name(entry), unit=unit)
            if not unit_records.is_dispatch(unit):
                scan.unverified_outside_dispatch.append(row)
                continue
            if unit not in unit_cache:
                unit_cache[unit] = unit_records.read(units_directory, unit)
            record = unit_cache[unit]
            seat_id = record['seat_id'] if record is not None else None
            if record is None or (seat_id is not None and seat_id not in seat_ids):
                scan.unverified_processes.append(row)
            elif seat_id is not None:
                scan.processes_by_seat.setdefault(seat_id, []).append(
                    dict(pid=row['pid'], name=row['comm'], via='unit', unit=unit))
            continue
        except OSError:
            # 进程已退出或内核线程没有这些链接。
            continue
        name = process_name(entry, Path(exe).name)
        scan.rows.append(dict(ProcessId=int(entry.name), Name=name, CommandLine=args,
                              ExecutablePath=exe, Cwd=cwd))
    for rows in (scan.unverified_processes, scan.unverified_outside_dispatch, *scan.processes_by_seat.values()):
        rows.sort(key=lambda row: row['pid'])
    return scan


def processes(proc_root=Path('/proc'), *, units_directory=None, seat_ids=()):
    try:
        if os.name == 'nt':
            return Scan(windows_processes(), [])
        return posix_processes(Path(proc_root), units_directory, seat_ids)
    except (OSError, ValueError, subprocess.SubprocessError) as exc:
        raise ProcessScanError('无法读取本机进程') from exc


def references(path, rows):
    path = os.path.abspath(path)
    if os.name == 'nt':
        path = path.replace('\\', '/').casefold().removeprefix('//?/')

        def matches(row):
            return any(path in (row.get(key) or '').replace('\\', '/').casefold()
                       for key in ('CommandLine', 'ExecutablePath'))
    else:
        # 只匹配路径边界，避免 dev-10、dev-1-old 和拼进另一绝对路径的同名片段。
        boundary = r'''(?:^|[\s"'=(:,;\[])'''
        command_path = re.compile(boundary + re.escape(path) + r'''(?=$|[/\s"':,;)\]}])''')

        def within(value):
            return value == path or value.startswith(path + '/')

        def matches(row):
            return within(row['Cwd']) or within(row['ExecutablePath']) or any(
                command_path.search(os.fsdecode(arg)) for arg in row['CommandLine']
            )
    return [dict(pid=row['ProcessId'], name=row['Name']) for row in rows if matches(row)]
