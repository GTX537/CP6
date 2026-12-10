#!/usr/bin/env bash
set -euo pipefail
umask 077

usage() {
    printf '%s\n' '用法：seat-pg.sh <席位ID> {init|start|stop|status} [--root <隔离集群父目录>]' >&2
    exit 2
}

[[ $# == 2 || $# == 4 ]] || usage
seat=$1 operation=$2
case $operation in
    init|start|stop|status) ;;
    *) usage ;;
esac
if (( $# == 4 )); then
    [[ $3 == --root && -n $4 ]] || usage
    test_root=$(realpath -ms -- "$4")
else
    test_root=
fi

settings=$(python3 -B "$(dirname "${BASH_SOURCE[0]}")/../registry.py" "$seat" pg)
eval "$settings"
pg_bin=/usr/lib/postgresql/18/bin
socket_dir=$CP6_SEAT_PG_SOCKET_DIR
if [[ -n $test_root ]]; then
    pg_data_dir="$test_root/$CP6_SEAT_ID"
    socket_dir="$pg_data_dir/run"
fi
unit_file="${XDG_CONFIG_HOME:-$HOME/.config}/systemd/user/$pg_unit.service"

init_cluster() {
    if [[ -e $pg_data_dir || -L $pg_data_dir ]]; then
        printf '集群路径已存在：%s\n' "$pg_data_dir" >&2
        return 2
    fi
    if [[ -z $test_root && ( -e $unit_file || -L $unit_file ) ]]; then
        printf '用户服务单元已存在：%s\n' "$unit_file" >&2
        return 2
    fi

    mkdir -p -- "$(dirname "$pg_data_dir")"
    mkdir -- "$pg_data_dir"
    "$pg_bin/initdb" -D "$pg_data_dir" --encoding=UTF8 --locale=C.UTF-8 \
        --auth-local=peer --auth-host=scram-sha-256
    mkdir -- "$socket_dir"
    escaped_socket=${socket_dir//\\/\\\\}
    escaped_socket=${escaped_socket//\'/\'\'}
    cat >> "$pg_data_dir/postgresql.conf" <<CONFIG

# CP6 席位独立集群
listen_addresses = '127.0.0.1'
port = $CP6_SEAT_PG_PORT_FIRST
unix_socket_directories = '$escaped_socket'
timezone = 'UTC'
log_timezone = 'UTC'
CONFIG

    if [[ -z $test_root ]]; then
        mkdir -p -- "$(dirname "$unit_file")"
        (
            set -o noclobber
            cat > "$unit_file" <<UNIT
[Unit]
Description=CP6 PostgreSQL 席位 $CP6_SEAT_ID

[Service]
Type=forking
PIDFile=$pg_data_dir/postmaster.pid
ExecStart=$pg_bin/pg_ctl -D "$pg_data_dir" -l "$pg_data_dir/postgresql.log" -w start
ExecStop=$pg_bin/pg_ctl -D "$pg_data_dir" -m fast -w stop

[Install]
WantedBy=default.target
UNIT
        )
    fi
}

if [[ $operation == init ]]; then
    init_cluster
    exit
fi

if [[ -z $test_root && $operation != status ]]; then
    if [[ $operation == start ]]; then
        systemctl --user daemon-reload
    fi
    exec systemctl --user "$operation" "$pg_unit.service"
fi

case $operation in
    start) exec "$pg_bin/pg_ctl" -D "$pg_data_dir" -l "$pg_data_dir/postgresql.log" -w start ;;
    stop)
        status=0
        "$pg_bin/pg_ctl" -D "$pg_data_dir" status || status=$?
        if (( status == 3 )); then
            exit 0
        elif (( status != 0 )); then
            exit "$status"
        fi
        exec "$pg_bin/pg_ctl" -D "$pg_data_dir" -m fast -w stop
        ;;
    status) exec "$pg_bin/pg_ctl" -D "$pg_data_dir" status ;;
esac
