"""固定工作区登记表及当前主机配置。"""
import argparse
import json
import os
from pathlib import Path
import shlex
import socket
import sys


class RegistryError(RuntimeError):
    pass


def default_path():
    configured = os.environ.get('CP6_WORKTREE_REGISTRY')
    if configured:
        return Path(configured)
    return Path(__file__).resolve().parents[2] / 'docs/development/worktrees/registry.json'


def load(path):
    registry = json.loads(Path(path).read_text(encoding='utf-8-sig'))
    version = registry.get('schema_version')
    if version == 2:
        return registry
    if version != 3:
        raise RegistryError('POLICY: 只支持 schema 2 和 schema 3 登记表')
    configured_host = os.environ.get('CP6_HOST')
    host_id = (socket.gethostname() if configured_host is None else configured_host).casefold()
    host = registry['hosts'].get(host_id)
    if host is None:
        raise RegistryError(f'HOST: 未登记主机 {host_id!r}，请核对主机名或 CP6_HOST')
    if host.get('status') not in ('active', 'standby'):
        raise RegistryError(f'HOST: 主机 {host_id!r} 的状态无效')
    common = {key: value for key, value in registry.items() if key != 'hosts'}
    return {**common, **host, 'host_id': host_id,
            'capacity': {**common['capacity'], **host['capacity']}}


def shell_settings(policy, slot_id, mode):
    if mode == 'review':
        if 'sandbox' not in policy:
            raise RegistryError('HOST: 当前主机未登记 Linux 非席位派发')
        return launch_settings(policy, policy['sandbox']['workdir_codex'])

    seat = next((slot for slot in policy['slots'] if slot['id'] == slot_id), None)
    if seat is None:
        raise RegistryError(f'SLOT: 未登记席位 {slot_id!r}')
    if 'postgres' not in seat:
        raise RegistryError(f'HOST: 当前主机未为 {slot_id} 配置 Linux 席位环境')
    settings = {
        'CP6_SEAT_ID': seat['id'],
        'CP6_SEAT_PG_PORT_FIRST': seat['port_range']['first'],
        'CP6_SEAT_PG_PORT_LAST': seat['port_range']['last'],
        'CP6_SEAT_TMP': seat['tmp_dir'],
        'CP6_SEAT_PG_SOCKET_DIR': seat['postgres']['socket_dir'],
    }
    if mode == 'launch':
        settings.update(launch_settings(policy, seat['codex']), seat_path=seat['path'])
    elif mode == 'pg':
        settings.update(pg_data_dir=seat['postgres']['data_dir'], pg_unit=seat['postgres']['unit'])
    return settings


def launch_settings(policy, resources):
    return dict(nuget_packages=policy['shared_cache']['nuget_packages'],
                cp6_root=next(root['path'] for root in policy['primary_checkouts'] if root['repository'] == 'CP6'),
                memory_max=resources['memory_max'], cpu_quota=resources['cpu_quota'],
                tasks_max=resources['tasks_max'])


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('slot')
    parser.add_argument('mode', choices=('env', 'launch', 'review', 'pg'))
    args = parser.parse_args()
    try:
        for key, value in shell_settings(load(default_path()), args.slot, args.mode).items():
            export = 'export ' if key.startswith('CP6_SEAT_') else ''
            print(f'{export}{key}={shlex.quote(str(value))}')
    except (OSError, RegistryError, ValueError) as exc:
        print(str(exc), file=sys.stderr)
        return 2
    return 0


if __name__ == '__main__':
    sys.exit(main())
