"""用临时 Git 远端、独立主目录和席位验证构建复用与暂缓交接。"""

from contextlib import redirect_stdout
import io
import json
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch

import inventory
import manage


class SeatTests(unittest.TestCase):
    outputs = ('src/App/bin/Release/net10.0/App.dll', 'src/App/obj/Release/net10.0/App.dll',
               'src/App/obj/project.assets.json', 'src/App/obj/App.csproj.nuget.g.props')
    web_cache = 'cp6.web/node_modules/pkg/index.js'
    web_manifest = 'cp6.web/package.json'

    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name).resolve()
        self.origin = self.root / 'origin.git'
        inventory.git(self.root, 'init', '--bare', '-b', 'main', str(self.origin))
        seed = self.root / 'seed'
        inventory.git(self.root, 'init', '-b', 'main', str(seed))
        self.put(seed, '.gitignore', 'bin/\nobj/\nnode_modules/\n.env*\n*.user\n*.trx\n*.log\npgdata/\n*.local.json\n')
        self.put(seed, 'src/App/App.csproj', '<Project />')
        self.put(seed, self.web_manifest, '{}')
        inventory.git(seed, 'add', '--', '.gitignore', 'src/App/App.csproj', self.web_manifest)
        self.commit(seed, '初始提交')
        inventory.git(seed, 'push', str(self.origin), 'main')
        self.patch(inventory, 'repository', side_effect=lambda url: 'CP6' if Path(url) == self.origin else None)
        self.patch(inventory, 'discovery_root', return_value=None)
        self.patch(manage.GitBackend, 'workspace_processes', return_value=[])
        self.prs = self.patch(manage.GitBackend, 'gh', return_value=[])

    def patch(self, obj, name, **kwargs):
        mock = patch.object(obj, name, **kwargs)
        self.addCleanup(mock.stop)
        return mock.start()

    @staticmethod
    def put(root, name, content='产物'):
        file = root / name
        file.parent.mkdir(parents=True, exist_ok=True)
        file.write_text(content, encoding='utf-8')
        return file

    @staticmethod
    def commit(path, message):
        inventory.git(path, '-c', 'user.name=CP6-EXEC', '-c', 'user.email=cp6-exec@cp6dev.local',
                      'commit', '-m', message)

    def host(self, platform='linux', slot='DEV-3'):
        root = self.root / platform
        root.mkdir()
        primary, seat = root / 'main', root / slot
        inventory.git(root, 'clone', str(self.origin), str(primary))
        inventory.git(primary, 'worktree', 'add', '--detach', str(seat), 'main')
        policy = dict(current_platform=platform, active_platforms={
            'DEV-3': 'linux', 'DEV-4': 'windows', 'INTEGRATION-1': 'linux'},
            limits=dict(development_worktrees=2, integration_worktrees=1),
            primary_checkouts=[dict(repository='CP6', path=str(primary))],
            slots=[dict(id=slot, path=str(seat), repository='CP6',
                        kind='integration' if slot == 'INTEGRATION-1' else 'development')])
        return manage.Manager(policy, primary / '.git/cp6-workspaces/state.json', manage.GitBackend(policy)), seat

    @staticmethod
    def start(manager, task='CARD-1', slot='DEV-3'):
        return manager.start('CP6', slot, task, 'OWNER', None, 'main', None, [])

    @staticmethod
    def defer(manager, head):
        return manager.finish('CP6', 'CARD-1', 'OWNER', head, 'deferred', '定向检查', '已审查',
                              '报告', None, None, '等待决定', '继续原分支', True)

    def develop(self, manager, seat):
        self.start(manager)
        self.put(seat, 'src/App/Program.cs', 'class App {}')
        inventory.git(seat, 'add', '--', 'src/App/Program.cs')
        self.commit(seat, '开发提交')
        inventory.git(seat, 'push', 'origin', 'codex/card-1')
        return inventory.git(seat, 'rev-parse', 'HEAD')

    def assert_private_file_blocked(self, manager, seat, name, operation):
        file = self.put(seat, name, '测试占位')
        before = manager.path.read_bytes() if manager.path.exists() else None
        slots = manager.read()['slots']
        try:
            with self.assertRaisesRegex(manage.Refusal, '^LOCAL_FILES:') as refused:
                operation()
            self.assertIn(name, str(refused.exception))
            self.assertEqual(manager.path.read_bytes() if manager.path.exists() else None, before)
            self.assertEqual(manager.read()['slots'], slots)
            self.assertEqual(file.read_text(encoding='utf-8'), '测试占位')
        finally:
            file.unlink()


