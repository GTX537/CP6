#!/usr/bin/env bash
# source 本脚本导出席位变量，直接运行则输出可供 shell 读取的 export 行。
if [[ "${BASH_SOURCE[0]}" == "$0" ]]; then
    exec python3 -B "$(dirname "$0")/../registry.py" "$@" env
fi

if _cp6_seat_exports=$(python3 -B "$(dirname "${BASH_SOURCE[0]}")/../registry.py" "$@" env); then
    eval "$_cp6_seat_exports"
    unset _cp6_seat_exports
else
    unset _cp6_seat_exports
    return 2
fi
