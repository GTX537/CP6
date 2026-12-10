#!/usr/bin/env bash
set -euo pipefail
if (( $# != 1 )); then
    printf '%s\n' '用法：watchdog.sh <派发目录>' >&2
    exit 2
fi

exec python3 -B - "$1/codex-run.jsonl" <<'PY'
import json
from pathlib import Path
import sys
import time

log = Path(sys.argv[1])
refusal = log.with_name('run.refused')
if refusal.exists() or refusal.is_symlink():
    sys.exit(f'派发已拒绝，见 {refusal}')
try:
    with log.open(encoding='utf-8', errors='replace') as stream:
        for number, line in enumerate(stream, 1):
            try:
                event = json.loads(line)
            except ValueError:
                # 日志仍在写入时，最后一行可能尚未写完。
                continue
            if isinstance(event, dict) and event.get('type') == 'turn.failed':
                sys.exit(f'{log}:{number} 收到 turn.failed')
    if time.time() - log.stat().st_mtime >= 55 * 60:
        sys.exit(f'{log} 已有 55 分钟未更新')
except OSError as exc:
    sys.exit(f'无法读取派发日志：{exc}')
PY