class WindowsCacheTests(SeatTests):
    # 索引和磁盘的拼写一致，避免把目录改名产生的脏树当成缓存拒绝。
    web_manifest = 'CP6.WEB/package.json'
    package = 'CP6.WEB/node_modules/dotenv/'

    def setUp(self):
        super().setUp()
        self.manager, self.seat = self.host('windows', 'DEV-4')
        inventory.git(self.seat, 'config', 'core.ignorecase', 'true')

    def test_windows_cache_start(self):
        linux, other = self.host()
        self.assert_private_file_blocked(linux, other, self.package + 'lib/env.js', lambda: self.start(linux))
        dep = self.put(self.seat, self.package + 'lib/env.js')
        self.assert_private_file_blocked(self.manager, self.seat, self.package + '.env-local',
                                         lambda: self.start(self.manager, slot='DEV-4'))
        self.assertEqual(self.start(self.manager, slot='DEV-4')['status'], 'active')
        self.assertEqual(self.manager.git.workspace(self.seat)['retained_caches'], ['cp6.web/node_modules/'])
        self.assertTrue(dep.exists())

    def test_windows_cache_interrupted_resume(self):
        head = self.start(self.manager, slot='DEV-4')['base']
        dep = self.put(self.seat, self.package + 'lib/env.js')
        draft = self.put(self.seat, 'unfinished.cs')

        def resume():
            return self.manager.resume('CP6', 'CARD-1', 'OWNER', head, '继续开发')

        for name in ('.ENV-DEV', 'appsettings.Dev.Local.json~'):
            with self.subTest(name=name):
                self.assert_private_file_blocked(self.manager, self.seat, self.package + name, resume)
        self.assertEqual(resume()['status'], 'active')
        self.assertTrue(dep.exists() and draft.exists())

    def test_windows_cache_finish_and_deferred_resume(self):
        head = self.start(self.manager, slot='DEV-4')['base']
        inventory.git(self.seat, 'push', 'origin', 'codex/card-1')
        dep = self.put(self.seat, self.package + 'lib/env.js')
        self.assert_private_file_blocked(self.manager, self.seat, self.package + '.env~',
                                         lambda: self.defer(self.manager, head))
        self.assertTrue(self.defer(self.manager, head)['seat_released'])
        self.assertNotIn('retained_build', self.manager.read()['slots']['DEV-4'])

        def resume():
            return self.manager.resume('CP6', 'CARD-1', 'OWNER', head, '继续暂缓分支')

        self.assert_private_file_blocked(self.manager, self.seat, self.package + '.envrc', resume)
        self.assertEqual(resume()['status'], 'active')
        self.assertTrue(dep.exists())

    def test_windows_cache_separators_and_exact_roots(self):
        # 直接注入 Git 的 NUL 字段，分隔符边界不依赖测试宿主的文件系统。
        git = inventory.git

        def fields(path, *args, **kwargs):
            if '--ignored' in args:
                return name + '\0'
            return git(path, *args, **kwargs)

        binding = self.manager.read()['slots']['DEV-4']
        with patch.object(inventory, 'git', side_effect=fields):
            for name in (r'Cp6.Web\node_modules\dotenv\lib\env.js', r'cp6.web/Node_Modules\pkg/a.js',
                         'cp6.web/node_modules/pkg/secrets.json'):
                with self.subTest(name=name):
                    ws = self.manager.clean(binding)
                    self.assertEqual(ws['retained_caches'], ['cp6.web/node_modules/'])
            for name in (r'src/App/obj/sub\.env-x', r'cp6.web/node_modules/pkg\.env-local',
                         r'CP6.WEB\node_modules/pkg\appsettings.Local.json~', 'CP6.WEB/NODE_MODULES/pkg/a.js',
                         'CP6.WEB/node_modules-old/a.js', 'CP6.WEB2/node_modules/a.js', 'src/App/OBJ/a',
                         'src/App/bin/release/a', r'src\App\obj\a'):
                with self.subTest(name=name):
                    with self.assertRaisesRegex(manage.Refusal, '^LOCAL_FILES:') as refused:
                        self.manager.clean(binding, finishing=True)
                    self.assertIn(repr(name), str(refused.exception))


