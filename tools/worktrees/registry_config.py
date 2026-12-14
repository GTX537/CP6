"""解析固定席位的双平台路径，兼容旧 Windows 登记。"""

import json
import os
from pathlib import Path
import sys


def default_path():
    checkout = Path(__file__).resolve().parents[2]
    if os.name == 'nt':
        checkout = Path(checkout.anchor) / 'CP6'
    return checkout / 'docs/development/worktrees/registry.json'


def load(path, *, platform=None, home=None, windows_root=None):
    path = Path(path)
    registry = json.loads(path.read_text(encoding='utf-8-sig'))
    platform = platform or ('windows' if os.name == 'nt' else sys.platform)
    if registry['schema_version'] == 2:
        return dict(registry, current_platform=platform,
                    active_platforms={slot['id']: 'windows' for slot in registry['slots']})
    if registry['schema_version'] != 3:
        raise ValueError('POLICY: 不支持的登记版本')
    platforms = registry['platforms']
    if platform not in platforms:
        raise ValueError('POLICY: 当前平台没有固定席位登记')
    platform_slots = {name: {slot['id'] for slot in layout['slots']} for name, layout in platforms.items()}
    all_slots = set().union(*platform_slots.values())
    active_platforms = registry.get('active_platforms', dict.fromkeys(all_slots, 'windows'))
    if not isinstance(active_platforms, dict) or active_platforms.keys() != all_slots:
        raise ValueError('ACTIVE_PLATFORM_CONFIG: 活动主机映射必须完整覆盖固定席位')
    for slot, host in active_platforms.items():
        if host not in ('windows', 'linux') or slot not in platform_slots.get(host, ()):
            raise ValueError(f'ACTIVE_PLATFORM_CONFIG: {slot} 的活动主机须为登记了该席位的 windows 或 linux')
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
