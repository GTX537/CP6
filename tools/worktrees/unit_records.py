"""systemd 派发单元的席位归属记录。"""
import datetime
import json
import os
from pathlib import Path
import re
import tempfile


UNIT_PATTERN = re.compile(r'codex-[^/\0]+\.service')


def is_dispatch(unit):
    return unit is not None and UNIT_PATTERN.fullmatch(unit) is not None


def read(directory, unit):
    if directory is None or not is_dispatch(unit):
        return None
    path = directory / f'{unit}.json'
    try:
        if path.is_symlink():
            return None
        record = json.loads(path.read_text(encoding='utf-8'))
    except (OSError, ValueError):
        return None
    if not isinstance(record, dict) or record.get('unit') != unit or 'seat_id' not in record:
        return None
    if record['seat_id'] is not None and not isinstance(record['seat_id'], str):
        return None
    dispatch_dir = record.get('dispatch_dir')
    started_at = record.get('started_at')
    if not isinstance(dispatch_dir, str) or not Path(dispatch_dir).is_absolute() or not isinstance(started_at, str):
        return None
    try:
        if datetime.datetime.fromisoformat(started_at).tzinfo is None:
            return None
    except ValueError:
        return None
    return record


def write(directory, unit, seat_id, dispatch, *, shared_pid=False, shared_pid_reason=None):
    if not is_dispatch(unit):
        raise ValueError('派发服务单元名称无效')
    if directory != directory.resolve():
        raise ValueError('派发单元登记目录须为规范绝对路径')
    directory.mkdir(parents=True, exist_ok=True)
    payload = dict(unit=unit, seat_id=seat_id, dispatch_dir=str(dispatch),
                   started_at=datetime.datetime.now(datetime.timezone.utc).isoformat(),
                   shared_pid=shared_pid, shared_pid_reason=shared_pid_reason)
    # 由 systemd 服务自身登记，同名服务的并发去重由 systemd 负责。
    with tempfile.NamedTemporaryFile(dir=directory, prefix='.unit.', delete=False,
                                     mode='w', encoding='utf-8') as output:
        json.dump(payload, output, ensure_ascii=False)
        output.write('\n')
    try:
        os.replace(output.name, directory / f'{unit}.json')
    except OSError:
        Path(output.name).unlink(missing_ok=True)
        raise
