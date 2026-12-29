"""解析固定席位的双平台路径，兼容旧 Windows 登记。"""

import json
import ntpath
import os
from pathlib import Path
import sys


LEGACY_SEATS = frozenset({'DEV-1', 'DEV-2', 'DEV-3', 'INTEGRATION-1'})
APPROVED_SEATS = LEGACY_SEATS | {'DEV-4', 'INTEGRATION-2'}
LINUX_SEATS = APPROVED_SEATS - {'DEV-4', 'INTEGRATION-2'}


def validate_seat_ids(ids, approved=APPROVED_SEATS):
    for slot in ids:
        if slot not in approved:
            raise ValueError(f'POLICY: 登记包含未经批准的席位编号 {slot}')


def registered_seat(policy, slot):
    approved = LINUX_SEATS if policy['current_platform'] == 'linux' else APPROVED_SEATS
    if slot in approved:
        for seat in policy['slots']:
            if seat['id'] == slot:
                return seat
    raise ValueError('席位无效，须使用本机已登记的批准编号')


def default_path():
    checkout = Path(__file__).resolve().parents[2]
    if os.name == 'nt':
        checkout = Path(checkout.anchor) / 'CP6'
    return checkout / 'docs/development/worktrees/registry.json'


def validate_ports(slots, *, windows=False):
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
        if windows and first <= 5432 <= last:
            raise ValueError('Windows 席位端口区间不得包含 PostgreSQL 默认端口 5432')
        if any(first <= upper and lower <= last for lower, upper in ranges):
            raise ValueError('席位端口区间重叠')
        ranges.append((first, last))


def validate_windows_paths(layout):
    # 在 Linux 上审查登记时也按 Windows 路径规则比较。同一席位可以原地换仓。
    seen = set()
    retained = layout.get('retained_worktrees', [])
    for entry in retained:
        if entry.get('status') != 'retained' or 'id' in entry or not entry.get('repository'):
            raise ValueError('POLICY: 保留工作树必须注明仓库和 retained 状态，不得登记席位编号')
    for entry in [*layout.get('slots', []), *retained]:
        paths = {ntpath.normcase(ntpath.normpath(path))
                 for path in (entry['path'], entry.get('replacement_path', entry['path']))}
        if seen.intersection(paths):
            raise ValueError('POLICY: Windows 席位或保留工作树路径重复')
        seen.update(paths)


def validate_cross_platform_ports(windows_slots, linux_slots):
    for windows in windows_slots:
        if 'port_range' not in windows:
            continue
        first, last = windows['port_range']
        for linux in linux_slots:
            if 'port_range' not in linux:
                continue
            lower, upper = linux['port_range']
            if windows['id'] == linux['id']:
                if not (first <= lower <= upper <= last or lower <= first <= last <= upper):
                    raise ValueError(f"{windows['id']} 两端端口区间须相同或一端包含另一端")
            elif first <= upper and lower <= last:
                raise ValueError(f"跨平台席位端口区间重叠：Windows {windows['id']}、Linux {linux['id']}")


def load(path, *, platform=None, home=None, windows_root=None):
    path = Path(path)
    registry = json.loads(path.read_text(encoding='utf-8-sig'))
    platform = platform or ('windows' if os.name == 'nt' else sys.platform)
    if registry['schema_version'] == 2:
        validate_seat_ids((slot['id'] for slot in registry['slots']), LEGACY_SEATS)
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
    # 编号决定席位类型，两端登记都要相符，避免复核席占用开发名额。
    for slots in platform_slots.values():
        for slot, seat in slots.items():
            if seat['kind'] != ('integration' if slot.startswith('INTEGRATION-') else 'development'):
                raise ValueError(f'POLICY: {slot} 的固定席位类型无效')
    # 每个席位只计活动主机上的登记，两端都有路径的席位仍只计一次。
    counts = dict(development=0, integration=0)
    # 第三个 Windows 开发席位仅限试行的 DEV-3，活动主机改回 linux 后上限恢复为 2。
    windows_development, windows_limit = 0, 2
    for slot, host in active_platforms.items():
        kind = platform_slots[host][slot]['kind']
        counts[kind] += 1
        if host == 'windows' and kind == 'development':
            windows_development += 1
            if slot == 'DEV-3':
                windows_limit = 3
    limits = registry['limits'] if 'limits' in registry else platforms[platform]['limits']
    for kind, count in counts.items():
        limit = limits[f'{kind}_worktrees']
        if count > limit:
            raise ValueError(f'QUOTA: 固定 {kind} 席位登记 {count} 个，四仓上限 {limit} 个')
    if windows_development > windows_limit:
        raise ValueError(f'QUOTA: Windows 最多同时启用 {windows_limit} 个开发席位')
    validate_seat_ids(all_slots)
    validate_seat_ids(platform_slots.get('linux', ()), LINUX_SEATS)
    validate_windows_paths(platforms.get('windows', {}))
    linux = platforms.get('linux', {})
    linux_slots = linux.get('slots', [])
    if 'linux_runtime' in linux or any('port_range' in slot for slot in linux_slots):
        validate_ports(linux_slots)
    # 旧 Windows 席位可以尚未分配端口。DEV-3、DEV-4 及已开始登记端口的席位必须完整校验。
    windows_slots = platform_slots.get('windows', {}).values()
    validate_ports((slot for slot in windows_slots
                    if slot['id'] in ('DEV-3', 'DEV-4') or {'port_range', 'pg_port', 'proxy_port'}.intersection(slot)),
                   windows=True)
    validate_cross_platform_ports(windows_slots, linux_slots)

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
