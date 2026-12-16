"""不启动真实服务，用临时夹具验证 Linux 派发的拒绝路径和挂载合同。"""

import errno
import json
import os
from pathlib import Path
import stat
import tempfile
from types import SimpleNamespace
import unittest
from unittest.mock import patch


class LinuxSeatTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name).resolve()
        self.repo = self.root / 'repo'
        self.worktree = self.root / 'worktrees' / 'dev-1'
        self.other = self.root / 'worktrees' / 'dev-2'
        self.control = self.root / 'control'
        self.dispatch = self.root / 'dispatch'
        self.data = self.root / 'data'
        self.run = self.dispatch / 'DEV-1' / 'CARD-42'
        self.slot = dict(id='DEV-1', path=str(self.worktree), repository='CP6',
                         port_range=[55440, 55464], pg_port=55440, proxy_port=55441)
        self.policy = dict(schema_version=3, current_platform='linux',
                           primary_checkouts=[dict(repository='CP6', path=str(self.repo))],
                           slots=[self.slot, dict(id='DEV-2', path=str(self.other), repository='CP6',
                                                  port_range=[55471, 55479], pg_port=55471, proxy_port=55472)],
                           linux_runtime=dict(control=str(self.control), dispatch=str(self.dispatch), data=str(self.data),
                                              postgres_bin='/usr/lib/postgresql/18/bin'))
        for path in (self.repo, self.worktree, self.other, self.control, self.run, self.data):
            path.mkdir(parents=True)
        self.task = dict(task='CARD-42', repository='CP6', owner='CP6-EXEC', branch='codex/card-42',
                         workspace=str(self.worktree), slot='DEV-1', status='active')
        self.state = dict(schema_version=2, slots={'DEV-1': {**self.slot, 'task': 'CP6:CARD-42'}},
                          tasks={'CP6:CARD-42': self.task})
        self.request = dict(task='CARD-42', mode='seat', dispatch=str(self.run))

    def plan(self):
        import linux_seat
        return linux_seat.plan_dispatch(self.policy, self.state, 'DEV-1', self.request)

    def test_dev3_can_dispatch_through_registered_linux_service(self):
        import linux_runtime
        import linux_seat
        third_path = self.worktree.parent / 'dev-3'
        third_path.mkdir()
        third = dict(self.slot, id='DEV-3', path=str(third_path), port_range=[55850, 55899],
                     pg_port=55850, proxy_port=55851)
        self.policy['slots'].append(third)
        key = 'CP6:CARD-42'
        self.state['slots']['DEV-3'] = dict(third, task=key)
        self.state['tasks'][key] = dict(self.task, slot='DEV-3', workspace=str(third_path))
        dispatch = self.dispatch / 'DEV-3' / 'CARD-42'
        dispatch.mkdir(parents=True)
        request = dict(self.request, dispatch=str(dispatch))
        plan = linux_seat.plan_dispatch(self.policy, self.state, 'DEV-3', request)
        self.assertEqual(plan.workspace, third_path)
        self.assertEqual(plan.seat['pg_port'], 55850)
        with patch.object(linux_runtime.registry_config, 'load', return_value=self.policy), \
                patch.object(linux_runtime, 'launch', return_value=0) as launch:
            self.assertEqual(linux_runtime.main(['launch', 'DEV-3']), 0)
            launch.assert_called_once_with(self.policy, 'DEV-3')
            with self.assertRaisesRegex(ValueError, '席位无效'):
                linux_runtime.main(['launch', 'DEV-4'])

    def test_service_and_dispatch_reject_missing_or_unapproved_seat(self):
        import linux_runtime
        import linux_seat
        for name, registered in (('DEV-3', False), ('DEV-4', True), ('dev-1', True)):
            with self.subTest(slot=name, registered=registered):
                policy = dict(self.policy)
                if registered:
                    policy['slots'] = [dict(self.slot, id=name)]
                with patch.object(linux_runtime.registry_config, 'load', return_value=policy), \
                        patch.object(linux_runtime, 'launch') as launch:
                    with self.assertRaisesRegex(ValueError, '席位无效'):
                        linux_runtime.main(['launch', name])
                    launch.assert_not_called()
                with self.assertRaisesRegex(ValueError, '席位无效'):
                    linux_seat.plan_dispatch(policy, self.state, name, self.request)

    def test_service_requires_validated_linux_schema3_before_callbacks(self):
        import linux_runtime
        import linux_seat
        import registry_config
        path = Path(__file__).resolve().parents[2] / 'docs/development/worktrees/registry.json'
        windows = registry_config.load(path, platform='windows')
        legacy = dict(schema_version=2, slots=self.policy['slots'])
        fixture = self.root / 'registry.json'
        fixture.write_text(json.dumps(legacy), encoding='utf-8')
        self.assertEqual(registry_config.load(fixture, platform='windows')['slots'], legacy['slots'])
        with patch.object(linux_seat, 'INSTALL', self.root), \
                patch.object(linux_runtime, 'launch') as launch, patch.object(linux_runtime, 'backup') as backup:
            for args in (['launch', 'DEV-1'], ['backup']):
                with self.subTest(args=args):
                    with self.assertRaisesRegex(ValueError, 'schema 3'):
                        linux_runtime.main(args)
                    with patch.object(registry_config, 'load', return_value=windows):
                        with self.assertRaisesRegex(ValueError, 'schema 3'):
                            linux_runtime.main(args)
            launch.assert_not_called()
            backup.assert_not_called()

    def test_dispatch_rechecks_overlapping_ports_after_load(self):
        self.plan()
        self.policy['slots'][1]['port_range'][0] = self.slot['port_range'][1]
        with self.assertRaisesRegex(ValueError, '席位端口区间重叠'):
            self.plan()

    def test_invalid_task_mode_and_cross_seat_dispatch_leave_existing_result_untouched(self):
        sentinel = self.run / 'result.must-stay'
        sentinel.write_text('preserved')
        original = self.request.copy()
        for request in ({'task': '../CARD-42'}, {'mode': 'unknown'}, {'mode': 'verification'}, {'dispatch': str(self.other)},
                        {'dispatch': str(self.repo)}, {'dispatch': str(self.run.parent / '..' / 'other')}):
            with self.subTest(request=request):
                self.request = {**original, **request}
                with self.assertRaisesRegex(ValueError, '派发'):
                    self.plan()
                self.assertEqual(sentinel.read_text(), 'preserved')
        self.assertEqual(set(self.run.iterdir()), {sentinel})

    def test_dispatch_root_config_cannot_overlap_worktrees_or_control(self):
        for root in (self.worktree, self.other, self.repo, self.control, self.worktree.parent, self.root):
            with self.subTest(root=root):
                self.policy['linux_runtime']['dispatch'] = str(root)
                self.request['dispatch'] = str(root / 'DEV-1' / 'CARD-42')
                with self.assertRaisesRegex(ValueError, '重叠'):
                    self.plan()

    def test_only_seat_and_results_can_map_to_host_writes(self):
        import linux_seat
        paths = self.fixture_mounts()
        for mode, sandbox in (('seat', 'workspace-write'), ('review', 'read-only')):
            self.request['mode'] = mode
            plan = self.plan()
            args = linux_seat.sandbox_arguments(plan, paths)
            write_sources = {args[i + 1] for i, item in enumerate(args) if item == '--bind'}
            expected = {str(paths.result), str(self.worktree)} if mode == 'seat' else {str(paths.result)}
            self.assertEqual(write_sources, expected)
            self.assertNotIn(str(self.repo / '.git'), args)
            self.assertNotIn(str(self.control), args)
            self.assertNotIn(str(self.other), args)
            self.assertNotIn('--share-net', args)
            self.assertTrue({'--unshare-pid', '--unshare-net', '--unshare-user', '--clearenv'} <= set(args))
            self.assertIn(('--ro-bind', str(paths.auth), '/cp6/home/.codex/auth.json'), tuple(zip(args, args[1:], args[2:])))
            self.assertIn(('--ro-bind', str(paths.pg_socket), '/cp6/pg'), tuple(zip(args, args[1:], args[2:])))
            self.assertIn(('--ro-bind', str(paths.marker), '/work/.git'), tuple(zip(args, args[1:], args[2:])))
            env = {args[i + 1]: args[i + 2] for i, item in enumerate(args) if item == '--setenv'}
            self.assertEqual(env['CODEX_HOME'], '/cp6/home/.codex')
            self.assertEqual(env['PGPORT'], '55440')
            self.assertNotIn('SSH_AUTH_SOCK', env)
            self.assertEqual(linux_seat.codex_arguments(plan.mode), [
                '/cp6/codex', '--ask-for-approval', 'never', 'exec', '--sandbox', sandbox,
                '--skip-git-repo-check', '--output-last-message', '/result/RECEIPT.md', '-'])

    def test_proxy_exposes_only_registered_socket_and_local_port(self):
        import linux_seat
        paths = self.fixture_mounts(proxy=self.control / 'proxy/DEV-1.sock')
        args = linux_seat.sandbox_arguments(self.plan(), paths)
        self.assertIn(('--ro-bind', str(paths.proxy), '/cp6/egress.sock'), tuple(zip(args, args[1:], args[2:])))
        self.assertIn(('--setenv', 'HTTPS_PROXY', 'http://127.0.0.1:55441'), tuple(zip(args, args[1:], args[2:])))
        self.assertNotIn('/run/user', args)

    def test_preflight_requires_independent_pid_and_network_before_start(self):
        import linux_seat
        host = {name: name + ':host' for name in linux_seat.NAMESPACES}
        for bad in ('pid', 'net'):
            def readlink(path):
                name = Path(path).name
                return host[name] if name == bad else name + ':isolated'

            with patch.object(linux_seat.os, 'readlink', side_effect=readlink):
                with self.assertRaisesRegex(ValueError, '命名空间'):
                    linux_seat.probe_isolation(host, [], writable=True)

    def test_probe_requires_four_protected_writes_to_fail(self):
        import linux_seat
        host = {name: name + ':host' for name in linux_seat.NAMESPACES}
        denied = []

        def refuse(path, mode):
            denied.append(Path(path).parent.name)
            raise OSError(errno.EROFS, 'fixture')

        def namespace_link(path):
            return str(os.getpid()) if path == '/proc/self' else Path(path).name + ':isolated'

        with patch.object(linux_seat.os, 'readlink', side_effect=namespace_link), \
                patch.object(linux_seat.os, 'statvfs', return_value=SimpleNamespace(f_flag=1), create=True), \
                patch.object(linux_seat.os, 'ST_RDONLY', 1, create=True), \
                patch.object(Path, 'open', autospec=True, side_effect=refuse), \
                patch.object(linux_seat, 'check_mount_access') as mount_check:
            linux_seat.probe_isolation(host, ['/host/git-common'], writable=True)
        self.assertEqual(denied, ['codex-home', 'git-common', 'other-seat', 'dispatch-registry'])
        mount_check.assert_called_once_with(True)

    def test_watchdog_rejects_link_special_file_and_hard_link(self):
        import linux_seat
        with patch.object(linux_seat, 'open_protected', side_effect=OSError(errno.ELOOP, 'fixture')):
            with self.assertRaises(OSError):
                linux_seat.watchdog_age(self.control / 'latest.log', 100)
        for mode, count in ((stat.S_IFIFO, 1), (stat.S_IFREG, 2)):
            with patch.object(linux_seat.os, 'open', return_value=5), \
                    patch.object(linux_seat.os, 'close') as close, \
                    patch.object(linux_seat.os, 'fstat', return_value=SimpleNamespace(st_mode=mode, st_nlink=count)):
                with self.assertRaisesRegex(ValueError, '普通文件'):
                    linux_seat.open_protected(self.control / 'latest.log')
                close.assert_called_once_with(5)

    def test_pg_service_units_fit_slot_port_ranges(self):
        import linux_seat
        import registry_config
        registry_config.validate_ports(self.policy['slots'])
        self.policy['slots'][1]['port_range'] = [55463, 55479]
        with self.assertRaisesRegex(ValueError, '重叠'):
            registry_config.validate_ports(self.policy['slots'])
        argv = linux_seat.postgres_arguments(self.policy, self.slot)
        self.assertIn('listen_addresses=', argv)
        self.assertIn('port=55440', argv)
        self.assertIn(f'unix_socket_directories={self.data / "DEV-1" / "socket"}', argv)

    def test_pg_socket_role_has_no_server_side_execution_privileges(self):
        import linux_runtime
        import linux_seat
        hba, ident = linux_runtime.pg_access_rules('fixture_user')
        self.assertEqual(hba.splitlines(), ['local all cp6_seat peer map=cp6_seat_local', 'local all all reject'])
        self.assertEqual(ident, 'cp6_seat_local fixture_user cp6_seat\n')
        self.assertIn('NOSUPERUSER NOCREATEROLE NOREPLICATION NOBYPASSRLS', linux_runtime.PG_SETUP_SQL)
        self.assertNotIn('pg_execute_server_program', linux_runtime.PG_SETUP_SQL)
        with self.assertRaisesRegex(ValueError, '用户名'):
            linux_runtime.pg_access_rules('fixture_user\n*')
        argv = linux_seat.postgres_arguments(self.policy, self.slot)
        self.assertIn(f'hba_file={self.data / "DEV-1" / "seat_hba.conf"}', argv)
        args = linux_seat.sandbox_arguments(self.plan(), self.fixture_mounts())
        self.assertIn(('--setenv', 'PGUSER', 'cp6_seat'), tuple(zip(args, args[1:], args[2:])))

    def test_readonly_trust_check_refuses_user_writable_install_parent(self):
        import linux_seat
        entry = self.root / 'opt/cp6-seat/linux_seat.py'
        entry.parent.mkdir(parents=True)
        entry.touch()
        actual_stat = Path.stat

        def fixture_stat(path, *args, **kwargs):
            if path == entry.parent:
                return SimpleNamespace(st_uid=0, st_mode=0o40775, st_dev=0, st_ino=0)
            if path in entry.parents or path == entry:
                real = actual_stat(path, *args, **kwargs)
                return SimpleNamespace(st_uid=0, st_mode=real.st_mode & ~0o022, st_dev=real.st_dev, st_ino=real.st_ino)
            return actual_stat(path, *args, **kwargs)

        with patch.object(Path, 'stat', autospec=True, side_effect=fixture_stat):
            with self.assertRaisesRegex(ValueError, '普通用户不可写'):
                linux_seat.trusted_file(entry)

    def test_user_units_and_watchdog_point_to_trusted_launcher(self):
        from configparser import ConfigParser
        directory = Path(__file__).parent / 'systemd'
        for name, command in (('cp6-seat@.service', 'launch %i'), ('cp6-pg@.service', 'postgres %i'),
                              ('cp6-seat-watchdog@.service', 'watchdog %i'), ('cp6-seat-backup.service', 'backup')):
            with self.subTest(unit=name):
                unit = ConfigParser(interpolation=None)
                self.assertTrue(unit.read(directory / name, encoding='utf-8'))
                self.assertEqual(unit['Service']['ExecStart'],
                                 f'/usr/bin/python3 -I -B /opt/cp6-seat/linux_seat.py {command}')
                self.assertEqual(unit['Service']['NoNewPrivileges'], 'yes')
        backup = (directory / 'cp6-seat-backup.timer').read_text(encoding='utf-8')
        self.assertIn('WantedBy=timers.target', backup)
        self.assertIn('UTC', backup)

    def test_preflight_failure_never_runs_codex_or_tries_a_weaker_command(self):
        import linux_runtime
        console = self.root / 'console.log'
        bwrap = ['/usr/bin/bwrap', '--unshare-pid', '--unshare-net', '--']
        with patch.object(linux_runtime.subprocess, 'run', return_value=SimpleNamespace(returncode=1)) as spawn:
            with self.assertRaisesRegex(ValueError, '预检'):
                linux_runtime.run_sandbox(bwrap, {'fixture': True}, 'seat', 55441, console)
        command = spawn.call_args.args[0]
        self.assertEqual(command[:len(bwrap)], bwrap)
        self.assertEqual(command[len(bwrap)], 'probe')
        spawn.assert_called_once()

    def test_preflight_rejects_proc_bound_to_outer_pid_view(self):
        import linux_seat
        host = {name: name + ':host' for name in linux_seat.NAMESPACES}
        with patch.object(linux_seat.os, 'readlink', side_effect=lambda path: 'host-pid' if path == '/proc/self' else
                          Path(path).name + ':isolated'):
            with self.assertRaisesRegex(ValueError, '/proc'):
                linux_seat.probe_isolation(host, [], writable=True)

    def fixture_mounts(self, proxy=None):
        paths = {'git': self.control / 'git', 'objects': self.repo / '.git/objects', 'marker': self.control / 'marker',
                 'prompt': self.run / 'PROMPT.md', 'result': self.run / 'result', 'auth': self.control / 'auth.json',
                 'pg_socket': self.data / 'DEV-1/socket', 'probe': self.control / 'probe',
                 'codex': self.root / 'trusted/codex', 'program': self.root / 'trusted/linux_seat.py',
                 'passwd': self.control / 'passwd', 'group': self.control / 'group'}
        return SimpleNamespace(**paths, proxy=proxy)
