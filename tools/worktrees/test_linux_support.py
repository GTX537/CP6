"""在 Windows 上用临时夹具核对双平台登记、只读状态和 Linux 进程归属。"""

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
        self.assertEqual(windows['slots'][0]['path'], 'D:/CP6-worktrees/wave17-dispatch-20261018')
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
        self.assertEqual(set(expected), {'DEV-1', 'DEV-2', 'INTEGRATION-1'})
        for platform in ('windows', 'linux'):
            with self.subTest(platform=platform):
                policy = manage.registry_config.load(path, platform=platform)
                self.assertEqual(policy.get('current_platform'), platform)
                self.assertEqual(policy.get('active_platforms'), expected)

    def test_schema3_rejects_incomplete_unknown_or_noncanonical_active_platforms(self):
        path = Path(manage.__file__).resolve().parents[2] / 'docs/development/worktrees/registry.json'
        registry = json.loads(path.read_text(encoding='utf-8'))
        valid = {'DEV-1': 'linux', 'DEV-2': 'windows', 'INTEGRATION-1': 'windows'}
        with tempfile.TemporaryDirectory() as temp:
            fixture = Path(temp) / 'registry.json'
            fixture.write_text(json.dumps(dict(registry, active_platforms=valid)), encoding='utf-8')
            for platform in ('windows', 'linux'):
                self.assertEqual(manage.registry_config.load(fixture, platform=platform)['active_platforms'], valid)
            for label, active_platforms in (
                ('缺席位', {'DEV-1': 'linux'}),
                ('未知席位', dict(valid, UNKNOWN='linux')),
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


if __name__ == '__main__':
    unittest.main()
