#!/usr/bin/env bash
set -euo pipefail
umask 077

if [[ $# != 0 && $# != 2 ]]; then
    printf '%s\n' '用法：coord-backup.sh [源目录 备份目录]' >&2
    exit 2
fi
source_dir=$(realpath -- "${1:-$HOME/CP6-test-artifacts/COORD}")
backup_dir=$(realpath -m -- "${2:-$HOME/backups/coord}")
if [[ ! -d $source_dir || $backup_dir == "$source_dir" || $backup_dir == "$source_dir/"* ]]; then
    printf '%s\n' '源目录必须存在，备份目录必须位于源目录之外。' >&2
    exit 2
fi
mkdir -p -- "$backup_dir"
exec 9>"$backup_dir/.coord-backup.lock"
flock -x 9

day=$(date -u +%F)
if command -v zstd >/dev/null; then
    compress=(zstd -q -c)
    suffix=zst
    other_suffix=gz
else
    compress=(gzip -c)
    suffix=gz
    other_suffix=zst
fi

staged=$(mktemp "$backup_dir/.coord-backup.XXXXXX")
trap 'rm -f -- "$staged"' EXIT
cd -- "$(dirname "$source_dir")"
name="./$(basename "$source_dir")"
# 用 NUL 分隔文件名；只排除超过 50 MiB 的普通 JSONL 文件。
find "$name" \( -type f -name '*.jsonl' -size +52428800c \) -prune -o -print0 |
    tar --create --file=- --no-recursion --null --files-from=- |
    "${compress[@]}" > "$staged"

mv -fT -- "$staged" "$backup_dir/coord-$day.tar.$suffix"
rm -f -- "$backup_dir/coord-$day.tar.$other_suffix"

export LC_ALL=C
shopt -s nullglob
archives=()
for path in "$backup_dir"/coord-*.tar.*; do
    if [[ ${path##*/} =~ ^coord-[0-9]{4}-[0-9]{2}-[0-9]{2}\.tar\.(gz|zst)$ && -f $path ]]; then
        archives+=("$path")
    fi
done
excess=$(( ${#archives[@]} - 14 ))
if (( excess > 0 )); then
    rm -- "${archives[@]:0:excess}"
fi
