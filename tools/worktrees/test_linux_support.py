"""在 Windows 上用临时夹具核对双平台登记、只读状态和 Linux 进程归属。"""

import errno
import json
import os
from pathlib import Path, PurePosixPath, PureWindowsPath
import tempfile
import threading
import unittest
from unittest.mock import patch

import inventory
import manage
import run_tests


class RegistryTests(unittest.TestCase):
    def test_suite_constructs_child_environment_without_host_values(self):
        with tempfile.TemporaryDirectory() as temp:
            key = 'CP6_ENV_FIXTURE'
            previous = os.environ.get(key)
            os.environ[key] = 'untrusted-fixture'
            try:
                child = run_tests.test_environment(Path(temp), Path(temp) / 'git')
            finally:
                if previous is None:
                    del os.environ[key]
                else:
                    os.environ[key] = previous
            self.assertNotIn(key, child)
            self.assertEqual(child['HOME'], str(Path(temp) / 'home'))
            self.assertEqual(child['GIT_CONFIG_GLOBAL'], os.devnull)

    def test_windows_and_linux_resolve_independently(self):
        path = Path(manage.__file__).resolve().parents[2] / 'docs/development/worktrees/registry.json'
        windows = manage.registry_config.load(path, platform='windows',
                                              home=PureWindowsPath('C:/Users/test'),
                                              windows_root=PureWindowsPath('D:/'))
        linux = manage.registry_config.load(path, platform='linux', home=PurePosixPath('/home/test'))
        self.assertEqual(windows['primary_checkouts'][0]['path'], 'D:/CP6')
        self.assertEqual({s['id']: s['path'] for s in windows['slots']}, {
            'DEV-4': 'D:/CP6-worktrees/wave17-dispatch-20261018',
            'DEV-2': 'D:/CP6-worktrees/dev-2',
            'DEV-3': 'D:/CP6-worktrees/dev-3',
            'INTEGRATION-2': 'D:/CP6-worktrees/s02-00-20261012',
        })
        self.assertEqual(windows['retained_worktrees'], [])
        review = manage.registry_config.registered_seat(windows, 'INTEGRATION-2')
        self.assertEqual((review['status'], review['repository'], review['kind']), ('fixed', 'CP6', 'integration'))
        self.assertEqual(review['previous_slot'], 'INTEGRATION-1')
        self.assertEqual(review['port_range'], [55500, 55519])
        self.assertEqual((review['pg_port'], review['proxy_port']), (55500, 55501))
        self.assertNotIn('INTEGRATION-2', {seat['id'] for seat in linux['slots']})
        self.assertNotIn('retained_worktrees', linux)
        self.assertEqual(linux['primary_checkouts'][0]['path'], '/home/test/CP6')
        self.assertEqual(linux['slots'][0]['path'], '/home/test/CP6-worktrees/dev-1')
        self.assertNotIn('standby', json.dumps(windows).lower())
        for key in ('admission', 'retained_inventory'):
            self.assertIn('manage.ps1', windows[key])
            self.assertIn('manage.sh', windows[key])

    def test_schema3_shares_one_active_platform_per_slot(self):
        path = Path(manage.__file__).resolve().parents[2] / 'docs/development/worktrees/registry.json'
        expected = json.loads(path.read_text(encoding='utf-8')).get('active_platforms')
        self.assertIsInstance(expected, dict)
        self.assertEqual(set(expected), {'DEV-1', 'DEV-2', 'DEV-3', 'DEV-4', 'INTEGRATION-1', 'INTEGRATION-2'})
        self.assertEqual(expected['INTEGRATION-2'], 'windows')
        for platform in ('windows', 'linux'):
            with self.subTest(platform=platform):
                policy = manage.registry_config.load(path, platform=platform)
                self.assertEqual(policy.get('current_platform'), platform)
                self.assertEqual(policy.get('active_platforms'), expected)

    def test_third_development_seat_is_active_on_windows_and_kept_on_linux(self):
        path = Path(manage.__file__).resolve().parents[2] / 'docs/development/worktrees/registry.json'
        policy = manage.registry_config.load(path, platform='linux', home=PurePosixPath('/home/cp6'))
        development = [seat for seat in policy['slots'] if seat['kind'] == 'development']
        self.assertEqual([seat['id'] for seat in development], ['DEV-1', 'DEV-2', 'DEV-3'])
        third = development[-1]
        self.assertEqual(third['path'], '/home/cp6/CP6-worktrees/dev-3')
        self.assertEqual(third['repository'], 'CP6')
        self.assertEqual(third['port_range'], [55850, 55899])
        self.assertEqual((third['pg_port'], third['proxy_port']), (55850, 55851))
        self.assertEqual(policy['active_platforms']['DEV-3'], 'windows')
        windows = manage.registry_config.load(path, platform='windows', windows_root=PureWindowsPath('D:/'))
        local = manage.registry_config.registered_seat(windows, 'DEV-3')
        self.assertEqual(local['path'], 'D:/CP6-worktrees/dev-3')
        for key in ('repository', 'kind', 'status', 'port_range', 'pg_port', 'proxy_port'):
            self.assertEqual(local[key], third[key])

    def test_dev4_is_a_windows_only_development_seat(self):
        path = Path(manage.__file__).resolve().parents[2] / 'docs/development/worktrees/registry.json'
        windows = manage.registry_config.load(path, platform='windows', windows_root=PureWindowsPath('D:/'))
        self.assertEqual(windows['limits']['development_worktrees'], 4)
        self.assertEqual(windows['limits']['integration_worktrees'], 2)
        self.assertEqual(windows['active_platforms']['DEV-4'], 'windows')
        fourth = manage.registry_config.registered_seat(windows, 'DEV-4')
        self.assertEqual((fourth['kind'], fourth['repository']), ('development', 'CP6'))
        self.assertEqual(fourth['path'], 'D:/CP6-worktrees/wave17-dispatch-20261018')
        self.assertEqual(fourth['port_range'], [55950, 55999])
        self.assertEqual((fourth['pg_port'], fourth['proxy_port']), (55950, 55951))
        linux = manage.registry_config.load(path, platform='linux')
        self.assertNotIn('DEV-4', {seat['id'] for seat in linux['slots']})

    def test_legacy_registry_cannot_admit_dev4_without_platform_and_port_checks(self):
        with tempfile.TemporaryDirectory() as temp:
            fixture = Path(temp) / 'registry.json'
            for slot in ('DEV-4', 'INTEGRATION-2'):
                fixture.write_text(json.dumps(dict(schema_version=2, slots=[dict(id=slot)])), encoding='utf-8')
                with self.subTest(slot=slot), self.assertRaisesRegex(ValueError, '未经批准的席位编号'):
                    manage.registry_config.load(fixture, platform='windows')

    def test_second_integration_seat_requires_windows_and_two_global_slots(self):
        path = Path(manage.__file__).resolve().parents[2] / 'docs/development/worktrees/registry.json'
        registry = json.loads(path.read_text(encoding='utf-8'))
        with tempfile.TemporaryDirectory() as temp:
            fixture = Path(temp) / 'registry.json'
            for platform, slot in (('linux', 'INTEGRATION-1'), ('windows', 'INTEGRATION-2')):
                policy = manage.registry_config.load(path, platform=platform)
                self.assertEqual(policy['limits']['integration_worktrees'], 2)
                self.assertEqual([s['id'] for s in policy['slots'] if s['kind'] == 'integration'], [slot])
            registry['limits']['integration_worktrees'] = 1
            fixture.write_text(json.dumps(registry), encoding='utf-8')
            for platform in ('windows', 'linux'):
                with self.assertRaisesRegex(ValueError, '^QUOTA: 固定 integration'):
                    manage.registry_config.load(fixture, platform=platform)
            registry['limits']['integration_worktrees'] = 2
            registry['platforms']['linux']['slots'].append(dict(id='INTEGRATION-2', kind='integration'))
            registry['active_platforms']['INTEGRATION-2'] = 'linux'
            fixture.write_text(json.dumps(registry), encoding='utf-8')
            for platform in ('windows', 'linux'):
                with self.assertRaisesRegex(ValueError, '^POLICY: .*INTEGRATION-2'):
                    manage.registry_config.load(fixture, platform=platform)

    def test_windows_rejects_incomplete_overlapping_or_default_postgres_ports(self):
        path = Path(manage.__file__).resolve().parents[2] / 'docs/development/worktrees/registry.json'
        source = path.read_text(encoding='utf-8')
        with tempfile.TemporaryDirectory() as temp:
            fixture = Path(temp) / 'registry.json'
            for first, last, message, missing in ((55949, 55950, '区间重叠', None), (5431, 5433, '5432', None),
                                                  (0, 0, '区间无效', 'DEV-4'), (0, 0, '区间无效', 'DEV-3')):
                with self.subTest(first=first, missing=missing):
                    registry = json.loads(source)
                    slots = {s['id']: s for s in registry['platforms']['windows']['slots']}
                    if first:
                        slots['DEV-2'].update(port_range=[first, last], pg_port=first, proxy_port=last)
                    else:
                        for key in ('port_range', 'pg_port', 'proxy_port'):
                            slots[missing].pop(key)
                    fixture.write_text(json.dumps(registry), encoding='utf-8')
                    for platform in ('windows', 'linux'):
                        with self.assertRaisesRegex(ValueError, message):
                            manage.registry_config.load(fixture, platform=platform)

    def test_cross_platform_port_ranges_include_inactive_registrations(self):
        path = Path(manage.__file__).resolve().parents[2] / 'docs/development/worktrees/registry.json'
        source = path.read_text(encoding='utf-8')
        with tempfile.TemporaryDirectory() as temp:
            fixture = Path(temp) / 'registry.json'
            for slot, first, last, error in (
                    ('DEV-2', 55471, 55479, None), ('DEV-2', 55473, 55478, None),
                    ('DEV-2', 55470, 55479, None), ('DEV-2', 55470, 55477, '包含'),
                    ('DEV-2', 55700, 55710, '包含'), ('INTEGRATION-2', 55480, 55499, '区间重叠'),
                    ('INTEGRATION-2', 55499, 55510, '区间重叠'), ('INTEGRATION-2', 55500, 55510, None)):
                registry = json.loads(source)
                windows = {seat['id']: seat for seat in registry['platforms']['windows']['slots']}
                windows[slot].update(port_range=[first, last], pg_port=first, proxy_port=last)
                fixture.write_text(json.dumps(registry), encoding='utf-8')
                for platform in ('windows', 'linux'):
                    with self.subTest(platform=platform, slot=slot, first=first, last=last):
                        if error:
                            with self.assertRaisesRegex(ValueError, error):
                                manage.registry_config.load(fixture, platform=platform)
                        else:
                            policy = manage.registry_config.load(fixture, platform=platform)
                            self.assertEqual(policy['active_platforms']['DEV-2'], 'windows')
                            if platform == 'windows':
                                seat = manage.registry_config.registered_seat(policy, slot)
                                self.assertEqual(seat['port_range'], [first, last])

    def test_windows_allows_a_third_development_seat_only_for_dev3(self):
        path = Path(manage.__file__).resolve().parents[2] / 'docs/development/worktrees/registry.json'
        registry = json.loads(path.read_text(encoding='utf-8'))
        registry['platforms']['windows']['slots'].append(
            dict(id='DEV-1', kind='development', path='@windows/CP6-worktrees/another'))
        with tempfile.TemporaryDirectory() as temp:
            fixture = Path(temp) / 'registry.json'
            for first, third, limit in (('windows', 'linux', 2), ('windows', 'windows', 3),
                                        ('linux', 'windows', None), ('linux', 'linux', None)):
                registry['active_platforms'].update({'DEV-1': first, 'DEV-2': 'windows', 'DEV-3': third})
                fixture.write_text(json.dumps(registry), encoding='utf-8')
                for platform in ('windows', 'linux'):
                    with self.subTest(platform=platform, first=first, third=third):
                        if limit is None:
                            policy = manage.registry_config.load(fixture, platform=platform)
                            self.assertEqual(policy['active_platforms']['DEV-3'], third)
                        else:
                            with self.assertRaisesRegex(ValueError, f'^QUOTA: Windows 最多同时启用 {limit} 个'):
                                manage.registry_config.load(fixture, platform=platform)

    def test_registry_rejects_seat_kind_that_does_not_match_its_id(self):
        path = Path(manage.__file__).resolve().parents[2] / 'docs/development/worktrees/registry.json'
        source = path.read_text(encoding='utf-8')
        with tempfile.TemporaryDirectory() as temp:
            fixture = Path(temp) / 'registry.json'
            for host, changes in (
                    # 互换后四仓仍为 4 开发、2 集成，只能靠编号与类型的对应关系拒绝。
                    ('windows', {'DEV-3': 'integration', 'INTEGRATION-2': 'development'}),
                    ('windows', {'DEV-3': 'integration'}), ('windows', {'INTEGRATION-2': 'development'}),
                    ('linux', {'DEV-1': 'integration', 'INTEGRATION-1': 'development'}),
                    ('linux', {'DEV-3': 'integration'}), ('windows', {'DEV-4': 'unknown'})):
                registry = json.loads(source)
                for seat in registry['platforms'][host]['slots']:
                    seat['kind'] = changes.get(seat['id'], seat['kind'])
                fixture.write_text(json.dumps(registry), encoding='utf-8')
                for platform in ('windows', 'linux'):
                    with self.subTest(host=host, changes=changes, platform=platform):
                        with self.assertRaisesRegex(ValueError, '^POLICY: .*类型无效'):
                            manage.registry_config.load(fixture, platform=platform)

    def test_windows_rejects_shared_paths_including_retained_and_replacement_paths(self):
        path = Path(manage.__file__).resolve().parents[2] / 'docs/development/worktrees/registry.json'
        source = path.read_text(encoding='utf-8')
        with tempfile.TemporaryDirectory() as temp:
            fixture = Path(temp) / 'registry.json'
            for field, destination in (('path', 'WAVE17-dispatch-20261018'),
                                       ('replacement_path', 'S02-00-20261012'),
                                       ('replacement_path', 'RETAINED')):
                registry = json.loads(source)
                registry['platforms']['windows']['retained_worktrees'] = [
                    dict(path='@windows/CP6-worktrees/retained', status='retained', repository='CP6')]
                slots = {s['id']: s for s in registry['platforms']['windows']['slots']}
                slots['DEV-2'][field] = f'@windows/CP6-worktrees/{destination}'
                fixture.write_text(json.dumps(registry), encoding='utf-8')
                for platform in ('windows', 'linux'):
                    with self.subTest(field=field, platform=platform), self.assertRaisesRegex(ValueError, '路径重复'):
                        manage.registry_config.load(fixture, platform=platform)

    def test_schema3_rejects_cross_host_excess_and_overlapping_linux_ports(self):
        path = Path(manage.__file__).resolve().parents[2] / 'docs/development/worktrees/registry.json'
        source = path.read_text(encoding='utf-8')
        with tempfile.TemporaryDirectory() as temp:
            fixture = Path(temp) / 'registry.json'
            for slot_id, kind in (('DEV-5', 'development'), ('INTEGRATION-3', 'integration')):
                with self.subTest(slot=slot_id):
                    registry = json.loads(source)
                    registry['active_platforms'][slot_id] = 'windows'
                    registry['platforms']['windows']['slots'].append(
                        dict(id=slot_id, kind=kind, path=f'@windows/CP6-worktrees/{slot_id.lower()}'))
                    fixture.write_text(json.dumps(registry), encoding='utf-8')
                    for platform in ('windows', 'linux'):
                        with self.assertRaisesRegex(ValueError, '^QUOTA:'):
                            manage.registry_config.load(fixture, platform=platform)
            registry = json.loads(source)
            registry['platforms']['linux']['slots'][1]['port_range'][0] = 55464
            fixture.write_text(json.dumps(registry), encoding='utf-8')
            for platform in ('linux', 'windows'):
                with self.assertRaisesRegex(ValueError, '席位端口区间重叠'):
                    manage.registry_config.load(fixture, platform=platform)

    def test_registry_rejects_renamed_seat_even_within_quota(self):
        path = Path(manage.__file__).resolve().parents[2] / 'docs/development/worktrees/registry.json'
        registry = json.loads(path.read_text(encoding='utf-8'))
        for layout in registry['platforms'].values():
            next(s for s in layout['slots'] if s['id'] == 'DEV-2')['id'] = 'DEV-5'
        registry['active_platforms']['DEV-5'] = registry['active_platforms'].pop('DEV-2')
        legacy = dict(schema_version=2, slots=registry['platforms']['windows']['slots'])
        with tempfile.TemporaryDirectory() as temp:
            fixture = Path(temp) / 'registry.json'
            for data in (registry, legacy):
                fixture.write_text(json.dumps(data), encoding='utf-8')
                for platform in ('linux', 'windows'):
                    with self.subTest(schema=data['schema_version'], platform=platform):
                        with self.assertRaisesRegex(ValueError, '未经批准的席位编号'):
                            manage.registry_config.load(fixture, platform=platform)

    def test_schema3_rejects_incomplete_unknown_or_noncanonical_active_platforms(self):
        path = Path(manage.__file__).resolve().parents[2] / 'docs/development/worktrees/registry.json'
        registry = json.loads(path.read_text(encoding='utf-8'))
        valid = {'DEV-1': 'linux', 'DEV-2': 'windows', 'DEV-3': 'windows', 'DEV-4': 'windows',
                 'INTEGRATION-1': 'linux', 'INTEGRATION-2': 'windows'}
        with tempfile.TemporaryDirectory() as temp:
            fixture = Path(temp) / 'registry.json'
            fixture.write_text(json.dumps(dict(registry, active_platforms=valid)), encoding='utf-8')
            for platform in ('windows', 'linux'):
                self.assertEqual(manage.registry_config.load(fixture, platform=platform)['active_platforms'], valid)
            for label, active_platforms in (
                ('缺席位', {'DEV-1': 'linux'}),
                ('未知席位', dict(valid, UNKNOWN='linux')),
                ('原开发席不再登记 Windows 路径', {**valid, 'DEV-1': 'windows'}),
                ('原复核席不再登记 Windows 路径', {**valid, 'INTEGRATION-1': 'windows'}),
                ('本机复核席未登记 Linux 路径', {**valid, 'INTEGRATION-2': 'linux'}),
                ('仅 Windows 登记的席位转为 Linux', {**valid, 'DEV-4': 'linux'}),
                ('非法值', {**valid, 'DEV-1': 'darwin'}),
                ('大小写变体', {**valid, 'DEV-1': 'Linux'}),
                ('空值', {**valid, 'DEV-1': None}),
                ('映射为 null', None),
            ):
                with self.subTest(label=label):
                    fixture.write_text(json.dumps(dict(registry, active_platforms=active_platforms)), encoding='utf-8')
                    with self.assertRaisesRegex(ValueError, '^ACTIVE_PLATFORM_CONFIG:'):
                        manage.registry_config.load(fixture, platform='windows')

    def test_status_does_not_create_lock_or_state_and_keeps_old_state_bytes(self):
        with tempfile.TemporaryDirectory() as temp:
            state = Path(temp) / 'missing' / 'state.json'
            policy = dict(slots=[{'id': 'DEV-1'}], current_platform='windows', active_platforms={'DEV-1': 'windows'})
            manager = manage.Manager(policy, state, None)
            self.assertIsNone(manager.status()['slots']['DEV-1']['task'])
            self.assertFalse(state.parent.exists())
            state.parent.mkdir()
            old = b'{"schema_version":2,"slots":{},"tasks":{},"legacy":"keep"}\n'
            state.write_bytes(old)
            self.assertEqual(manager.status()['legacy'], 'keep')
            self.assertEqual(list(state.parent.iterdir()), [state])
            self.assertEqual(state.read_bytes(), old)

    @unittest.skipUnless(os.name == 'nt', '验证 Windows 文件共享标志')
    def test_windows_status_reader_waits_for_existing_writer_without_modifying_lock(self):
        with tempfile.TemporaryDirectory() as temp:
            path = Path(temp) / 'state.json'
            lock = path.with_suffix('.lock')
            lock.write_bytes(b'legacy-lock')
            manager = manage.Manager(dict(slots=[], current_platform='windows', active_platforms={}), path, None)
            manager.write(dict(schema_version=2, tasks={}, slots={}, version='first'))
            started, finished = threading.Event(), threading.Event()
            results = []

            def read():
                started.set()
                results.append(manager.status()['version'])
                finished.set()

            with manage.exclusive(lock):
                reader = threading.Thread(target=read)
                reader.start()
                self.assertTrue(started.wait(2))
                self.assertFalse(finished.wait(.15))
                manager.write(dict(schema_version=2, tasks={}, slots={}, version='second'))
            reader.join(2)
            self.assertEqual(results, ['second'])
            self.assertEqual(lock.read_bytes(), b'legacy-lock')


