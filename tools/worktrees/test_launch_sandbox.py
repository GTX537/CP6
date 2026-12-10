"""核对派发挂载、失败关闭和真实 bwrap 隔离。"""
import json
import os
from pathlib import Path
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
        fixture = tempfile.TemporaryDirectory(prefix='.cp6-launch-probe-', dir=self.repo)
        self.addCleanup(fixture.cleanup)
        self.root = Path(fixture.name)
        self.home = self.root / 'home'
        self.seat = self.root / 'seat'
        self.primary = self.root / 'primary'
        self.common = self.primary / '.git'
        self.dispatch = self.root / '派发 $ 目录'
        self.tmp = self.root / 'seat-tmp'
        self.caches = [self.home / '.codex', self.home / '.nuget', self.home / '.npm']
        self.writable = [self.seat, self.common, self.dispatch, self.tmp, *self.caches]
        self.hidden = [self.home / name for name in (
            '.ssh', '.config/gh', '.config/cp6', 'pg', 'cp6-demo', 'cp6-migration/private',
        )] + [self.root / 'run' / 'user' / str(os.getuid())]
        for directory in [self.seat, self.primary, self.dispatch, self.tmp, *self.caches, *self.hidden]:
            directory.mkdir(parents=True, exist_ok=True)
        self.sibling = self.home / '.config' / 'visible'
        self.sibling.write_text('隔离夹具', encoding='utf-8')
        (self.home / 'alias').symlink_to('.ssh')

    def plan(self):
        return launch_sandbox.mount_arguments(self.writable, self.hidden, self.seat, self.tmp)

    def test_mount_plan_hides_exact_paths_and_only_allows_declared_writes(self):
        args = self.plan()
        self.assertEqual(args[:8], ['--die-with-parent', '--ro-bind', '/', '/', '--dev', '/dev', '--proc', '/proc'])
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
            code = launch_sandbox.run(self.dispatch, 'fixture-model', 'high', json.dumps(self.plan()), '')
        self.assertEqual(code, 2)
        self.assertEqual((self.dispatch / 'run.done').read_text(), '2\n')
        self.assertIn('派发已拒绝', (self.dispatch / 'codex-run.err').read_text())
        self.assertFalse((self.dispatch / 'codex-run.jsonl').read_bytes())

    def test_failed_bwrap_retains_error_and_never_invokes_an_unsandboxed_command(self):
        bwrap = self.root / 'fixture-bwrap'
        bwrap.write_text('#!/bin/sh\necho "模拟外层挂载失败" >&2\nexit 37\n', encoding='utf-8')
        bwrap.chmod(0o755)
        outside = self.root / 'outside.txt'
        outside.write_text('保留原件', encoding='utf-8')
        (self.dispatch / 'codex-run.err').symlink_to(outside)
        with patch.object(launch_sandbox, 'BWRAP', str(bwrap)):
            code = launch_sandbox.run(self.dispatch, 'fixture-model', 'high', json.dumps(self.plan()), '')
        self.assertEqual(code, 37)
        self.assertEqual((self.dispatch / 'run.done').read_text(), '37\n')
        self.assertIn('模拟外层挂载失败', (self.dispatch / 'codex-run.err').read_text())
        self.assertEqual(outside.read_text(), '保留原件')
        self.assertFalse((self.dispatch / 'codex-run.jsonl').read_bytes())

    def test_real_bwrap_hides_paths_blocks_home_writes_and_allows_normal_git_commit(self):
        probe = subprocess.run([launch_sandbox.BWRAP, '--ro-bind', '/', '/', '--dev', '/dev', '--proc', '/proc',
                                '--', '/bin/true'], capture_output=True, text=True)
        namespace_unavailable = probe.returncode and (
            'create a new namespace' in probe.stderr or 'Operation not permitted' in probe.stderr
        )
        if not namespace_unavailable:
            self.assertEqual(probe.returncode, 0, probe.stderr)
        subprocess.run(['git', 'init', '-q', '--separate-git-dir', str(self.common), str(self.seat)], check=True)
        policy = {
            'schema_version': 3, 'capacity': {},
            'hosts': {'fixture-host': {
                'status': 'active', 'capacity': {},
                'primary_checkouts': [{'path': str(self.primary)}],
                'sandbox': {'hidden_paths': list(map(str, self.hidden)), 'writable_paths': list(map(str, self.caches))},
                'shared_cache': {'nuget_packages': str(self.home / '.nuget' / 'packages')},
                'slots': [{
                    'id': 'DEV-1', 'path': str(self.seat), 'tmp_dir': str(self.tmp),
                    'port_range': {'first': 55700, 'last': 55749},
                    'postgres': {'socket_dir': str(self.home / 'pg' / 'run')},
                    'codex': {'memory_max': '20G', 'cpu_quota': '600%', 'tasks_max': 4096},
                }],
            }},
        }
        registry_path = self.root / 'registry.json'
        registry_path.write_text(json.dumps(policy), encoding='utf-8')
        mock_systemd = self.root / 'systemd-run'
        mock_systemd.write_text("""#!/usr/bin/python3
import os
import sys
args = sys.argv[1:]
assert {'--user', '--unit=codex-fixture-exec', '--collect', 'MemoryMax=20G',
        'CPUQuota=600%', 'TasksMax=4096'} <= set(args)
command = args[args.index('--') + 1:]
assert command[:2] == ['/usr/bin/env', '-i']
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
assert os.getcwd() == fixture['seat']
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
if not resume:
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
        prompt = dict(seat=str(self.seat), hidden=list(map(str, self.hidden)), visible=str(self.sibling))
        (self.dispatch / 'prompt.md').write_text(json.dumps(prompt), encoding='utf-8')
        env = dict(os.environ, HOME=str(self.home), FAKE_TOKEN='x',
                   CP6_HOST='fixture-host', CP6_WORKTREE_REGISTRY=str(registry_path),
                   PATH=str(self.root) + ':' + os.environ['PATH'])
        launch = self.repo / 'tools' / 'worktrees' / 'codex' / 'launch-codex.sh'
        command = [str(launch), 'FIXTURE', 'EXEC', 'DEV-1', str(self.dispatch), 'fixture-model', 'high']
        for resume, extra, expected in ((False, [], 0), (True, ['resume', 'fixture-session'], 17)):
            result = subprocess.run([*command, *extra], capture_output=True, text=True, env=env, timeout=45)
            err = (self.dispatch / 'codex-run.err').read_text() if (self.dispatch / 'codex-run.err').exists() else ''
            self.assertIn('FAKE_TOKEN 存在：否', result.stdout, result.stderr)
            if namespace_unavailable:
                self.assertNotEqual(result.returncode, 0)
                self.assertEqual(int((self.dispatch / 'run.done').read_text()), result.returncode)
                self.assertIn('bwrap:', err)
                self.assertNotIn('隐藏路径存在：否', err)
                self.assertFalse((self.seat / 'sandbox-proof.txt').exists())
                continue
            self.assertEqual(result.returncode, expected, result.stderr + err)
            self.assertEqual(int((self.dispatch / 'run.done').read_text()), expected)
            self.assertEqual(err.count('隐藏路径存在：否'), len(self.hidden))
            self.assertIn('FAKE_TOKEN 存在：否', err)
            self.assertIn('家目录额外写入：拒绝', err)
            if not resume:
                self.assertIn('普通 git commit：通过', err)
            self.assertTrue((self.tmp / 'share-probe').is_file())
        if namespace_unavailable:
            self.skipTest('白名单和外层失败关闭已验证；当前会话无法建立新 bwrap，未执行真实挂载断言')
        self.assertFalse((self.home / 'unlisted-write').exists())
        record = subprocess.check_output(['git', '-C', str(self.seat), 'show', 'HEAD:sandbox-proof.txt'], text=True)
        self.assertEqual(record, 'fixture')
