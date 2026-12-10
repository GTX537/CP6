#!/usr/bin/env bash
# 用法：launch-codex.sh <卡号> <角色> {<席位ID>|--workdir <目录>} <派发目录> <模型> <推理强度> [resume <会话ID>]
set -euo pipefail

record_refusal() {
    local status=$1 marker
    (( status != 0 )) || return 0
    marker=$(mktemp "$dispatch/.run.refused.XXXXXX")
    # 只记录受控原因，不把命令输出或环境变量值写入状态文件。
    printf '%s（退出码 %s）\n' "$refusal_reason" "$status" > "$marker"
    mv -fT -- "$marker" "$dispatch/run.refused"
}

archive_previous_run() {
    local stamp file
    stamp=$(date -u +%Y%m%dT%H%M%S.%NZ)
    for file in run.done codex-last.txt run.sh run.refused; do
        if [[ -e $dispatch/$file || -L $dispatch/$file ]]; then
            mv -nT -- "$dispatch/$file" "$dispatch/$file.prev-$stamp"
            if [[ -e $dispatch/$file || -L $dispatch/$file ]]; then
                printf '归档目标已存在：%s\n' "$file.prev-$stamp" >&2
                return 1
            fi
        fi
    done
}

# 仅定位派发目录。即使后续参数校验失败，也先移走上一轮的成功标记。
dispatch_arg=${4-}
if [[ ${3-} == --workdir ]]; then
    dispatch_arg=${5-}
fi
dispatch=
if [[ -n $dispatch_arg && -d $dispatch_arg ]]; then
    dispatch=$(realpath -- "$dispatch_arg")
    refusal_reason='无法归档上一轮派发结果'
    trap 'record_refusal "$?"' EXIT
    archive_previous_run
fi

usage() {
    printf '%s\n' '用法：launch-codex.sh <卡号> <角色> {<席位ID>|--workdir <目录>} <派发目录> <模型> <推理强度> [resume <会话ID>]' >&2
    exit 2
}

refusal_reason='派发参数校验未通过'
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
if [[ -z $dispatch ]]; then
    dispatch=$(realpath -m -- "$1")
fi
refusal_reason='无法读取主机或席位登记'
script=$(realpath -- "${BASH_SOURCE[0]}")
settings=$(python3 -B "$(dirname "$script")/../registry.py" "$slot_id" "$mode")
eval "$settings"
if [[ ! -f $dispatch/prompt.md || ! -r $dispatch/prompt.md ]]; then
    refusal_reason='派发提示词不存在或不可读'
    printf '派发提示词不存在或不可读：%s\n' "$dispatch/prompt.md" >&2
    exit 2
fi
if [[ ! -x /usr/bin/bwrap ]]; then
    refusal_reason='系统 bwrap 不可执行'
    printf '%s\n' '需要可执行的 /usr/bin/bwrap，派发已拒绝。' >&2
    exit 2
fi

refusal_reason='无法准备派发工作目录或挂载配置'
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
refusal_reason='PID 沙箱预检失败或共享 PID 授权条件不满足'
pid_plan=$("${worker_command[@]}" preflight "$mounts" "${CP6_SANDBOX_ALLOW_SHARED_PID:-}" \
    "${CP6_SANDBOX_SHARED_PID_REASON:-}")
refusal_reason='systemd 用户服务未接受派发'
systemd-run --user --unit="$unit" --collect --quiet --expand-environment=no --working-directory="$PWD" \
    -p "MemoryMax=$memory_max" -p "CPUQuota=$cpu_quota" -p "TasksMax=$tasks_max" -- \
    "${worker_command[@]}" run "$dispatch" "$2" "$3" "$pid_plan" "$session" \
    "$cp6_common/cp6-workspaces/units" "$unit" "$slot_id"
trap - EXIT
printf '已派发 %s\n' "$unit"
