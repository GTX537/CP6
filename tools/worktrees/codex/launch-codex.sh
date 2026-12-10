#!/usr/bin/env bash
# 用法：launch-codex.sh <卡号> <角色> <席位ID> <派发目录> <模型> <推理强度> [resume <会话ID>]
set -euo pipefail

usage() {
    printf '%s\n' '用法：launch-codex.sh <卡号> <角色> <席位ID> <派发目录> <模型> <推理强度> [resume <会话ID>]' >&2
    exit 2
}

case $# in
    6) session= ;;
    8) [[ $7 == resume && $8 =~ ^[A-Za-z0-9][A-Za-z0-9-]*$ ]] || usage
       session=$8 ;;
    *) usage ;;
esac

[[ $1 =~ ^[A-Za-z0-9][A-Za-z0-9_.-]*$ && $2 =~ ^[A-Za-z0-9][A-Za-z0-9-]*$ &&
    $6 =~ ^[A-Za-z0-9_-]+$ ]] || usage
unit="codex-${1,,}-${2,,}"
dispatch=$(realpath -m -- "$4")
script=$(realpath -- "${BASH_SOURCE[0]}")
settings=$(python3 -B "$(dirname "$script")/../registry.py" "$3" launch)
eval "$settings"

if [[ ! -f $dispatch/prompt.md || ! -r $dispatch/prompt.md ]]; then
    printf '派发提示词不存在或不可读：%s\n' "$dispatch/prompt.md" >&2
    exit 2
fi
if [[ ! -x /usr/bin/bwrap ]]; then
    printf '%s\n' '需要可执行的 /usr/bin/bwrap，派发已拒绝。' >&2
    exit 2
fi
cd -- "$seat_path"
seat_common=$(git rev-parse --path-format=absolute --git-common-dir)
worker="$(dirname "$script")/launch_sandbox.py"
mounts=$(python3 -B "$worker" plan "$3" "$dispatch" "$seat_common")

shopt -s nullglob
node_bins=("$HOME"/.nvm/versions/node/*/bin)
dotnet_root=${DOTNET_ROOT:-/opt/dotnet}
runtime_path="$HOME/.local/bin:$dotnet_root:/usr/local/bin:/usr/bin:/bin"
if (( ${#node_bins[@]} )); then
    node_bin=$(printf '%s\n' "${node_bins[@]}" | sort -V | tail -n 1)
    runtime_path="$node_bin:$runtime_path"
fi
account=$(id -un)
systemd-run --user --unit="$unit" --collect --quiet --expand-environment=no --working-directory="$PWD" \
    -p "MemoryMax=$memory_max" -p "CPUQuota=$cpu_quota" -p "TasksMax=$tasks_max" -- \
    /usr/bin/env -i HOME="$HOME" USER="$account" LOGNAME="$account" LANG=C.UTF-8 TERM=dumb \
    PATH="$runtime_path" DOTNET_ROOT="$dotnet_root" NUGET_PACKAGES="$nuget_packages" TMPDIR=/tmp \
    CP6_SEAT_ID="$CP6_SEAT_ID" CP6_SEAT_PG_PORT_FIRST="$CP6_SEAT_PG_PORT_FIRST" \
    CP6_SEAT_PG_PORT_LAST="$CP6_SEAT_PG_PORT_LAST" CP6_SEAT_TMP="$CP6_SEAT_TMP" \
    CP6_SEAT_PG_SOCKET_DIR="$CP6_SEAT_PG_SOCKET_DIR" \
    /usr/bin/python3 -B "$worker" run "$dispatch" "$5" "$6" "$mounts" "$session"
printf '已派发 %s\n' "$unit"