class BuildOutputTests(SeatTests):
    def test_finish_and_next_start_keep_same_seat_outputs(self):
        manager, seat = self.host()
        head = self.develop(manager, seat)
        files = [self.put(seat, name) for name in (*self.outputs, self.web_cache)]
        self.assertTrue(self.defer(manager, head)['seat_released'])
        kept = manager.read()['slots']['DEV-3']['retained_build']
        self.assertEqual(kept['roots'], ['src/App/bin/Release/', 'src/App/obj/'])
        ws = manager.git.workspace(seat)
        self.assertEqual(ws['retained_caches'], ['cp6.web/node_modules/'])
        self.assertEqual(ws['build_outputs'], kept['roots'])
        self.assertEqual(self.start(manager, 'CARD-2')['status'], 'active')
        self.assertEqual(inventory.git(seat, 'branch', '--show-current'), 'codex/card-2')
        self.assertTrue(all(file.read_text(encoding='utf-8') == '产物' for file in files))

    def test_same_host_resume_rechecks_previous_roots_and_processes(self):
        manager, seat = self.host()
        head = self.develop(manager, seat)
        self.put(seat, self.outputs[2])
        self.defer(manager, head)
        before = manager.path.read_bytes()
        extra = self.put(seat, self.outputs[0])
        with self.assertRaisesRegex(manage.Refusal, '^LOCAL_FILES:'):
            self.start(manager, 'CARD-2')
        extra.unlink()
        with patch.object(manager.git, 'workspace_processes', return_value=[dict(pid=123)]):
            with self.assertRaisesRegex(manage.Refusal, '^PROCESSES:'):
                self.start(manager, 'CARD-2')
        self.assertEqual(manager.path.read_bytes(), before)
        resumed = manager.resume('CP6', 'CARD-1', 'OWNER', head, '原决定已明确')
        self.assertEqual(resumed['status'], 'active')
        self.assertEqual(inventory.git(seat, 'rev-parse', 'HEAD'), head)

    def test_merged_release_and_second_start_check(self):
        manager, seat = self.host()
        head = self.develop(manager, seat)
        self.put(seat, self.outputs[0])
        with patch.object(manager.git, 'adoption', return_value=dict(method='已采用')), \
                patch.object(manager.git, 'dependent_branches', return_value=[]), \
                patch.object(manager.git, 'delete_branch') as delete:
            manager.finish('CP6', 'CARD-1', 'OWNER', head, 'merged', '验证', '复核', '报告',
                           1, None, '', '', True)
            delete.assert_called_once()
        before = manager.path.read_bytes()

        def late_file(*args):
            self.put(seat, '.env')
            return []

        with patch.object(manager.git, 'prs', side_effect=late_file):
            with self.assertRaisesRegex(manage.Refusal, '^LOCAL_FILES:'):
                self.start(manager, 'CARD-2')
        self.assertEqual(manager.path.read_bytes(), before)
        (seat / '.env').unlink()
        self.assertEqual(self.start(manager, 'CARD-2')['status'], 'active')

    def test_mixed_ignored_untracked_or_tracked_changes_block_finish(self):
        manager, seat = self.host()
        head = self.develop(manager, seat)
        self.put(seat, self.outputs[0])
        for name in ('.env', 'src/App/App.user', 'report.trx', 'build.log', 'pgdata/PG_VERSION',
                     'appsettings.Dev.local.json', 'untracked.txt', 'other/node_modules/pkg/a.js',
                     'src/App/bin/Debug/a.dll', 'src/App/bin/Release-old/a.dll', 'src/App/bin/a.dll',
                     'src/App/obj2/a', 'other/obj/a', 'other/bin/Release/a', 'other/cp6.web/node_modules/a',
                     'src/App/bin/Release/.env.local', 'src/App/obj/test.TRX', 'cp6.web/node_modules/run.log',
                     'src/App/obj/pgdata/base/1', 'src/App/bin/Release/appsettings.Test.local.json'):
            with self.subTest(name=name):
                file = self.put(seat, name)
                try:
                    with self.assertRaisesRegex(manage.Refusal, '^LOCAL_FILES:') as refused:
                        self.defer(manager, head)
                    self.assertIn(name, str(refused.exception))
                    self.assertTrue(file.exists())
                finally:
                    file.unlink()
        self.put(seat, 'src/App/Program.cs', '修改')
        with self.assertRaisesRegex(manage.Refusal, '^LOCAL_FILES:'):
            self.defer(manager, head)
        self.assertEqual(manager.read()['slots']['DEV-3']['task'], 'CP6:CARD-1')

    def test_obj_env_backup_prevents_release_and_next_claim(self):
        manager, seat = self.host()
        head = self.develop(manager, seat)
        self.assert_private_file_blocked(manager, seat, 'src/App/obj/.env~', lambda: self.defer(manager, head))
        self.assertEqual(inventory.git(seat, 'branch', '--show-current'), 'codex/card-1')
        with self.assertRaisesRegex(manage.Refusal, '^OCCUPIED:'):
            self.start(manager, 'CARD-2')
        self.assertTrue(self.defer(manager, head)['seat_released'])
        self.assertEqual(self.start(manager, 'CARD-2')['status'], 'active')

    def test_private_variants_block_all_retained_roots(self):
        manager, seat = self.host()
        self.start(manager)
        binding = manager.read()['slots']['DEV-3']
        for root in ('cp6.web/node_modules/pkg/', 'src/App/obj/', 'src/App/bin/Release/'):
            for variant in ('.env~', '.env-local', '.env_production', '.envrc', '.env-prod', '.ENV-DEV',
                            '.env-private/config.json', 'appsettings.Local.json~', 'AppSettings.Dev.LOCAL.JSON.bak',
                            'appsettings.Production.json', 'appsettings.Production.json.orig',
                            'appsettings.Production.json~', 'appsettings.Production.json.bak',
                            'AppSettings.PRODUCTION.JSON.orig/config.json',
                            'App.csproj.user.bak', 'App.USER~'):
                with self.subTest(root=root, variant=variant):
                    self.assert_private_file_blocked(manager, seat, root + variant,
                                                     lambda: manager.clean(binding, finishing=True))

    def test_verification_rejects_env_local_but_allows_dotenv_package(self):
        manager, seat = self.host(slot='INTEGRATION-1')
        def start_check():
            return self.start(manager, 'CHECK-1', 'INTEGRATION-1')

        self.assert_private_file_blocked(manager, seat, 'cp6.web/node_modules/pkg/.env-local', start_check)
        files = [self.put(seat, 'cp6.web/node_modules/' + name)
                 for name in ('dotenv/lib/main.js', 'dotenv/package.json', 'pkg/types.env.d.ts')]
        record = start_check()
        self.assertEqual(record['mode'], 'verification')
        result = manager.finish('CP6', 'CHECK-1', 'OWNER', record['source'], 'verified', '验证', '复核',
                                '报告', None, None, '', '', True)
        self.assertTrue(result['seat_released'])
        self.assertTrue(all(file.exists() for file in files))

    def test_verification_allows_web_cache_without_build_record(self):
        manager, seat = self.host(slot='INTEGRATION-1')
        cache = self.put(seat, self.web_cache)
        record = self.start(manager, 'CHECK-1', 'INTEGRATION-1')
        manager.resume('CP6', 'CHECK-1', 'OWNER', record['source'], '继续复核')
        result = manager.finish('CP6', 'CHECK-1', 'OWNER', record['source'], 'verified', '验证', '复核',
                                '报告', None, None, '', '', True)
        self.assertTrue(result['seat_released'])
        self.assertNotIn('retained_build', manager.read()['slots']['INTEGRATION-1'])
        self.assertTrue(cache.exists())

    def test_verification_rejects_build_outputs_at_start(self):
        manager, seat = self.host(slot='INTEGRATION-1')
        self.put(seat, self.web_cache)
        for name in self.outputs:
            file = self.put(seat, name)
            with self.assertRaisesRegex(manage.Refusal, '^LOCAL_FILES:', msg=name):
                self.start(manager, 'CHECK-1', 'INTEGRATION-1')
            self.assertFalse(manager.path.exists())
            file.unlink()

    def test_verification_rejects_build_outputs_at_finish(self):
        manager, seat = self.host(slot='INTEGRATION-1')
        record = self.start(manager, 'CHECK-1', 'INTEGRATION-1')
        self.put(seat, self.web_cache)
        for name in self.outputs:
            file = self.put(seat, name)
            with self.assertRaisesRegex(manage.Refusal, '^LOCAL_FILES:', msg=name):
                manager.finish('CP6', 'CHECK-1', 'OWNER', record['source'], 'verified', '验证', '复核',
                               '报告', None, None, '', '', True)
            self.assertEqual(manager.read()['slots']['INTEGRATION-1']['task'], 'CP6:CHECK-1')
            file.unlink()

    def test_bind_and_changed_host_cannot_inherit_retained_outputs(self):
        manager, seat = self.host()
        head = self.develop(manager, seat)
        file = self.put(seat, self.outputs[2])
        self.defer(manager, head)
        manager.git.roots['CP6.CRM'] = '临时仓'
        with self.assertRaisesRegex(manage.Refusal, '^LOCAL_FILES:'):
            manager.bind('DEV-3', 'CP6.CRM', 'OWNER')
        other = dict(manager.policy, current_platform='windows', active_platforms={'DEV-3': 'windows'})
        with self.assertRaisesRegex(manage.Refusal, '^LOCAL_FILES:'):
            self.start(manage.Manager(other, manager.path, manager.git), 'CARD-2')
        self.assertTrue(file.exists())

    def test_development_allows_web_cache_without_build_record(self):
        manager, seat = self.host()
        cache = self.put(seat, self.web_cache)
        head = self.develop(manager, seat)
        self.defer(manager, head)
        self.assertNotIn('retained_build', manager.read()['slots']['DEV-3'])
        self.assertEqual(manager.resume('CP6', 'CARD-1', 'OWNER', head, '继续开发')['status'], 'active')
        self.assertTrue(cache.exists())

    def test_bind_protects_web_cache_before_removing_worktree(self):
        manager, seat = self.host()
        cache = self.put(seat, self.web_cache)
        manager.git.roots['CP6.CRM'] = '临时仓'
        with self.assertRaisesRegex(manage.Refusal, '^RETAINED_CACHE:'):
            manager.bind('DEV-3', 'CP6.CRM', 'OWNER')
        self.assertFalse(manager.path.exists())
        self.assertTrue(cache.exists())

    def test_web_cache_exception_does_not_cover_other_roots_or_private_files(self):
        manager, seat = self.host()
        self.put(seat, self.web_cache)
        for name in ('other/node_modules/pkg/a.js', 'cp6.web/node_modules/pkg/.env',
                     'cp6.web/node_modules/pkg/debug.log', 'cp6.web/node_modules/pkg/appsettings.Dev.local.json'):
            file = self.put(seat, name)
            with self.assertRaisesRegex(manage.Refusal, '^LOCAL_FILES:') as refused:
                self.start(manager)
            self.assertIn(name, str(refused.exception))
            self.assertFalse(manager.path.exists())
            file.unlink()

    def test_unregistered_build_output_still_blocks_development(self):
        manager, seat = self.host()
        self.put(seat, self.web_cache)
        self.put(seat, self.outputs[2])
        with self.assertRaisesRegex(manage.Refusal, '^LOCAL_FILES:'):
            self.start(manager)
        self.assertFalse(manager.path.exists())

    def test_interrupted_resume_checks_web_cache_without_losing_work(self):
        for platform, slot in (('linux', 'INTEGRATION-1'), ('windows', 'DEV-4')):
            manager, seat = self.host(platform, slot)
            record = self.start(manager, slot=slot)
            self.put(seat, self.web_cache)
            for variant in ('.env', '.ENV-DEV'):
                self.assert_private_file_blocked(manager, seat, 'cp6.web/node_modules/pkg/' + variant,
                    lambda: manager.resume('CP6', 'CARD-1', 'OWNER', record['base'], '继续任务'))
            if slot == 'DEV-4':
                self.put(seat, 'unfinished.cs')
            else:
                build = self.put(seat, self.outputs[0])
                with self.assertRaisesRegex(manage.Refusal, '^LOCAL_FILES:'):
                    manager.resume('CP6', 'CARD-1', 'OWNER', record['base'], '继续复核')
                build.unlink()
            self.assertEqual(manager.resume('CP6', 'CARD-1', 'OWNER', record['base'], '继续任务')['status'], 'active')


