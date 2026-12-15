"""解析固定席位的双平台路径，兼容旧 Windows 登记。"""

import json
import os
from pathlib import Path
import sys


APPROVED_SEATS = frozenset({'DEV-1', 'DEV-2', 'DEV-3', 'INTEGRATION-1'})


def validate_seat_ids(ids):
    for slot in ids:
        if slot not in APPROVED_SEATS:
            raise ValueError(f'POLICY: 登记包含未经批准的席位编号 {slot}')


def registered_seat(policy, slot):
    if slot in APPROVED_SEATS:
        for seat in policy['slots']:
            if seat['id'] == slot:
                return seat
    raise ValueError('席位无效，须使用本机已登记的批准编号')


def default_path():
    checkout = Path(__file__).resolve().parents[2]
    if os.name == 'nt':
        checkout = Path(checkout.anchor) / 'CP6'
    return checkout / 'docs/development/worktrees/registry.json'


def validate_ports(slots):
    ranges = []
    for slot in slots:
        ports = slot.get('port_range')
        if not isinstance(ports, list) or len(ports) != 2:
            raise ValueError('席位端口和保留区间无效')
        first, last = ports
        pg, proxy = slot.get('pg_port'), slot.get('proxy_port')
        if not all(type(port) is int for port in (first, last, pg, proxy)) or not (
                1024 <= first <= min(pg, proxy) < max(pg, proxy) <= last <= 65535):
            raise ValueError('席位端口和保留区间无效')
        if any(first <= upper and lower <= last for lower, upper in ranges):
            raise ValueError('席位端口区间重叠')
        ranges.append((first, last))


def load(path, *, platform=None, home=None, windows_root=None):
    path = Path(path)
    registry = json.loads(path.read_text(encoding='utf-8-sig'))
    platform = platform or ('windows' if os.name == 'nt' else sys.platform)
    if registry['schema_version'] == 2:
        validate_seat_ids(slot['id'] for slot in registry['slots'])
        return dict(registry, current_platform=platform,
                    active_platforms={slot['id']: 'windows' for slot in registry['slots']})
    if registry['schema_version'] != 3:
        raise ValueError('POLICY: 不支持的登记版本')
    platforms = registry['platforms']
    if platform not in platforms:
        raise ValueError('POLICY: 当前平台没有固定席位登记')
    platform_slots = {}
    for name, layout in platforms.items():
        slots = {slot['id']: slot for slot in layout['slots']}
        if len(slots) != len(layout['slots']):
            raise ValueError('POLICY: 同一平台的固定席位 ID 不得重复')
        platform_slots[name] = slots
    all_slots = set().union(*platform_slots.values())
    active_platforms = registry.get('active_platforms', dict.fromkeys(all_slots, 'windows'))
    if not isinstance(active_platforms, dict) or active_platforms.keys() != all_slots:
        raise ValueError('ACTIVE_PLATFORM_CONFIG: 活动主机映射必须完整覆盖固定席位')
    for slot, host in active_platforms.items():
        if host not in ('windows', 'linux') or slot not in platform_slots.get(host, ()):
            raise ValueError(f'ACTIVE_PLATFORM_CONFIG: {slot} 的活动主机须为登记了该席位的 windows 或 linux')
    # 每个席位只计活动主机上的登记，两端都有路径的席位仍只计一次。
    counts = dict(development=0, integration=0)
    for slot, host in active_platforms.items():
        kind = platform_slots[host][slot]['kind']
        if kind not in counts:
            raise ValueError(f'POLICY: {slot} 的固定席位类型无效')
        counts[kind] += 1
    limits = registry['limits'] if 'limits' in registry else platforms[platform]['limits']
    for kind, count in counts.items():
        limit = limits[f'{kind}_worktrees']
        if count > limit:
            raise ValueError(f'QUOTA: 固定 {kind} 席位登记 {count} 个，四仓上限 {limit} 个')
    validate_seat_ids(all_slots)
    linux = platforms.get('linux', {})
    linux_slots = linux.get('slots', [])
    if 'linux_runtime' in linux or any('port_range' in slot for slot in linux_slots):
        validate_ports(linux_slots)

    roots = {'@home': home if home is not None else Path.home()}
    if platform == 'windows':
        roots['@windows'] = windows_root or path.resolve().anchor

    def resolve(value):
        if isinstance(value, dict):
            return {resolve(key): resolve(item) for key, item in value.items()}
        if isinstance(value, list):
            return [resolve(item) for item in value]
        if isinstance(value, str) and value.startswith('@'):
            prefix, _, suffix = value.partition('/')
            if prefix not in roots or '..' in suffix.split('/') or suffix.startswith('/') or '\\' in suffix:
                raise ValueError('POLICY: 登记路径根或相对路径无效')
            root = str(roots[prefix]).replace('\\', '/').rstrip('/')
            return f'{root}/{suffix}'
        return value

    policy = resolve({**{key: item for key, item in registry.items() if key not in ('platforms', 'active_platforms')},
                      **platforms[platform]})
    return dict(policy, current_platform=platform, active_platforms=active_platforms)