class LinuxProcessTests(unittest.TestCase):
    def test_foreign_uid_cmdline_is_never_opened_and_owned_values_are_not_returned(self):
        scan = inventory.process_scan
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            for pid in ('12', '13', '14'):
                proc = root / pid
                proc.mkdir()
                (proc / 'cgroup').write_text('0::/user.slice/other.service\n')
                (proc / 'comm').write_text('worker\n')
                (proc / 'cmdline').write_bytes(b'worker\0--file=/home/test/CP6-worktrees/dev-1/a\0fixture-only\0')
            reads = []
            real_read = scan.read_cmdline

            def observe(path):
                reads.append(path.parent.name)
                return real_read(path)

            with patch.object(scan, 'read_cmdline', side_effect=observe):
                rows, errors = scan.linux_matches({'DEV-1': '/home/test/CP6-worktrees/dev-1'}, root,
                                                 uid=123, owner=lambda proc: 124 if proc.name == '12' else 123,
                                                 excluded={14})
            self.assertEqual(reads, ['13'])
            self.assertEqual(rows, {'DEV-1': [{'pid': 13, 'name': 'worker'}]})
            self.assertEqual(errors, [])

    def test_managed_cgroup_requires_live_unit_and_matching_main_pid(self):
        scan = inventory.process_scan
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            cgroup = '/user.slice/user-123.slice/user@123.service/app.slice/cp6-seat@DEV-1.service'
            for pid in ('31', '32'):
                proc = root / pid
                proc.mkdir()
                (proc / 'comm').write_text('worker\n')
                (proc / 'cgroup').write_text(f'0::{cgroup}\n')
            unit = scan.Unit('cp6-seat@DEV-1.service', cgroup, 31, 'f' * 32, 'active')
            args = ({'DEV-1': '/home/test/CP6-worktrees/dev-1'}, root)
            options = dict(uid=123, owner=lambda _: 123, excluded=set())
            rows, errors = scan.linux_matches(*args, **options, unit_query=lambda _: unit)
            self.assertEqual([row['pid'] for row in rows['DEV-1']], [31, 32])
            self.assertEqual(errors, [])
            rows, errors = scan.linux_matches(*args, **options, unit_query=lambda _: None)
            self.assertEqual(rows['DEV-1'], [])
            self.assertTrue(errors)

            (root / '31' / 'cgroup').write_text('0::/user.slice/elsewhere.service\n')
            (root / '31' / 'cmdline').write_bytes(b'')
            rows, errors = scan.linux_matches(*args, **options, unit_query=lambda _: unit)
            self.assertEqual(rows['DEV-1'], [])
            self.assertIn(32, errors)

    def test_dev3_service_is_attributed_without_using_process_paths(self):
        scan = inventory.process_scan
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            proc = root / '42'
            proc.mkdir()
            (proc / 'comm').write_text('worker\n')
            for service in ('cp6-seat@DEV-3.service', 'cp6-pg@DEV-3.service'):
                with self.subTest(service=service):
                    cgroup = f'/user.slice/user-123.slice/user@123.service/app.slice/{service}'
                    (proc / 'cgroup').write_text(f'0::{cgroup}\n')
                    unit = scan.Unit(service, cgroup, 42, 'f' * 32, 'active')
                    rows, errors = scan.linux_matches(
                        {'DEV-3': '/home/cp6/CP6-worktrees/dev-3'}, root, uid=123,
                        owner=lambda _: 123, excluded=set(), unit_query=lambda _: unit)
                    self.assertEqual(rows['DEV-3'], [{'pid': 42, 'name': 'worker'}])
                    self.assertEqual(errors, [])

    def test_service_attribution_requires_local_registration(self):
        scan = inventory.process_scan
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            proc = root / '42'
            proc.mkdir()
            (proc / 'comm').write_text('worker\n')
            service = 'cp6-seat@DEV-3.service'
            cgroup = f'/user.slice/user-123.slice/user@123.service/app.slice/{service}'
            (proc / 'cgroup').write_text(f'0::{cgroup}\n')
            unit = scan.Unit(service, cgroup, 42, 'f' * 32, 'active')
            rows, errors = scan.linux_matches({'DEV-1': '/work/other'}, root, uid=123, owner=lambda _: 123,
                                              excluded=set(), unit_query=lambda _: unit)
            self.assertEqual(rows, {'DEV-1': []})
            self.assertEqual(errors, [])

    def test_scan_rejects_unapproved_ids_and_preserves_inventory_paths(self):
        scan = inventory.process_scan
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            proc = root / '42'
            proc.mkdir()
            (proc / 'comm').write_text('worker\n')
            (proc / 'cmdline').write_bytes(b'worker\0')
            options = dict(uid=123, owner=lambda _: 123, excluded=set())
            with patch.object(scan.os, 'readlink', return_value='/work/fixture/worker'):
                for name in ('DEV-4', 'dev-1'):
                    with self.subTest(slot=name):
                        service = f'cp6-seat@{name}.service'
                        (proc / 'cgroup').write_text(f'0::/app.slice/{service}\n')
                        self.assertIsNone(scan.SERVICE.fullmatch(service))
                        with self.assertRaisesRegex(ValueError, '未经批准的席位编号'):
                            scan.linux_matches({name: '/work/fixture'}, root, **options)
                rows, errors = scan.linux_matches({'/work/fixture': '/work/fixture'}, root, **options)
                self.assertEqual(rows['/work/fixture'], [{'pid': 42, 'name': 'worker'}])
                self.assertEqual(errors, [])

    def test_malformed_cgroup_cannot_be_used_to_confirm_idle_seat(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            pid = root / '17'
            pid.mkdir()
            (pid / 'cgroup').write_text('1:name=systemd:/legacy\n')
            (pid / 'cmdline').write_bytes(b'ordinary\0')
            rows, errors = inventory.process_scan.linux_matches({'DEV-1': '/home/test/dev-1'}, root,
                                                                 uid=123, owner=lambda _: 123, excluded=set())
            self.assertEqual(rows['DEV-1'], [])
            self.assertEqual(errors, [17])

    def test_proc_status_supplies_uid_even_if_kernel_changes_directory_owner(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            pid = root / '17'
            pid.mkdir()
            (pid / 'status').write_text('Name:\tworker\nUid:\t123\t123\t123\t123\n')
            self.assertEqual(inventory.process_scan.process_uid(pid), 123)


class LinuxProcessProbeTests(unittest.TestCase):
    SESSION = '/user.slice/user-123.slice/session-1.scope'
    USER_INIT = '/user.slice/user-123.slice/user@123.service/init.scope'
    APP_SCOPE = '/user.slice/user-123.slice/user@123.service/app.slice/worker.scope'
    SSH_AGENT = '/user.slice/user-123.slice/user@123.service/app.slice/ssh-agent.service'
    WORKTREE = '/home/test/CP6-worktrees/dev-1'
    DISPATCH = '/home/test/CP6-test-artifacts/dispatch/DEV-2'

    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.proc_root = Path(temp.name)
        self.process = self.proc_root / '17'
        self.process.mkdir()
        (self.process / 'status').write_text('Name:\tworker\nUid:\t123\t123\t123\t123\n', encoding='utf-8')
        self.denied = PermissionError(errno.EACCES, '夹具拒绝访问')
        self.missing = FileNotFoundError(errno.ENOENT, '夹具链接不存在')

    def write_stat(self, state, threads):
        # comm 可包含空格和右括号，字段 20 的线程数位于中间。
        fields = [state, *(['0'] * 16), str(threads), *(['0'] * 32)]
        (self.process / 'stat').write_bytes(f"17 (worker) side) {' '.join(fields)}\n".encode('ascii'))

    def scan(self, *, cgroup=SESSION, cwd='', executable='', arguments=b'worker\0', name='worker', disappears=False):
        (self.process / 'cgroup').write_text(f'0::{cgroup}\n', encoding='utf-8')
        (self.process / 'cmdline').write_bytes(arguments)
        (self.process / 'comm').write_text(f'{name}\n', encoding='utf-8')

        def readlink(path):
            target = {'cwd': cwd, 'exe': executable}[path.name]
            if disappears and path.name == 'cwd':
                self.process.rename(self.proc_root / 'exited')
            if isinstance(target, OSError):
                raise target
            return target

        scanner = inventory.process_scan
        with patch.object(scanner.os, 'readlink', side_effect=readlink):
            return scanner.linux_matches({'DEV-1': self.WORKTREE, 'DEV-2': self.DISPATCH},
                                         self.proc_root, uid=123, excluded=set())

    def assert_partial(self, result):
        self.assertEqual(result, ({'DEV-1': [], 'DEV-2': []}, [17]))
        backend = manage.GitBackend(dict(primary_checkouts=[], slots=[dict(id='DEV-1', path=self.WORKTREE)]))
        with patch.object(manage.sys, 'platform', 'linux'), \
                patch.object(inventory.process_scan, 'linux_matches', return_value=result), \
                self.assertRaisesRegex(manage.Refusal, r'^PROCESS_SCAN_PARTIAL: .*\[17\]'):
            backend.workspace_processes(self.WORKTREE)

    def test_exact_ssh_agent_cgroup_skips_permission_denied_without_cmdline(self):
        for cwd, exe in ((self.denied, self.denied), (self.denied, '/usr/bin/worker'), ('/', self.denied)):
            with self.subTest(cwd=cwd, exe=exe), patch.object(inventory.process_scan, 'read_cmdline') as read:
                result = self.scan(cgroup=self.SSH_AGENT, cwd=cwd, executable=exe, name='worker')
                self.assertEqual(result, ({'DEV-1': [], 'DEV-2': []}, []))
                read.assert_not_called()

    def test_ssh_agent_lookalikes_and_other_user_cgroups_remain_partial(self):
        for cgroup in (
            self.SSH_AGENT.removesuffix('.service'),
            self.SSH_AGENT + '.evil',
            self.SSH_AGENT + '/child',
            self.SSH_AGENT + '/',
            self.SSH_AGENT.replace('/app.slice/', '/app.slice//'),
            self.SESSION + '/ssh-agent.service',
            self.SSH_AGENT.replace('/app.slice/', '/session-7.scope/'),
            self.SSH_AGENT.replace('123', '124'),
            self.SSH_AGENT.replace('user@123', 'user@124'),
            self.SSH_AGENT.replace('user-123', 'user-124'),
        ):
            with self.subTest(cgroup=cgroup):
                self.assert_partial(self.scan(cgroup=cgroup, cwd=self.denied, executable=self.denied,
                                              name='ssh-agent', arguments=b'/usr/bin/ssh-agent\0-D\0'))

    def test_ssh_agent_cgroup_read_failure_remains_partial(self):
        for error in (self.denied, self.missing, OSError(errno.EIO, '夹具读取失败')):
            with self.subTest(error=error), patch.object(inventory.process_scan, 'read_cgroup', side_effect=error):
                self.assert_partial(self.scan(cgroup=self.SSH_AGENT, cwd=self.denied, executable=self.denied))

    def test_unreadable_login_scope_does_not_get_ssh_agent_exemption(self):
        with patch.object(inventory.process_scan, 'read_cmdline', side_effect=self.denied) as read:
            self.assert_partial(self.scan(cgroup=self.SESSION, cwd=self.denied, executable=self.denied,
                                          name='ssh-agent'))
        read.assert_called_once_with(self.process / 'cmdline')

    def test_ssh_agent_cgroup_keeps_readable_seat_evidence(self):
        for cwd, exe in ((self.WORKTREE, '/usr/bin/worker'), (self.WORKTREE, self.denied),
                         (self.denied, self.WORKTREE + '/worker')):
            with self.subTest(cwd=cwd, exe=exe):
                self.assertEqual(self.scan(cgroup=self.SSH_AGENT, cwd=cwd, executable=exe),
                                 ({'DEV-1': [{'pid': 17, 'name': 'worker'}], 'DEV-2': []}, []))

    def test_ssh_agent_cgroup_does_not_mask_missing_links_or_other_io_errors(self):
        for error in (self.missing, OSError(errno.EIO, '夹具读取失败')):
            with self.subTest(error=error):
                self.assert_partial(self.scan(cgroup=self.SSH_AGENT, cwd=error, executable=error))
        self.assert_partial(self.scan(cgroup=self.SSH_AGENT, cwd=self.denied, executable=self.missing))
        with patch.object(inventory.process_scan, 'read_cmdline', side_effect=self.denied):
            self.assert_partial(self.scan(cgroup=self.SSH_AGENT, cwd='/', executable='/usr/bin/worker'))

    def test_unreadable_login_session_without_seat_arguments_is_unrelated(self):
        for name in ('sshd-session', 'sftp-server'):
            with self.subTest(name=name):
                self.assertEqual(self.scan(cwd=self.denied, executable=self.denied, name=name),
                                 ({'DEV-1': [], 'DEV-2': []}, []))

    def test_unreadable_user_manager_without_seat_arguments_is_unrelated(self):
        for name in ('systemd', '(sd-pam)'):
            with self.subTest(name=name):
                self.assertEqual(self.scan(cgroup=self.USER_INIT, cwd=self.denied, executable=self.denied,
                                           arguments=b'systemd\0--user\0', name=name),
                                 ({'DEV-1': [], 'DEV-2': []}, []))

    def test_readable_login_session_cwd_matches_worktree(self):
        self.assertEqual(self.scan(cwd=self.WORKTREE + '/tools'),
                         ({'DEV-1': [{'pid': 17, 'name': 'worker'}], 'DEV-2': []}, []))

    def test_readable_seat_link_is_used_when_other_link_is_denied(self):
        for cwd, executable in ((self.WORKTREE, self.denied), (self.denied, self.WORKTREE + '/worker')):
            with self.subTest(cwd=cwd, executable=executable):
                self.assertEqual(self.scan(cwd=cwd, executable=executable),
                                 ({'DEV-1': [{'pid': 17, 'name': 'worker'}], 'DEV-2': []}, []))

    def test_unreadable_login_session_matches_absolute_seat_arguments(self):
        arguments = f'worker\0{self.WORKTREE}/tools\0--output={self.DISPATCH}/result\0'.encode()
        rows, errors = self.scan(cwd=self.denied, executable=self.denied, arguments=arguments)
        self.assertEqual(rows, {'DEV-1': [{'pid': 17, 'name': 'worker'}], 'DEV-2': [{'pid': 17, 'name': 'worker'}]})
        self.assertEqual(errors, [])

    def test_user_manager_needs_readable_cmdline_to_confirm_unrelated(self):
        with patch.object(inventory.process_scan, 'read_cmdline', side_effect=self.denied) as read:
            self.assertEqual(self.scan(cgroup=self.USER_INIT, cwd=self.denied, executable=self.denied),
                             ({'DEV-1': [], 'DEV-2': []}, [17]))
        read.assert_called_once_with(self.process / 'cmdline')

    def test_unreadable_app_scope_remains_partial(self):
        self.assertEqual(self.scan(cgroup=self.APP_SCOPE, cwd=self.denied, name='sshd-session'),
                         ({'DEV-1': [], 'DEV-2': []}, [17]))

    def test_lookalike_cgroups_remain_partial(self):
        for cgroup in (
            '/user.slice/user-124.slice/session-1.scope',
            '/user.slice/user-123.slice/user@123.service/app.slice/session-1.scope',
            '/user.slice/user-123.slice/session-1.scope/nested',
            '/user.slice/user-123.slice/other.service/init.scope',
            '/user.slice/user-123.slice/user@124.service/init.scope',
            '/user.slice/user-123.slice/session-1z.scope',
        ):
            with self.subTest(cgroup=cgroup):
                self.assertEqual(self.scan(cgroup=cgroup, cwd=self.denied, name='systemd'),
                                 ({'DEV-1': [], 'DEV-2': []}, [17]))

    def test_esrch_is_ignored_after_process_disappears(self):
        exited = OSError(errno.ESRCH, '夹具进程已退出')
        self.assertEqual(self.scan(cwd=exited, disappears=True), ({'DEV-1': [], 'DEV-2': []}, []))
        self.assertFalse(self.process.exists())

    def test_esrch_is_partial_while_process_directory_still_exists(self):
        self.assertEqual(self.scan(cwd=ProcessLookupError(errno.ESRCH, '夹具进程仍存在')),
                         ({'DEV-1': [], 'DEV-2': []}, [17]))
        self.assertTrue(self.process.is_dir())

    def test_enoent_is_ignored_after_process_disappears(self):
        self.assertEqual(self.scan(cgroup=self.APP_SCOPE, cwd=self.missing, executable=self.missing, disappears=True),
                         ({'DEV-1': [], 'DEV-2': []}, []))
        self.assertFalse(self.process.exists())

    def test_enoent_for_both_links_is_partial_while_process_exists_in_app_scope(self):
        self.assertEqual(self.scan(cgroup=self.APP_SCOPE, cwd=self.missing, executable=self.missing),
                         ({'DEV-1': [], 'DEV-2': []}, [17]))
        self.assertTrue(self.process.is_dir())

    def test_enoent_for_one_link_is_partial_when_other_link_misses_seat(self):
        for cwd, executable in ((self.missing, '/usr/bin/worker'), ('/home/test', self.missing)):
            with self.subTest(cwd=cwd, executable=executable):
                self.assertEqual(self.scan(cgroup=self.APP_SCOPE, cwd=cwd, executable=executable),
                                 ({'DEV-1': [], 'DEV-2': []}, [17]))

    def test_enoent_for_one_link_preserves_match_from_other_link(self):
        for cwd, executable in ((self.missing, self.WORKTREE + '/worker'), (self.WORKTREE, self.missing)):
            with self.subTest(cwd=cwd, executable=executable):
                self.assertEqual(self.scan(cgroup=self.APP_SCOPE, cwd=cwd, executable=executable),
                                 ({'DEV-1': [{'pid': 17, 'name': 'worker'}], 'DEV-2': []}, []))

    def test_enoent_for_both_links_preserves_absolute_cmdline_match(self):
        arguments = f'worker\0--output={self.DISPATCH}/result\0'.encode()
        self.assertEqual(self.scan(cgroup=self.APP_SCOPE, cwd=self.missing, executable=self.missing,
                                   arguments=arguments),
                         ({'DEV-1': [], 'DEV-2': [{'pid': 17, 'name': 'worker'}]}, []))

    def test_single_threaded_zombie_with_missing_links_is_unrelated(self):
        self.write_stat('Z', 1)
        self.assertEqual(self.scan(cgroup=self.APP_SCOPE, cwd=self.missing, executable=self.missing, arguments=b''),
                         ({'DEV-1': [], 'DEV-2': []}, []))

    def test_zombie_leader_with_other_threads_is_partial(self):
        self.write_stat('Z', 2)
        self.assertEqual(self.scan(cgroup=self.APP_SCOPE, cwd=self.missing, executable=self.missing, arguments=b''),
                         ({'DEV-1': [], 'DEV-2': []}, [17]))

    def test_missing_links_with_unknown_zombie_thread_count_are_partial(self):
        for stat in (b'17 (worker) Z 0\n', f"17 (worker) Z {'0 ' * 17}\n".encode('ascii')):
            with self.subTest(stat=stat):
                (self.process / 'stat').write_bytes(stat)
                self.assertEqual(self.scan(cgroup=self.APP_SCOPE, cwd=self.missing, executable=self.missing),
                                 ({'DEV-1': [], 'DEV-2': []}, [17]))

    def test_login_scope_permission_exception_does_not_cover_missing_links(self):
        self.write_stat('S', 1)
        self.assertEqual(self.scan(cwd=self.missing, executable=self.missing),
                         ({'DEV-1': [], 'DEV-2': []}, [17]))


if __name__ == '__main__':
    unittest.main()