class CrossHostTests(SeatTests):
    def setUp(self):
        super().setUp()
        self.source, self.old = self.host()
        self.dest, self.new = self.host('windows', 'DEV-4')
        self.head = self.develop(self.source, self.old)
        self.deferred = self.defer(self.source, self.head)
        self.args = ('CP6', 'CARD-1', 'OWNER', self.head, 'DEV-4')

    def accept(self, ticket, *, owner='OWNER', slot='DEV-4', head=None):
        return self.dest.start('CP6', slot, 'CARD-1', owner, None, 'main', None, [],
                               continuation=(head or self.head, ticket))

    def reject(self, code, ticket, **kwargs):
        before = self.dest.path.read_bytes() if self.dest.path.exists() else None
        with self.assertRaisesRegex(manage.Refusal, '^' + code + ':'):
            self.accept(ticket, **kwargs)
        self.assertEqual(self.dest.path.read_bytes() if self.dest.path.exists() else None, before)
        self.assertFalse(inventory.git(self.new, 'branch', '--show-current'))
        self.assertEqual(inventory.git(self.new, 'rev-parse', 'HEAD'), self.deferred['base'])

    def cli(self, manager, args, stdin=''):
        output = io.StringIO()
        registry = self.root / 'test.json'
        platforms = {m.platform: dict(slots=m.policy['slots'], primary_checkouts=m.policy['primary_checkouts'])
                     for m in (self.source, self.dest)}
        platforms['windows']['slots'][0].update(port_range=[55950, 55999], pg_port=55950, proxy_port=55951)
        registry.write_text(json.dumps(dict(schema_version=3, platforms=platforms, limits=manager.policy['limits'],
                                            active_platforms={'DEV-3': 'linux', 'DEV-4': 'windows'})), encoding='utf-8')
        load = manage.registry_config.load
        with patch.object(sys, 'argv', ['manage.py', '--registry', str(registry), *args]), \
                patch.object(manage.registry_config, 'load', side_effect=lambda path: load(path, platform=manager.platform)), \
                patch.object(sys, 'stdin', io.TextIOWrapper(io.BytesIO(stdin.encode()))), redirect_stdout(output):
            manage.main()
        return output.getvalue()

    def test_cli_handoff_preserves_branch_and_updates_only_local_state(self):
        common = ['--repository', 'CP6', '--task', 'CARD-1', '--owner', 'OWNER']
        with self.assertRaisesRegex(manage.Refusal, '^DUPLICATE_BRANCH:'):
            self.start(self.dest, slot='DEV-4')
        ticket = self.cli(self.source, ['handoff', *common, '--head', self.head, '--to-slot', 'DEV-4'])
        before = self.source.path.read_bytes()
        self.assertEqual(json.loads(ticket), self.source.handoff(*self.args))
        self.assertNotIn('workspace', json.loads(ticket))
        args = ['start', *common, '--slot', 'DEV-4', '--continue-from', self.head]
        record = json.loads(self.cli(self.dest, args, ticket))
        self.assertEqual(record['task'], 'CARD-1')
        self.assertEqual(record['branch'], 'codex/card-1')
        self.assertEqual(record['base'], self.deferred['base'])
        self.assertEqual(record['status'], 'active')
        self.assertEqual(record['workspace'], str(self.new))
        self.assertEqual(record['slot'], 'DEV-4')
        self.assertEqual(record['continued_from']['slot'], 'DEV-3')
        self.assertEqual(inventory.git(self.new, 'rev-parse', 'HEAD'), self.head)
        self.assertEqual(inventory.git(self.new, 'branch', '--show-current'), 'codex/card-1')
        self.assertEqual(self.dest.read()['slots']['DEV-4']['task'], 'CP6:CARD-1')
        with self.assertRaisesRegex(manage.Refusal, '^OCCUPIED:'):
            self.cli(self.dest, args, ticket)
        with self.assertRaisesRegex(manage.Refusal, '^HANDED_OFF:'):
            self.source.resume('CP6', 'CARD-1', 'OWNER', self.head, '尝试重复领取')
        self.assertEqual(self.source.path.read_bytes(), before)
        self.assertEqual(self.source.read()['tasks']['CP6:CARD-1']['status'], 'deferred')
        self.assertEqual(inventory.git(self.old, 'branch', '--show-current'), '')
        self.assertTrue(self.defer(self.dest, self.head)['seat_released'])

    def test_remote_moved_missing_or_pr_open(self):
        ticket = self.source.handoff(*self.args)
        self.prs.return_value = [dict(state='OPEN', number=3)]
        self.reject('OPEN_PR', ticket)
        self.assertIn('open', self.prs.call_args.args)
        self.prs.return_value = []
        inventory.git(self.new, 'branch', 'codex/card-1', 'origin/main')
        self.reject('DUPLICATE_BRANCH', ticket)
        inventory.git(self.new, 'branch', '-m', 'codex/card-1', 'unrelated')
        root = self.source.git.roots['CP6']
        inventory.git(root, 'switch', 'codex/card-1')
        self.put(Path(root), 'next', '更新')
        inventory.git(root, 'add', '--', 'next')
        self.commit(root, '交接后变更')

        def move_branch(*args):
            inventory.git(root, 'push', 'origin', 'codex/card-1')
            return []

        self.prs.side_effect = move_branch
        self.reject('REMOTE_CHANGED', ticket)
        self.prs.side_effect = None
        self.reject('REMOTE_CHANGED', ticket)
        inventory.git(self.origin, 'branch', '-m', 'codex/card-1', 'saved')
        self.reject('REMOTE_CHANGED', ticket)

    def test_source_status_owner_and_proof_are_required_on_both_hosts(self):
        with self.assertRaisesRegex(manage.Refusal, '^OWNER:'):
            self.source.handoff('CP6', 'CARD-1', 'OTHER', self.head, 'DEV-4')
        state = self.source.read()
        state['tasks']['CP6:CARD-1']['status'] = 'cancelled'
        self.source.write(state)
        with self.assertRaisesRegex(manage.Refusal, '^DISPOSITION:'):
            self.source.handoff(*self.args)
        state['tasks']['CP6:CARD-1']['status'] = 'deferred'
        self.source.write(state)
        ticket = self.source.handoff(*self.args)
        self.reject('OWNER', ticket, owner='OTHER')
        self.reject('HEAD_CHANGED', ticket, head='f' * 40)
        for change in (dict(status='active'), dict(outcome='cancelled'), dict(branch_disposition='deleted'),
                       dict(seat_released=False), dict(proof={}), dict(proof=None), dict(base='--invalid'),
                       dict(repository='CP6.CRM'), dict(task='CARD-2'), dict(branch='codex/card-1-win'),
                       dict(target='other'), dict(dependencies=None), dict(slot='DEV-4'), dict(handed_off={})):
            with self.subTest(change=change):
                self.reject('DISPOSITION', dict(ticket, **change))
        self.reject('DISPOSITION', None)

    def test_inactive_wrong_or_occupied_destination_cannot_claim(self):
        ticket = self.source.handoff(*self.args)
        self.reject('ACTIVE_PLATFORM', ticket, slot='DEV-3')
        self.reject('SLOT', ticket, slot='DEV-5')
        state = self.dest.read()
        seat = state['slots']['DEV-4']
        seat['task'] = 'CP6:OTHER'
        self.dest.write(state)
        self.reject('OCCUPIED', ticket)
        seat['task'] = None
        state['tasks']['CP6:CARD-1'] = dict(status='cancelled')
        self.dest.write(state)
        self.reject('EXISTING_TASK', ticket)

    def test_even_previously_retained_build_cannot_cross_hosts(self):
        ticket = self.source.handoff(*self.args)
        self.start(self.dest, 'OTHER', 'DEV-4')
        inventory.git(self.new, 'push', 'origin', 'codex/other')
        cache = self.put(self.new, self.web_cache)
        build = self.put(self.new, self.outputs[2])
        self.dest.finish('CP6', 'OTHER', 'OWNER', self.deferred['base'], 'deferred', '验证', '复核',
                         '报告', None, None, '暂停', '下次恢复', True)
        self.reject('LOCAL_FILES', ticket)
        build.unlink()
        self.assertEqual(self.accept(ticket)['status'], 'active')
        self.assertTrue(cache.exists())

    def test_sibling_branch_and_failed_checkout_cannot_bypass_lease(self):
        ticket = self.source.handoff(*self.args)
        inventory.git(self.new, 'branch', 'codex/card-1-win')
        self.reject('DUPLICATE_BRANCH', ticket)
        inventory.git(self.new, 'branch', '-m', 'codex/card-1-win', 'saved')
        with patch.object(self.dest.git, 'checkout', side_effect=RuntimeError('切换被打断')):
            with self.assertRaisesRegex(RuntimeError, '切换被打断'):
                self.accept(ticket)
        state = self.dest.read()
        self.assertEqual(state['slots']['DEV-4']['task'], 'CP6:CARD-1')
        self.assertEqual(state['tasks']['CP6:CARD-1']['status'], 'resuming')
        self.reject('OCCUPIED', ticket)
