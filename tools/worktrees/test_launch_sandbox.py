"""核对派发挂载、失败关闭和真实 bwrap 隔离。"""
import contextlib
import io
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parent / 'codex'))
import launch_sandbox


@unittest.skipUnless(sys.platform.startswith('linux'), '需要 Linux bwrap')
class LaunchSandboxTests(unittest.TestCase):
    def setUp(self):
        self.repo = Path(__file__).resolve().parents[2]
        seat_tmp = Path(os.environ.get('CP6_SEAT_TMP', Path.home() / 'cp6-seat-tmp/DEV-1'))
        fixture = tempfile.TemporaryDirectory(prefix='.cp6-launch-probe-',
                                              dir=seat_tmp if seat_tmp.is_dir() else Path.home())
        self.addCleanup(fixture.cleanup)
        self.root = Path(fixture.name)
        self.home = self.root / 'home'
        self.seat = self.root / 'seat'
        self.primary = self.root / 'CP6'
        self.common = self.primary / '.git'
        self.dispatch = self.root / '派发 $ 目录'
        self.tmp = self.root / 'seat-tmp'
        self.workdir = self.root / 'analysis'
        self.units = self.common / 'cp6-workspaces/units'
        self.caches = [self.home / '.codex', self.home / '.nuget', self.home / '.npm']
        self.writable = [self.seat, self.common, self.dispatch, self.tmp, *self.caches]
        self.hidden = [self.home / name for name in (
            '.ssh', '.config/gh', '.config/cp6', 'pg', 'cp6-demo', 'cp6-migration/private',
        )] + [self.root / 'run' / 'user' / str(os.getuid())]
        for directory in [self.seat, self.primary, self.dispatch, self.tmp, self.workdir, *self.caches, *self.hidden]:
            directory.mkdir(parents=True, exist_ok=True)
        self.sibling = self.home / '.config' / 'visible'
        self.sibling.write_text('隔离夹具', encoding='utf-8')
        (self.home / 'alias').symlink_to('.ssh')

    def policy(self):
        return {
            'status': 'active', 'capacity': {},
            'primary_checkouts': [{'repository': 'CP6', 'path': str(self.primary)}],
            'sandbox': {
                'hidden_paths': list(map(str, self.hidden)), 'writable_paths': list(map(str, self.caches)),
                'workdir_codex': {'memory_max': '12G', 'cpu_quota': '300%', 'tasks_max': 2048},
            },
            'shared_cache': {'nuget_packages': str(self.home / '.nuget' / 'packages')},
            'scan_containers': [str(self.home / '.codex' / 'worktrees')],
            'slots': [{
                'id': 'DEV-1', 'path': str(self.seat), 'tmp_dir': str(self.tmp),
                'port_range': {'first': 55700, 'last': 55749},
                'postgres': {'socket_dir': str(self.home / 'pg' / 'run')},
                'codex': {'memory_max': '20G', 'cpu_quota': '600%', 'tasks_max': 4096},
            }],
        }

    def plan(self):
        return launch_sandbox.mount_arguments(self.writable, self.hidden, self.seat, self.tmp)

    def isolated_plan(self):
        return json.dumps(dict(mounts=self.plan(), shared_pid=False, shared_pid_reason=None))

    def test_mount_plan_hides_exact_paths_and_only_allows_declared_writes(self):
        args = self.plan()
        self.assertEqual(args[:9], ['--die-with-parent', '--ro-bind', '/', '/', '--dev', '/dev',
                                    '--unshare-pid', '--proc', '/proc'])
        self.assertTrue(all(str(path) not in args for path in self.hidden))
        self.assertIn(str(self.sibling), args)
        self.assertIn(str(self.home / 'alias'), args)
        bindings = {(args[i + 1], args[i + 2]) for i, arg in enumerate(args) if arg == '--bind'}
        self.assertEqual(bindings, {(str(path), str(path)) for path in self.writable} | {(str(self.tmp), '/tmp')})
        for parent in {path.parent for path in self.hidden}:
            self.assertIn(('--tmpfs', str(parent)), zip(args, args[1:]))
            self.assertIn(('--remount-ro', str(parent)), zip(args, args[1:]))
        with self.assertRaisesRegex(ValueError, '重叠'):
            launch_sandbox.mount_arguments([*self.writable, self.home], self.hidden, self.seat, self.tmp)

    def test_missing_bwrap_closes_dispatch_and_leaves_nonzero_marker(self):
        with patch.object(launch_sandbox, 'BWRAP', str(self.root / 'missing-bwrap')):
            code = launch_sandbox.run(self.dispatch, 'fixture-model', 'high', self.isolated_plan(), '',
                                      self.units, 'codex-fixture-exec.service', 'DEV-1')
        self.assertEqual(code, 2)
        self.assertEqual((self.dispatch / 'run.done').read_text(), '2\n')
        self.assertIn('派发已拒绝', (self.dispatch / 'codex-run.err').read_text())
        self.assertFalse((self.dispatch / 'codex-run.jsonl').read_bytes())
        record = launch_sandbox.unit_records.read(self.units, 'codex-fixture-exec.service')
        self.assertEqual((record['seat_id'], record['dispatch_dir']), ('DEV-1', str(self.dispatch)))
        self.assertIs(record['shared_pid'], False)
        self.assertEqual((self.dispatch / 'run.sh').read_text().splitlines()[1], '# shared_pid=false')

    def test_failed_bwrap_retains_error_and_never_invokes_an_unsandboxed_command(self):
        bwrap = self.root / 'fixture-bwrap'
        bwrap.write_text('#!/bin/sh\necho "模拟外层挂载失败" >&2\nexit 37\n', encoding='utf-8')
        bwrap.chmod(0o755)
        outside = self.root / 'outside.txt'
        outside.write_text('保留原件', encoding='utf-8')
        (self.dispatch / 'codex-run.err').symlink_to(outside)
        with patch.object(launch_sandbox, 'BWRAP', str(bwrap)):
            code = launch_sandbox.run(self.dispatch, 'fixture-model', 'high', self.isolated_plan(), '',
                                      self.units, 'codex-fixture-exec.service', 'DEV-1')
        self.assertEqual(code, 37)
        self.assertEqual((self.dispatch / 'run.done').read_text(), '37\n')
        self.assertIn('模拟外层挂载失败', (self.dispatch / 'codex-run.err').read_text())
        self.assertEqual(outside.read_text(), '保留原件')
        self.assertFalse((self.dispatch / 'codex-run.jsonl').read_bytes())

    def test_pid_preflight_rejects_without_explicit_switch_and_nonblank_reason(self):
        mounts = self.plan()
        failed = subprocess.CompletedProcess([], 1, '', '模拟独立 PID 挂载失败')
        for flag, reason in (('', ''), ('0', '已核实原因'), ('', '已核实原因'), ('1', '  \t\n')):
            with self.subTest(flag=flag, reason=reason), \
                 patch.object(launch_sandbox.subprocess, 'run', return_value=failed) as probe:
                with self.assertRaisesRegex(RuntimeError, '独立 PID 沙箱预检失败，派发已拒绝'):
                    launch_sandbox.preflight(mounts, flag, reason)
                probe.assert_called_once_with([launch_sandbox.BWRAP, *mounts, '--', '/bin/true'],
                                              capture_output=True, text=True)
        self.assertFalse((self.dispatch / 'run.sh').exists())
        self.assertFalse(self.units.exists())

    def test_pid_preflight_prefers_isolation_even_when_shared_fallback_is_authorized(self):
        mounts = self.plan()
        success = subprocess.CompletedProcess([], 0, '', '')
        with patch.object(launch_sandbox.subprocess, 'run', return_value=success) as probe:
            selected = launch_sandbox.preflight(mounts, '1', '隔离失败时才使用')
        probe.assert_called_once_with([launch_sandbox.BWRAP, *mounts, '--', '/bin/true'],
                                      capture_output=True, text=True)
        self.assertEqual(selected, dict(mounts=mounts, shared_pid=False, shared_pid_reason=None))

    def test_pid_preflight_allows_shared_only_with_reason_and_records_selection(self):
        mounts = self.plan()
        shared_mounts = [arg for arg in mounts if arg != '--unshare-pid']
        reason = '宿主证据已核对\n第二行理由'
        failed = subprocess.CompletedProcess([], 1, '', '模拟独立 PID 挂载失败')
        success = subprocess.CompletedProcess([], 0, '', '')
        with patch.object(launch_sandbox.subprocess, 'run', side_effect=[failed, success]) as probe, \
             contextlib.redirect_stderr(io.StringIO()) as warning:
            selected = launch_sandbox.preflight(mounts, '1', reason)
        self.assertEqual([call.args[0] for call in probe.call_args_list], [
            [launch_sandbox.BWRAP, *mounts, '--', '/bin/true'],
            [launch_sandbox.BWRAP, *shared_mounts, '--', '/bin/true'],
        ])
        self.assertIn('警告', warning.getvalue())
        self.assertIn('共享 PID', warning.getvalue())
        self.assertEqual(selected, dict(mounts=shared_mounts, shared_pid=True, shared_pid_reason=reason))
        unit = 'codex-fixture-exec.service'
        with patch.object(launch_sandbox.subprocess, 'run', return_value=success) as execute:
            code = launch_sandbox.run(self.dispatch, 'fixture-model', 'high', json.dumps(selected), '',
                                      self.units, unit, 'DEV-1')
        self.assertEqual(code, 0)
        self.assertEqual(execute.call_args.args[0][:len(shared_mounts) + 1], [launch_sandbox.BWRAP, *shared_mounts])
        self.assertEqual(execute.call_args.args[0][len(shared_mounts) + 1:len(shared_mounts) + 4],
                         ['--', '/bin/bash', str(self.dispatch / 'run.sh')])
        record = launch_sandbox.unit_records.read(self.units, unit)
        self.assertIs(record['shared_pid'], True)
        self.assertEqual(record['shared_pid_reason'], reason)
        script = self.dispatch / 'run.sh'
        self.assertEqual(script.read_text().splitlines()[:3],
                         ['#!/bin/bash', '# shared_pid=true',
                          '# shared_pid_reason=' + json.dumps(reason, ensure_ascii=False)])
        subprocess.run(['bash', '-n', str(script)], check=True)

    def test_pid_preflight_refuses_if_authorized_shared_mount_also_fails(self):
        failed = subprocess.CompletedProcess([], 1, '', '模拟两种挂载均失败')
        with patch.object(launch_sandbox.subprocess, 'run', return_value=failed) as probe:
            with self.assertRaisesRegex(RuntimeError, '共享 PID 沙箱预检失败，派发已拒绝'):
                launch_sandbox.preflight(self.plan(), '1', '容器迁移期')
        self.assertEqual(probe.call_count, 2)

    def test_non_seat_mount_plan_keeps_checkouts_and_git_metadata_read_only(self):
        policy = self.policy()
        cached_trees = self.home / '.codex' / 'worktrees'
        cached_trees.mkdir()
        mounts = launch_sandbox.prepare_mounts(policy, '', self.dispatch, self.workdir, '')
        bindings = {mounts[i + 2] for i, option in enumerate(mounts) if option == '--bind'}
        self.assertEqual(bindings, {str(self.workdir), str(self.dispatch), str(self.dispatch / 'tmp'),
                                   '/tmp', *map(str, self.caches)})
        self.assertIn(('--ro-bind', str(cached_trees), str(cached_trees)), zip(mounts, mounts[1:], mounts[2:]))
        for checkout in (self.seat, self.primary, self.common, self.root):
            with self.subTest(checkout=checkout), self.assertRaisesRegex(ValueError, '重叠'):
                launch_sandbox.prepare_mounts(policy, '', self.dispatch, checkout, '')
        (self.workdir / 'unregistered' / '.git').mkdir(parents=True)
        with self.assertRaisesRegex(ValueError, '包含 Git 仓库'):
            launch_sandbox.prepare_mounts(policy, '', self.dispatch, self.workdir, '')

    def test_review_tmp_workdir_is_bound_after_private_tmp(self):
        workdir = Path('/tmp/cp6-review-fixture')
        args = launch_sandbox.mount_arguments([workdir, self.tmp], self.hidden, workdir, self.tmp,
                                             allow_tmp_children=True)
        bindings = list(zip(args, args[1:], args[2:]))
        alias = ('--bind', str(self.tmp), '/tmp')
        scratch = ('--bind', str(workdir), str(workdir))
        self.assertLess(bindings.index(alias), bindings.index(scratch))
        with self.assertRaisesRegex(ValueError, '保留挂载重叠'):
            launch_sandbox.mount_arguments([Path('/tmp')], self.hidden, Path('/tmp'), self.tmp,
                                           allow_tmp_children=True)

    def test_unit_metadata_replaced_on_same_service_and_registration_failure_stops_launch(self):
        unit = 'codex-fixture-exec.service'
        records = launch_sandbox.unit_records
        records.write(self.units, unit, 'DEV-1', self.dispatch)
        records.write(self.units, unit, None, self.workdir)
        record = records.read(self.units, unit)
        self.assertEqual((record['seat_id'], record['dispatch_dir']), (None, str(self.workdir)))
        bad_directory = self.root / 'not-a-directory'
        bad_directory.touch()
        with patch.object(launch_sandbox.subprocess, 'run') as execute:
            code = launch_sandbox.run(self.dispatch, 'fixture-model', 'high', self.isolated_plan(), '',
                                      bad_directory, unit, '')
            execute.assert_not_called()
        self.assertEqual(code, 2)
        self.assertEqual((self.dispatch / 'run.done').read_text(), '2\n')

    def shell_launch_fixture(self, *, preflight_fails=False):
        tools = self.repo / 'tools/worktrees'
        fixture_tools = self.root / 'fixture-tools'
        codex = fixture_tools / 'codex'
        codex.mkdir(parents=True)
        launcher = codex / 'launch-codex.sh'
        shutil.copy2(tools / 'codex/launch-codex.sh', launcher)
        (fixture_tools / 'registry.py').symlink_to(tools / 'registry.py')
        policy = self.root / 'fixture-registry.json'
        policy.write_text(json.dumps(dict(schema_version=3, capacity={},
                                          hosts={'fixture-host': self.policy()})), encoding='utf-8')
        subprocess.run(['git', 'init', '-q', str(self.primary)], check=True)
        (self.dispatch / 'prompt.md').write_text('模拟派发', encoding='utf-8')
        (codex / 'launch_sandbox.py').write_text(f"""import sys
from pathlib import Path
mode = sys.argv[1]
if mode == 'plan':
    print('[]')
elif mode == 'preflight':
    if {preflight_fails!r}:
        print(sys.argv[-1], file=sys.stderr)
        sys.exit(37)
    print('{{}}')
else:
    assert mode == 'run'
    dispatch = Path(sys.argv[2])
    assert not (dispatch / 'run.refused').exists()
    (dispatch / 'codex-run.jsonl').write_text('{{"type":"turn.completed"}}\\n')
    (dispatch / 'run.sh').write_text('# 本轮运行\\n')
    (dispatch / 'codex-last.txt').write_text('本轮结果')
    (dispatch / 'run.done').write_text('0\\n')
""", encoding='utf-8')
        marker = self.root / 'systemd-called'
        mock_systemd = self.root / 'systemd-run'
        mock_systemd.write_text(f"""#!/usr/bin/python3
import os
import sys
from pathlib import Path
Path({str(marker)!r}).touch()
args = sys.argv[1:]
command = args[args.index('--') + 1:]
os.execv(command[0], command)
""", encoding='utf-8')
        mock_systemd.chmod(0o755)
        env = dict(os.environ, CP6_HOST='fixture-host', CP6_WORKTREE_REGISTRY=str(policy),
                   HOME=str(self.home), PATH=str(self.root) + ':' + os.environ['PATH'],
                   CP6_SANDBOX_SHARED_PID_REASON='夹具环境值勿存')
        return launcher, env, marker

    def seed_previous_outcome(self):
        previous = {'run.done': '0\n', 'codex-last.txt': '上一轮结果', 'run.sh': '# 上一轮脚本\n'}
        for name, value in previous.items():
            (self.dispatch / name).write_text(value, encoding='utf-8')
        return previous

    def assert_archived_outcome(self, previous):
        stamps = set()
        for name, value in previous.items():
            archives = list(self.dispatch.glob(f'{name}.prev-*'))
            self.assertEqual(len(archives), 1)
            self.assertEqual(archives[0].read_text(encoding='utf-8'), value)
            stamps.add(archives[0].name.split('.prev-', 1)[1])
        self.assertEqual(len(stamps), 1)
        self.assertRegex(stamps.pop(), r'^\d{8}T\d{6}\.\d{9}Z$')

    def test_resume_preflight_refusal_archives_old_success_and_fails_watchdog(self):
        launcher, env, marker = self.shell_launch_fixture(preflight_fails=True)
        previous = self.seed_previous_outcome()
        (self.dispatch / 'codex-run.jsonl').write_text('{"type":"turn.completed"}\n')
        args = [launcher, 'FIXTURE', 'EXEC', '--workdir', self.workdir, self.dispatch, 'fixture', 'high',
                'resume', 'fixture-session']
        result = subprocess.run(args, env=env, capture_output=True, text=True)
        self.assertEqual(result.returncode, 37, result.stderr)
        self.assertIn('夹具环境值勿存', result.stderr)
        self.assertFalse(marker.exists())
        for name in previous:
            self.assertFalse((self.dispatch / name).exists())
        self.assert_archived_outcome(previous)
        refusal = (self.dispatch / 'run.refused').read_text(encoding='utf-8')
        self.assertIn('PID 沙箱预检失败', refusal)
        self.assertNotIn('夹具环境值勿存', refusal)
        watchdog = self.repo / 'tools/worktrees/codex/watchdog.sh'
        checked = subprocess.run([watchdog, self.dispatch], capture_output=True, text=True)
        self.assertEqual(checked.returncode, 1)
        self.assertIn('run.refused', checked.stderr)

    def test_invalid_resume_arguments_also_archive_previous_outcome(self):
        launcher = self.repo / 'tools/worktrees/codex/launch-codex.sh'
        previous = self.seed_previous_outcome()
        result = subprocess.run([launcher, 'FIXTURE', 'EXEC', 'DEV-1', self.dispatch, 'fixture', 'high',
                                 'resume', '非法会话'], capture_output=True, text=True)
        self.assertEqual(result.returncode, 2)
        for name in previous:
            self.assertFalse((self.dispatch / name).exists())
        self.assert_archived_outcome(previous)
        self.assertIn('参数校验未通过', (self.dispatch / 'run.refused').read_text(encoding='utf-8'))

    def test_successful_launch_and_resume_keep_normal_current_outputs(self):
        launcher, env, marker = self.shell_launch_fixture()
        args = [launcher, 'FIXTURE', 'EXEC', '--workdir', self.workdir, self.dispatch, 'fixture', 'high']
        watchdog = self.repo / 'tools/worktrees/codex/watchdog.sh'
        for attempt in ('fresh', 'resume'):
            with self.subTest(attempt=attempt):
                extra = ['resume', 'fixture-session'] if attempt == 'resume' else []
                if extra:
                    (self.dispatch / 'run.refused').write_text('旧拒绝', encoding='utf-8')
                result = subprocess.run([*args, *extra], env=env, capture_output=True, text=True)
                self.assertEqual(result.returncode, 0, result.stderr)
                self.assertTrue(marker.exists())
                self.assertEqual((self.dispatch / 'run.done').read_text(), '0\n')
                self.assertEqual((self.dispatch / 'codex-last.txt').read_text(), '本轮结果')
                self.assertFalse((self.dispatch / 'run.refused').exists())
                self.assertEqual(subprocess.run([watchdog, self.dispatch], capture_output=True).returncode, 0)
                if extra:
                    self.assert_archived_outcome({'run.done': '0\n', 'codex-last.txt': '本轮结果',
                                                  'run.sh': '# 本轮运行\n', 'run.refused': '旧拒绝'})
                else:
                    self.assertFalse(list(self.dispatch.glob('*.prev-*')))

    def test_real_bwrap_hides_paths_blocks_home_writes_and_allows_normal_git_commit(self):
        probe = subprocess.run([launch_sandbox.BWRAP, '--ro-bind', '/', '/', '--dev', '/dev',
                                '--unshare-pid', '--proc', '/proc',
                                '--', '/bin/true'], capture_output=True, text=True)
        namespace_unavailable = probe.returncode and (
            'create a new namespace' in probe.stderr or 'Operation not permitted' in probe.stderr
        )
        if not namespace_unavailable:
            self.assertEqual(probe.returncode, 0, probe.stderr)
        subprocess.run(['git', 'init', '-q', str(self.primary)], check=True)
        (self.seat / '.git').write_text(f'gitdir: {self.common}\n', encoding='utf-8')
        policy = {
            'schema_version': 3, 'capacity': {},
            'hosts': {'fixture-host': self.policy()},
        }
        registry_path = self.root / 'registry.json'
        registry_path.write_text(json.dumps(policy), encoding='utf-8')
        mock_systemd = self.root / 'systemd-run'
        mock_systemd.write_text("""#!/usr/bin/python3
import os
import sys
args = sys.argv[1:]
assert {'--user', '--unit=codex-fixture-exec.service', '--collect'} <= set(args)
command = args[args.index('--') + 1:]
assert command[:2] == ['/usr/bin/env', '-i']
seat_mode = command[-1] == 'DEV-1'
if seat_mode:
    assert {'MemoryMax=20G', 'CPUQuota=600%', 'TasksMax=4096'} <= set(args)
else:
    assert command[-1] == '' and {'MemoryMax=12G', 'CPUQuota=300%', 'TasksMax=2048'} <= set(args)
    assert all(not value.startswith('CP6_SEAT_') for value in command)
worker = command.index('/usr/bin/python3')
check = (
    'import os, sys; '
    'print("FAKE_TOKEN 存在：" + ("是" if "FAKE_TOKEN" in os.environ else "否"), flush=True); '
    'assert "FAKE_TOKEN" not in os.environ; '
    'assert "CP6_HOST" not in os.environ and "CP6_WORKTREE_REGISTRY" not in os.environ; '
    'assert os.environ["TMPDIR"] == "/tmp"; '
    'os.execv(sys.argv[1], sys.argv[1:])'
)
os.execv(command[0], [*command[:worker], '/usr/bin/python3', '-c', check, *command[worker:]])
""", encoding='utf-8')
        mock_systemd.chmod(0o755)
        codex = self.home / '.nvm' / 'versions' / 'node' / 'v22.0.0' / 'bin' / 'codex'
        codex.parent.mkdir(parents=True)
        codex.write_text("""#!/usr/bin/python3
import json
import os
from pathlib import Path
import subprocess
import sys
args = sys.argv[1:]
assert args[0] == 'exec' and '--dangerously-bypass-approvals-and-sandbox' in args
assert 'sandbox_mode=workspace-write' not in args
resume = args[1] == 'resume'
if resume:
    assert args[2] == 'fixture-session' and '-C' not in args
else:
    assert args[args.index('-C') + 1] == os.getcwd()
fixture = json.load(sys.stdin)
assert os.getcwd() == fixture['workdir']
assert os.readlink('/proc/self/ns/pid') != fixture['caller_pidns']
assert os.readlink('/proc/self') == str(os.getpid())
assert 'FAKE_TOKEN' not in os.environ
print('FAKE_TOKEN 存在：否', file=sys.stderr)
for path in fixture['hidden']:
    result = subprocess.run(['/usr/bin/test', '-e', path])
    assert result.returncode == 1
    print('隐藏路径存在：否', file=sys.stderr)
assert Path(fixture['visible']).is_file()
home_write = subprocess.run(['/usr/bin/touch', os.environ['HOME'] + '/unlisted-write'], capture_output=True)
assert home_write.returncode != 0
print('家目录额外写入：拒绝', file=sys.stderr)
assert os.environ['TMPDIR'] == '/tmp'
Path('/tmp/share-probe').touch()
if fixture['review']:
    assert 'CP6_SEAT_ID' not in os.environ
    for path in (fixture['seat'], fixture['common']):
        result = subprocess.run(['/usr/bin/touch', str(Path(path) / 'unexpected-write')], capture_output=True)
        assert result.returncode != 0
    Path('review-proof.txt').write_text('fixture')
    print('非席位派发 · 席位和主仓 Git 公共目录写入拒绝', file=sys.stderr)
elif not resume:
    Path('sandbox-proof.txt').write_text('fixture')
    subprocess.run(['git', 'add', 'sandbox-proof.txt'], check=True)
    subprocess.run(['git', '-c', 'user.name=Fixture', '-c', 'user.email=fixture@example.test',
                    'commit', '-qm', '隔离测试'], check=True)
    print('普通 git commit：通过', file=sys.stderr)
Path(args[args.index('-o') + 1]).write_text('模拟 Codex')
print(json.dumps({'type': 'turn.completed'}))
sys.exit(17 if resume else 0)
""", encoding='utf-8')
        codex.chmod(0o755)
        env = dict(os.environ, HOME=str(self.home), FAKE_TOKEN='x',
                   CP6_HOST='fixture-host', CP6_WORKTREE_REGISTRY=str(registry_path),
                   PATH=str(self.root) + ':' + os.environ['PATH'])
        env.pop('CP6_SANDBOX_ALLOW_SHARED_PID', None)
        env.pop('CP6_SANDBOX_SHARED_PID_REASON', None)
        launch = self.repo / 'tools' / 'worktrees' / 'codex' / 'launch-codex.sh'
        for mode, resume, expected in (('seat', False, 0), ('seat', True, 17), ('review', False, 0)):
            review = mode == 'review'
            workdir = self.workdir if review else self.seat
            prompt = dict(review=review, workdir=str(workdir), seat=str(self.seat), common=str(self.common),
                          hidden=list(map(str, self.hidden)), visible=str(self.sibling),
                          caller_pidns=os.readlink('/proc/self/ns/pid'))
            (self.dispatch / 'prompt.md').write_text(json.dumps(prompt), encoding='utf-8')
            selector = ['--workdir', str(workdir)] if review else ['DEV-1']
            extra = ['resume', 'fixture-session'] if resume else []
            command = [str(launch), 'FIXTURE', 'EXEC', *selector, str(self.dispatch), 'fixture-model', 'high', *extra]
            result = subprocess.run(command, capture_output=True, text=True, env=env, timeout=45)
            if namespace_unavailable:
                self.assertNotEqual(result.returncode, 0)
                self.assertIn('独立 PID 沙箱预检失败，派发已拒绝', result.stderr)
                self.assertNotIn('FAKE_TOKEN 存在', result.stdout)
                self.assertFalse(self.units.exists())
                self.assertFalse((self.dispatch / 'run.sh').exists())
                self.assertFalse((self.dispatch / 'run.done').exists())
                self.assertIn('PID 沙箱预检失败', (self.dispatch / 'run.refused').read_text(encoding='utf-8'))
                continue
            err = (self.dispatch / 'codex-run.err').read_text() if (self.dispatch / 'codex-run.err').exists() else ''
            self.assertIn('FAKE_TOKEN 存在：否', result.stdout, result.stderr)
            record = launch_sandbox.unit_records.read(self.units, 'codex-fixture-exec.service')
            self.assertEqual(record['seat_id'], None if review else 'DEV-1')
            self.assertEqual(result.returncode, expected, result.stderr + err)
            self.assertEqual(int((self.dispatch / 'run.done').read_text()), expected)
            self.assertEqual(err.count('隐藏路径存在：否'), len(self.hidden))
            self.assertIn('FAKE_TOKEN 存在：否', err)
            self.assertIn('家目录额外写入：拒绝', err)
            if review:
                self.assertIn('席位和主仓 Git 公共目录写入拒绝', err)
                self.assertTrue((self.workdir / 'review-proof.txt').is_file())
                self.assertTrue((self.dispatch / 'tmp' / 'share-probe').is_file())
                self.assertFalse((self.seat / 'unexpected-write').exists())
                self.assertFalse((self.common / 'unexpected-write').exists())
            elif not resume:
                self.assertIn('普通 git commit：通过', err)
            self.assertTrue((self.tmp / 'share-probe').is_file())
        if namespace_unavailable:
            self.skipTest('真实 CLI 预检已拒绝且未调用 systemd；当前会话无法建立独立 bwrap PID 命名空间，待宿主机补证')
        self.assertFalse((self.home / 'unlisted-write').exists())
        record = subprocess.check_output(['git', '-C', str(self.seat), 'show', 'HEAD:sandbox-proof.txt'], text=True)
        self.assertEqual(record, 'fixture')
