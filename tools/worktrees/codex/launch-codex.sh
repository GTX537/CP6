#!/usr/bin/env bash
# 用法：launch-codex.sh <卡号> <角色> {<席位ID>|--workdir <目录>} <派发目录> <模型> <推理强度> [resume <会话ID>]
set -euo pipefail

usage() {
    printf '%s\n' '用法：launch-codex.sh <卡号> <角色> {<席位ID>|--workdir <目录>} <派发目录> <模型> <推理强度> [resume <会话ID>]' >&2
    exit 2
}

(( $# >= 3 )) || usage
task=$1 role=$2
[[ $task =~ ^[A-Za-z0-9][A-Za-z0-9_.-]*$ && $role =~ ^[A-Za-z0-9][A-Za-z0-9-]*$ ]] || usage
shift 2
slot_id=
if [[ $1 == --workdir ]]; then
    (( $# >= 2 )) || usage
    [[ -n $2 ]] || usage
    workdir=$(realpath -- "$2")
    mode=review
    shift 2
else
    [[ $1 =~ ^[A-Za-z0-9][A-Za-z0-9-]*$ ]] || usage
    slot_id=$1
    mode=launch
    shift
fi
case $# in
    3) session= ;;
    5) [[ $4 == resume && $5 =~ ^[A-Za-z0-9][A-Za-z0-9-]*$ ]] || usage
       session=$5 ;;
    *) usage ;;
esac
[[ $3 =~ ^[A-Za-z0-9_-]+$ ]] || usage

unit="codex-${task,,}-${role,,}.service"
dispatch=$(realpath -m -- "$1")
script=$(realpath -- "${BASH_SOURCE[0]}")
settings=$(python3 -B "$(dirname "$script")/../registry.py" "$slot_id" "$mode")
eval "$settings"
if [[ ! -f $dispatch/prompt.md || ! -r $dispatch/prompt.md ]]; then
    printf '派发提示词不存在或不可读：%s\n' "$dispatch/prompt.md" >&2
    exit 2
fi
if [[ ! -x /usr/bin/bwrap ]]; then
    printf '%s\n' '需要可执行的 /usr/bin/bwrap，派发已拒绝。' >&2
    exit 2
fi

seat_env=()
seat_common=
if [[ -n $slot_id ]]; then
    workdir=$seat_path
    seat_common=$(git -C "$workdir" rev-parse --path-format=absolute --git-common-dir)
    seat_env=(
        CP6_SEAT_ID="$CP6_SEAT_ID" CP6_SEAT_PG_PORT_FIRST="$CP6_SEAT_PG_PORT_FIRST"
        CP6_SEAT_PG_PORT_LAST="$CP6_SEAT_PG_PORT_LAST" CP6_SEAT_TMP="$CP6_SEAT_TMP"
        CP6_SEAT_PG_SOCKET_DIR="$CP6_SEAT_PG_SOCKET_DIR"
    )
fi
cd -- "$workdir"
cp6_common=$(git -C "$cp6_root" rev-parse --path-format=absolute --git-common-dir)
worker="$(dirname "$script")/launch_sandbox.py"
mounts=$(python3 -B "$worker" plan "$slot_id" "$dispatch" "$PWD" "$seat_common")

shopt -s nullglob
node_bins=("$HOME"/.nvm/versions/node/*/bin)
dotnet_root=${DOTNET_ROOT:-/opt/dotnet}
runtime_path="$HOME/.local/bin:$dotnet_root:/usr/local/bin:/usr/bin:/bin"
if (( ${#node_bins[@]} )); then
    node_bin=$(printf '%s\n' "${node_bins[@]}" | sort -V | tail -n 1)
    runtime_path="$node_bin:$runtime_path"
fi
account=$(id -un)
worker_command=(
    /usr/bin/env -i HOME="$HOME" USER="$account" LOGNAME="$account" LANG=C.UTF-8 TERM=dumb
    PATH="$runtime_path" DOTNET_ROOT="$dotnet_root" NUGET_PACKAGES="$nuget_packages" TMPDIR=/tmp
    "${seat_env[@]}" /usr/bin/python3 -B "$worker"
)
pid_plan=$("${worker_command[@]}" preflight "$mounts" "${CP6_SANDBOX_ALLOW_SHARED_PID:-}" \
    "${CP6_SANDBOX_SHARED_PID_REASON:-}")
systemd-run --user --unit="$unit" --collect --quiet --expand-environment=no --working-directory="$PWD" \
    -p "MemoryMax=$memory_max" -p "CPUQuota=$cpu_quota" -p "TasksMax=$tasks_max" -- \
    "${worker_command[@]}" run "$dispatch" "$2" "$3" "$pid_plan" "$session" \
    "$cp6_common/cp6-workspaces/units" "$unit" "$slot_id"
printf '已派发 %s\n' "$unit"
