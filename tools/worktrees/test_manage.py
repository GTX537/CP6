"""Lifecycle behavior, including real OS lock contention; no product checkout is created."""
import importlib.util
import io
import json
import multiprocessing
import os
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch
from types import SimpleNamespace
from pathlib import Path

if importlib.util.find_spec('manage'):
    import manage
    import process_scan
    import registry
    import unit_records
else:
    manage = None


class FakeGit:
    def __init__(self):
        self.head = 'a' * 40
        self.current = 'old-task'
        self.dirty = []
        self.ignored = []
        self.extra = 0
        self.remote = {}
        self.locals = {}
        self.processes = []
        self.review_trees = []
        self.unverified_processes = []
        self.unverified_outside_dispatch = []
        self.adopted = False
        self.deleted = []
        self.dependencies = []
        self.delete_fails = False

    def layout(self, policy, bindings):
        rows = [dict(path=v['path'], repository=v['repository'], primary=False)
                for v in bindings.values()]
        rows += [dict(path='extra'+str(i), repository='CP6', primary=False) for i in range(self.extra)]
        return rows + self.review_trees

    def scan_processes(self):
        return process_scan.Scan([], self.unverified_processes, self.unverified_outside_dispatch)

    def workspace(self, path, scan=None):
        return dict(repository='CP6', head=self.head, branch=self.current, dirty=self.dirty,
                    local_files=self.ignored, processes=self.processes,
                    unverified_processes=self.unverified_processes)

    def target(self, repo, target): return 'a' * 40
    def saved(self, repo, head): return True
    def tips(self, repo): return self.locals.copy(), self.remote.copy()
    def prs(self, repo, branch): return []
    def checkout(self, path, branch, base):
        self.current = branch
        self.head = base
        self.locals[branch] = base
    def adoption(self, task, head, pr, adopted_commit):
        if not self.adopted:
            raise manage.Refusal('NOT_ADOPTED', 'not adopted in remote target')
        return dict(method='verified-test-adoption', target_head='a'*40)
    def dependent_branches(self, task, head): return self.dependencies
    def detach(self, path, target): self.current = ''; self.head = target
    def delete_branch(self, task, head):
        if self.delete_fails: raise manage.Refusal('REMOTE_CHANGED', 'remote tip changed')
        self.deleted.append((task['branch'], head)); self.locals.pop(task['branch'], None)
        self.remote.pop(task['branch'], None)


def occupy_worker(policy, state, gate, queue, task):
    gate.wait()
    try:
        manage.Manager(policy, Path(state), FakeGit()).start('CP6', 'DEV-1', task, task, None, 'main', None, [])
        queue.put('OK')
    except manage.Refusal as e:
        queue.put(e.code)


class RegistryTests(unittest.TestCase):
    def setUp(self):
        registry_env = patch.dict(os.environ)
        registry_env.start()
        self.addCleanup(registry_env.stop)
        os.environ.pop('CP6_WORKTREE_REGISTRY', None)

    def test_explicit_host_wins_over_hostname(self):
        with patch.dict(os.environ, {'CP6_HOST': 'windows-dev'}), \
             patch.object(registry.socket, 'gethostname', side_effect=AssertionError):
            policy = registry.load(registry.default_path())
        self.assertEqual(policy['host_id'], 'windows-dev')
        self.assertEqual(policy['status'], 'standby')

    def test_hostname_is_case_insensitive(self):
        with patch.dict(os.environ, {}, clear=True), patch.object(registry.socket, 'gethostname', return_value='CP6Dev'):
            policy = registry.load(registry.default_path())
        self.assertEqual(policy['host_id'], 'cp6dev')
        self.assertEqual(policy['status'], 'active')
        self.assertEqual([s['port_range'] for s in policy['slots']], [
            {'first': 55700, 'last': 55749},
            {'first': 55750, 'last': 55799},
            {'first': 55800, 'last': 55849},
        ])
        self.assertEqual(policy['capacity']['min_free_gib'], {'/': 30})

    def test_unknown_host_is_rejected_without_fallback(self):
        with patch.object(registry.socket, 'gethostname', return_value='cp6dev'), \
             patch.dict(os.environ, {'CP6_HOST': 'missing'}), self.assertRaisesRegex(registry.RegistryError, '^HOST:'):
            registry.load(registry.default_path())
        with patch.dict(os.environ, {}, clear=True), patch.object(registry.socket, 'gethostname', return_value='missing'), \
             self.assertRaisesRegex(registry.RegistryError, '^HOST:'):
            registry.load(registry.default_path())

    def test_legacy_schema_two_is_loaded_without_host_selection(self):
        original = dict(schema_version=2, primary_checkouts=[{'path': 'D:/CP6'}], slots=[],
                        scan_containers=['D:/CP6-worktrees'], capacity={'min_free_gib': {'D:/': 50}})
        with tempfile.TemporaryDirectory() as folder, patch.dict(os.environ, {'CP6_HOST': 'missing'}):
            path = Path(folder) / 'legacy.json'
            path.write_text(json.dumps(original), encoding='utf-8-sig')
            self.assertEqual(registry.load(path), original)

    def test_windows_paths_and_capacity_are_preserved(self):
        with patch.dict(os.environ, {'CP6_HOST': 'WINdows-dev'}):
            policy = registry.load(registry.default_path())
        self.assertEqual([p['path'] for p in policy['primary_checkouts']],
                         ['D:/CP6', 'D:/CP6.CRM', 'D:/CP6/CP6.Platform', 'D:/CP6.AI-Handoff'])
        self.assertEqual([s['path'] for s in policy['slots']], [
            'D:/CP6-worktrees/wave17-dispatch-20261018', 'D:/CP6-worktrees/dev-2',
            'D:/CP6-worktrees/s02-00-20261012',
        ])
        self.assertEqual(policy['slots'][1]['repository'], 'CP6.AI-Handoff')
        self.assertEqual(policy['slots'][1]['replacement_path'], 'D:/CP6-worktrees/dev-2')
        self.assertEqual(policy['capacity']['min_free_gib'], {'C:/': 25, 'D:/': 50})
        self.assertEqual(policy['capacity']['baseline_logical_bytes'], 54928714067)
        self.assertEqual(policy['capacity']['warn_seat_gib'], 8)
        self.assertEqual(len(policy['retained_non_workspaces']), 4)

    def test_registry_override_and_explicit_cli_path(self):
        default = Path(registry.__file__).resolve().parents[2] / 'docs/development/worktrees/registry.json'
        with patch.dict(os.environ, {}, clear=True):
            self.assertEqual(registry.default_path(), default)
        with tempfile.TemporaryDirectory() as folder:
            env = dict(os.environ, CP6_WORKTREE_REGISTRY=str(Path(folder) / 'missing.json'), CP6_HOST='missing')
            cmd = [sys.executable, '-B', str(Path(manage.__file__).resolve())]
            missing = subprocess.run([*cmd, 'status'], cwd=folder, env=env, capture_output=True, text=True)
            self.assertEqual(missing.returncode, 2)
            self.assertIn('missing.json', missing.stderr)
            explicit = subprocess.run([*cmd, '--registry', str(default), 'status'],
                                      cwd=folder, env=env, capture_output=True, text=True)
            self.assertEqual(explicit.returncode, 2)
            self.assertIn('HOST:', explicit.stderr)

    def test_standby_cli_refuses_before_reading_windows_checkouts(self):
        env = dict(os.environ, CP6_HOST='windows-dev', CP6_WORKTREE_REGISTRY=str(registry.default_path()))
        cmd = [sys.executable, '-B', str(Path(manage.__file__).resolve())]
        for args in (['start', '--task', 'TEST-1'], ['bind']):
            result = subprocess.run([*cmd, *args, '--repository', 'CP6', '--owner', 'COORD', '--slot', 'DEV-1'],
                                    env=env, capture_output=True, text=True)
            self.assertEqual(result.returncode, 2)
            self.assertIn('HOST_STANDBY:', result.stderr)


@unittest.skipUnless(sys.platform.startswith('linux'), '需要 Linux /proc 和 fcntl')
class LinuxRuntimeTests(unittest.TestCase):
    def test_fcntl_lock_is_held_and_released(self):
        import fcntl
        with tempfile.TemporaryDirectory() as folder:
            lock = Path(folder) / 'state.lock'
            with manage.exclusive(lock), lock.open('r+b') as other:
                with self.assertRaises(BlockingIOError):
                    fcntl.flock(other, fcntl.LOCK_EX | fcntl.LOCK_NB)
            with lock.open('r+b') as other:
                fcntl.flock(other, fcntl.LOCK_EX | fcntl.LOCK_NB)

    def test_posix_process_scan_boundaries_and_ancestry(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            seat = root / 'dev-1'
            other = root / 'elsewhere'

            def entry(pid, *, ppid=1, args=(), cwd=other, exe='/usr/bin/python3'):
                proc = root / str(pid)
                proc.mkdir()
                (proc / 'stat').write_text(f'{pid} (模拟) 名) S {ppid} 0 0\n')
                (proc / 'cmdline').write_bytes(b'\0'.join(os.fsencode(arg) for arg in ('fixture', *args)) + b'\0')
                (proc / 'cwd').symlink_to(cwd)
                (proc / 'exe').symlink_to(exe)

            entry(10, ppid=11, cwd=seat)
            entry(11, ppid=12, cwd=seat)
            entry(12, cwd=seat)
            entry(20, args=[f'--tree={seat}/file'])
            entry(21, cwd=seat / 'nested')
            entry(22, exe=seat / 'bin' / 'tool')
            entry(23, cwd=root / 'dev-10', args=[str(root / 'dev-10')], exe=root / 'dev-10' / 'tool')
            entry(24, args=[f'--checkout=/elsewhere{seat}', f'--checkout={seat}-old',
                            f'--checkout=/elsewhere\x24{seat}'])
            entry(25, cwd=root / 'DEV-1', args=[str(root / 'DEV-1')])
            entry(26, cwd=seat)
            entry(27, cwd=seat)
            entry(103, args=[str(root / 'dev-1 archive/file')])
            entry(104, args=[str(root / 'dev-1:archive/file')])
            entry(28, args=[f'--tree={seat} archive/file', f'--tree={seat}:archive/file'])
            entry(29, args=[f'cd {seat}/work'])
            entry(30, args=[str(seat)])
            entry(31, args=[str(seat / 'archive file')])
            entry(32, args=[f'--tree={seat}'])
            (root / '27' / 'cwd').unlink()
            (root / 'self').symlink_to('10')

            read_bytes = Path.read_bytes

            def readable(path):
                if path.parent.name == '26':
                    raise PermissionError('模拟 /proc EACCES')
                return read_bytes(path)

            with patch.object(process_scan.os, 'getpid', return_value=50), patch.object(Path, 'read_bytes', readable):
                rows = process_scan.processes(root).rows
            self.assertEqual({row['pid'] for row in process_scan.references(seat, rows)}, {20, 21, 22, 30, 31, 32})
            self.assertTrue({10, 11, 12, 26, 27}.isdisjoint(row['ProcessId'] for row in rows))

    def test_real_proc_matches_child_working_directory_only(self):
        with tempfile.TemporaryDirectory() as folder, subprocess.Popen(
            [sys.executable, '-B', '-c',
             'import os, sys; print(os.readlink("/proc/self"), flush=True); sys.stdin.read()'],
            cwd=folder, stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True,
        ) as child:
            try:
                proc_pid = int(child.stdout.readline().strip())
                rows = process_scan.processes().rows
                row = next(row for row in rows if row['ProcessId'] == proc_pid)
                self.assertNotIn(os.fsencode(folder), b'\0'.join(row['CommandLine']))
                self.assertIn(proc_pid, [ref['pid'] for ref in process_scan.references(folder, rows)])
                self.assertNotIn(int(os.readlink('/proc/self')), [row['ProcessId'] for row in rows])
            finally:
                child.stdin.close()
                child.wait(timeout=10)

    def test_unreadable_proc_classifies_tracked_unknown_and_outside_units(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            seat = root / 'dev-1'
            uid = os.getuid()
            units = root / 'units'
            unit_records.write(units, 'codex-task-exec.service', 'DEV-1', root / 'task')
            unit_records.write(units, 'codex-review-coord.service', None, root / 'review')
            unit_records.write(units, 'codex-unbound-exec.service', 'UNKNOWN-SEAT', root / 'unbound')
            cases = (
                (101, uid, 'codex', 'app.slice/codex-task-exec.service/child.scope'),
                (102, uid + 1, 'codex', 'app.slice/codex-foreign-exec.service'),
                (103, uid, 'codex', 'session-88.scope'),
                (104, uid, 'codex', 'app.slice/codex-missing-exec.service'),
                (105, uid, 'codex', 'session-88.scope'),
                (106, uid, 'ssh-agent', 'app.slice/cp6-github-agent.service'),
                (107, uid, 'codex', 'app.slice/codex-review-coord.service'),
                (108, uid, 'codex', 'app.slice/codex-unbound-exec.service'),
                (116, uid, 'codex', 'session-89.scope\n3:cpu:/other/codex-placeholder-exec.service'),
            )
            for pid, owner, name, cgroup in cases:
                entry = root / str(pid)
                entry.mkdir()
                (entry / 'status').write_text(f'Name:\tcodex\nUid:\t{owner}\t{owner}\t{owner}\t{owner}\n')
                (entry / 'comm').write_text(f'{name}\n')
                (entry / 'cgroup').write_text(f'0::/user.slice/user@{uid}.service/{cgroup}\n')
                (entry / 'cmdline').write_bytes(b'/usr/bin/codex\x00--token=fixture-value\x00')
                (entry / 'exe').symlink_to('/usr/bin/codex')
                (entry / 'cwd').symlink_to(seat)
            original_readlink = os.readlink
            (root / '105' / 'cwd').unlink()
            (root / 'self').symlink_to('110')

            def readlink(path):
                if path.parent.name in ('101', '102', '104', '106', '107', '108', '116') and path.name in ('cwd', 'exe'):
                    raise PermissionError('模拟不可读的进程链接')
                return original_readlink(path)

            with patch.object(process_scan.os, 'readlink', side_effect=readlink):
                scan = process_scan.processes(root, units_directory=units, seat_ids={'DEV-1'})
            self.assertEqual(process_scan.references(seat, scan.rows), [{'pid': 103, 'name': 'codex'}])
            self.assertEqual(scan.processes_by_seat, {
                'DEV-1': [dict(pid=101, name='codex', via='unit', unit='codex-task-exec.service')],
            })
            self.assertEqual([row['pid'] for row in scan.unverified_processes], [104, 108])
            self.assertEqual(scan.unverified_outside_dispatch, [
                dict(pid=106, comm='ssh-agent', unit='cp6-github-agent.service'),
                dict(pid=116, comm='codex', unit='session-89.scope'),
            ])
            summaries = (scan.unverified_processes, scan.unverified_outside_dispatch, scan.processes_by_seat)
            self.assertNotIn('fixture-value', json.dumps(summaries))

    def test_unit_lookup_uses_only_authoritative_systemd_hierarchy(self):
        with tempfile.TemporaryDirectory() as folder:
            entry = Path(folder)
            cgroup = entry / 'cgroup'
            cpu = '3:cpu:/other/codex-placeholder-exec.service\n'
            old = '7:name=systemd:/user.slice/session-89.scope\n'
            for lines, expected in (
                (cpu, None),
                (cpu + old, 'session-89.scope'),
                (old + cpu + '0::/user.slice/codex-good-exec.service/worker.scope\n', 'codex-good-exec.service'),
                ('0::/user.slice/session-89.scope\n' + cpu
                 + '7:name=systemd:/user.slice/codex-old-exec.service\n', 'session-89.scope'),
            ):
                with self.subTest(lines=lines):
                    cgroup.write_text(lines, encoding='utf-8')
                    self.assertEqual(process_scan.process_unit(entry), expected)


class LifecycleTests(unittest.TestCase):
    def setUp(self):
        self.assertIsNotNone(manage, 'Unified lifecycle entry manage.py is not implemented')
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.state = Path(self.temp.name)/'state.json'
        self.policy = dict(limits=dict(development_worktrees=2,integration_worktrees=1),
            slots=[dict(id='DEV-1',path='dev1',repository='CP6',kind='development'),
                   dict(id='DEV-2',path='dev2',repository='CP6.AI-Handoff',kind='development'),
                   dict(id='INTEGRATION-1',path='integration',repository='CP6',kind='integration')])
        self.git = FakeGit()
        self.manager = manage.Manager(self.policy, self.state, self.git)

    def start(self, task='TASK-1'):
        return self.manager.start('CP6','DEV-1',task,'OWNER',None,'main',None,[])

    def finish(self, outcome='merged'):
        return self.manager.finish('CP6','TASK-1','OWNER',self.git.head,outcome,
            'related verification passed','review passed','https://example.test/delivery',1,None,
            '','',True)

    def test_over_quota_is_rejected_before_checkout(self):
        self.git.extra = 1
        with self.assertRaisesRegex(manage.Refusal,'QUOTA'):
            self.start()
        self.assertEqual(self.git.current,'old-task')

    def test_coordinator_review_tree_requires_exact_registration_and_detached_head(self):
        self.policy['coordinator_trees'] = ['coord']
        row = dict(path='coord', repository='CP6', primary=False, detached=True)
        self.git.review_trees = [row]
        result = self.manager.layout(self.manager.read())
        self.assertEqual([r['path'] for r in result if r.get('coordinator_review')], ['coord'])
        row.update(path='coord-extra')
        with self.assertRaisesRegex(manage.Refusal, 'QUOTA'):
            self.manager.layout(self.manager.read())
        row.update(path='coord', detached=False)
        with self.assertRaisesRegex(manage.Refusal, 'COORDINATOR_TREE'):
            self.manager.layout(self.manager.read())

    def test_partial_process_scan_refuses_lifecycle_before_layout_or_state_changes(self):
        self.git.unverified_processes = [dict(pid=101, comm='codex', unit='codex-unknown-exec.service')]
        calls = (self.start, self.finish,
                 lambda: self.manager.resume('CP6', 'TASK-1', 'OWNER', self.git.head, '继续任务'),
                 lambda: self.manager.bind('DEV-1', 'CP6', 'OWNER'))
        for call in calls:
            with self.subTest(call=call.__name__), patch.object(self.git, 'layout') as layout:
                with self.assertRaisesRegex(manage.Refusal, 'PROCESS_SCAN_PARTIAL.*由总控在沙箱外执行'):
                    call()
                layout.assert_not_called()
                self.assertFalse(self.state.exists())

    def test_status_reports_partial_and_keeps_workspace_checks(self):
        partial = [dict(pid=101, comm='codex', unit='codex-unknown-exec.service')]
        outside = [dict(pid=102, comm='sshd-session', unit='session-15.scope')]
        self.git.unverified_processes = partial
        self.git.unverified_outside_dispatch = outside
        self.git.runtime = self.state.parent
        with patch.object(manage.registry, 'load', return_value=self.policy), \
             patch.object(manage, 'GitBackend', return_value=self.git), \
             patch.object(sys, 'argv', ['manage.py', 'status']), \
             patch('sys.stdout', new_callable=io.StringIO) as output:
            manage.main()
        status = json.loads(output.getvalue())
        self.assertEqual(status['unverified_processes'], partial)
        self.assertEqual(status['unverified_outside_dispatch'], outside)
        self.assertIn('PROCESS_SCAN_PARTIAL', status['warnings'][0])
        self.assertIn('DEV-1', status['workspace_checks'])
        self.assertNotIn('layout_error', status)

    def test_outside_process_does_not_block_but_tracked_seat_process_does(self):
        self.git.unverified_outside_dispatch = [dict(pid=23, comm='ssh-agent', unit='session-8.scope')]
        self.git.processes = [dict(pid=24, name='codex', via='unit', unit='codex-task-exec.service')]
        with self.assertRaisesRegex(manage.Refusal, 'PROCESSES'):
            self.start()
        self.assertFalse(self.state.exists())
        self.git.processes.clear()
        self.assertEqual(self.start()['status'], 'active')

    def test_first_schema_three_status_initializes_empty_runtime_state(self):
        self.policy.update(schema_version=3, host_id='cp6dev', status='active')
        for slot in self.policy['slots']:
            slot['owner'] = 'COORD'
        self.assertFalse(self.state.exists())
        state = self.manager.status()
        self.assertEqual(json.loads(self.state.read_text(encoding='utf-8')), state)
        self.assertEqual(state['schema_version'], 2)
        self.assertEqual(state['tasks'], {})
        self.assertTrue(all(slot['task'] is None for slot in state['slots'].values()))
        self.assertTrue(all(slot['owner'] == 'COORD' for slot in state['slots'].values()))
        self.assertEqual(self.manager.status(), state)

    def test_standby_start_and_bind_require_flag_and_reason(self):
        self.policy.update(host_id='windows-dev', status='standby')
        for kwargs in ({}, {'allow_standby_host': True}, {'reason': 'WPF'},
                       {'allow_standby_host': True, 'reason': '  '}):
            for method, args in (
                (self.manager.start, ('CP6', 'DEV-1', 'TASK-1', 'OWNER', None, 'main', None, [])),
                (self.manager.bind, ('DEV-1', 'CP6', 'OWNER')),
            ):
                with self.subTest(method=method.__name__, kwargs=kwargs):
                    with self.assertRaisesRegex(manage.Refusal, 'HOST_STANDBY'):
                        method(*args, **kwargs)
        self.assertFalse(self.state.exists())

    def test_standby_start_records_override(self):
        self.policy.update(host_id='windows-dev', status='standby')
        record = self.manager.start('CP6','DEV-1','TASK-1','OWNER',None,'main',None,[],
                                    allow_standby_host=True, reason='WPF 本机验证')
        expected = dict(host='windows-dev', reason='WPF 本机验证', owner='OWNER')
        self.assertEqual({key: record['standby_host_override'][key] for key in expected}, expected)
        self.assertEqual(self.manager.status()['tasks']['CP6:TASK-1'], record)

    def test_standby_bind_records_override_during_and_after_replacement(self):
        self.policy.update(host_id='windows-dev', status='standby')
        self.git.roots = {'CP6': 'primary', 'CP6.CRM': 'crm'}
        self.git.default_target = lambda repo: 'main'

        def replace(*args):
            state = json.loads(self.state.read_text(encoding='utf-8'))
            self.assertEqual(state['slots']['DEV-1']['replacement']['standby_host_override']['reason'], 'AutoCAD')

        self.git.replace = replace
        record = self.manager.bind('DEV-1', 'CP6.CRM', 'OWNER', allow_standby_host=True, reason='AutoCAD')
        self.assertEqual(record['repository'], 'CP6.CRM')
        self.assertEqual(record['standby_host_override']['host'], 'windows-dev')
        self.assertEqual(record['standby_host_override']['reason'], 'AutoCAD')
        self.assertEqual(self.manager.status()['slots']['DEV-1'], record)

    def test_same_slot_cannot_be_claimed_twice(self):
        self.start()
        with self.assertRaisesRegex(manage.Refusal,'OCCUPIED'):
            self.start('TASK-2')

    def test_head_changed_during_network_checks_is_preserved(self):
        def target(*args):
            self.git.head='b'*40
            return 'a'*40
        self.git.target=target
        with self.assertRaisesRegex(manage.Refusal,'HEAD_CHANGED'):self.start()
        self.assertEqual(self.git.head,'b'*40)
        self.assertFalse(self.git.locals)
        self.assertIsNone(self.manager.status()['slots']['DEV-1']['task'])

    def test_real_parallel_claims_have_one_winner(self):
        ctx=multiprocessing.get_context('spawn');gate=ctx.Event();queue=ctx.Queue()
        workers=[ctx.Process(target=occupy_worker,args=(self.policy,str(self.state),gate,queue,t)) for t in ['T1','T2']]
        for p in workers:p.start()
        gate.set()
        result=[queue.get(timeout=20) for _ in workers]
        for p in workers:p.join(20);self.assertEqual(p.exitcode,0)
        self.assertEqual(sorted(result),['OCCUPIED','OK'])

    def test_dirty_or_ignored_unique_files_never_release_slot(self):
        self.start();self.git.adopted=True
        for attr in ['dirty','local_files']:
            self.git.dirty=['unfinished.cs'] if attr=='dirty' else []
            self.git.ignored=['.env.local'] if attr=='local_files' else []
            with self.assertRaisesRegex(manage.Refusal,'LOCAL_FILES'):
                self.finish()
            self.assertFalse(self.git.deleted)
            self.assertTrue(self.manager.status()['slots']['DEV-1']['task'])

    def test_unsaved_unadopted_result_is_not_deleted(self):
        self.start()
        with self.assertRaisesRegex(manage.Refusal,'NOT_ADOPTED'):
            self.finish()
        self.assertFalse(self.git.deleted)

    def test_completed_task_deletes_own_branch_and_releases_fixed_slot(self):
        self.start();self.git.adopted=True
        result=self.finish()
        self.assertEqual(result['status'],'merged')
        self.assertIsNone(self.manager.status()['slots']['DEV-1']['task'])
        self.assertEqual(self.git.current,'')
        self.assertEqual(len(self.git.deleted),1)

    def test_stale_record_is_not_automatically_stolen(self):
        self.start()
        d=json.loads(self.state.read_text());d['tasks']['CP6:TASK-1']['updated_at']='2000-01-01T00:00:00+00:00'
        self.state.write_text(json.dumps(d))
        with self.assertRaisesRegex(manage.Refusal,'OCCUPIED'):
            self.start('TASK-2')

    def test_wrong_repository_cannot_use_seat(self):
        with self.assertRaisesRegex(manage.Refusal,'REPOSITORY'):
            self.manager.start('CP6.CRM','DEV-1','TASK-1','OWNER',None,'main',None,[])

    def test_existing_task_branch_is_not_silently_recreated(self):
        self.git.locals['codex/task-1']='b'*40
        with self.assertRaisesRegex(manage.Refusal,'DUPLICATE_BRANCH'):
            self.start()

    def test_changed_remote_branch_cannot_be_deleted(self):
        self.start();self.git.adopted=True;self.git.delete_fails=True
        with self.assertRaisesRegex(manage.Refusal,'REMOTE_CHANGED'):
            self.finish()
        self.assertFalse(self.git.deleted)
        self.assertTrue(self.manager.status()['slots']['DEV-1']['task'])

    def test_deferred_saved_result_can_release_without_branch_deletion(self):
        self.start();self.git.remote['codex/task-1']=self.git.head
        result=self.manager.finish('CP6','TASK-1','OWNER',self.git.head,'deferred',
            'partial validation recorded','review recorded','https://example.test/report',None,None,
            'waiting for contract decision','resume from remote codex/task-1',True)
        self.assertEqual(result['status'],'deferred')
        self.assertFalse(self.git.deleted)
        self.assertIsNone(self.manager.status()['slots']['DEV-1']['task'])

    def test_running_process_prevents_finish(self):
        self.start();self.git.adopted=True;self.git.processes=[{'pid':123,'name':'owned-host'}]
        with self.assertRaisesRegex(manage.Refusal,'PROCESSES'):self.finish()
        self.assertTrue(self.manager.status()['slots']['DEV-1']['task'])

    def test_deferred_unpushed_result_cannot_release(self):
        self.start()
        with self.assertRaisesRegex(manage.Refusal,'UNSAVED_HEAD'):
            self.manager.finish('CP6','TASK-1','OWNER',self.git.head,'deferred','partial','review','report',None,None,'waiting','resume later',True)
        self.assertTrue(self.manager.status()['slots']['DEV-1']['task'])

    def test_declared_dependency_prevents_deleting_result(self):
        self.start();self.git.adopted=True
        data=json.loads(self.state.read_text());data['tasks']['CP6:NEXT']=dict(status='active',dependencies=['CP6:TASK-1'])
        self.state.write_text(json.dumps(data))
        with self.assertRaisesRegex(manage.Refusal,'DEPENDENCIES'):self.finish()
        self.assertFalse(self.git.deleted)

    def test_integration_verification_does_not_create_extra_branch(self):
        r=self.manager.start('CP6','INTEGRATION-1','TASK-1-CHECK','OWNER',None,'main',None,[],self.git.head)
        self.assertIsNone(r['branch']);self.assertFalse(self.git.locals)
        r=self.manager.finish('CP6','TASK-1-CHECK','OWNER',self.git.head,'verified',
            'related checks passed','reviewed','report',None,None,'','',True)
        self.assertEqual(r['branch_disposition'],'no-task-branch')
        self.assertIsNone(self.manager.status()['slots']['INTEGRATION-1']['task'])
        self.assertFalse(self.git.deleted)


class GitSafetyTests(unittest.TestCase):
    def backend(self):
        b=object.__new__(manage.GitBackend);b.roots={'CP6':'unused'}
        b.target=lambda *a:'b'*40
        return b

    def task(self):return dict(repository='CP6',branch='codex/task-1',target='main',base='a'*40)

    def test_workspace_reports_unit_process_only_for_its_registered_seat(self):
        backend = self.backend()
        backend.seats = {manage.inventory.norm('seat1'): 'DEV-1', manage.inventory.norm('seat2'): 'DEV-2'}
        matched = dict(pid=44, name='codex', via='unit', unit='codex-fixture-exec.service')
        scan = process_scan.Scan([], [], [], {'DEV-2': [matched]})
        with patch.object(manage.inventory, 'git', return_value=''):
            self.assertEqual(backend.workspace('seat1', scan)['processes'], [])
            self.assertEqual(backend.workspace('seat2', scan)['processes'], [matched])

    def test_squash_uses_pr_mapping_and_remote_ancestry(self):
        b=self.backend();b.gh=lambda *a:dict(state='MERGED',headRefOid='c'*40,headRefName='codex/task-1',baseRefName='main',mergeCommit={'oid':'d'*40},url='verified-pr')
        with patch.object(manage.inventory,'git',return_value=SimpleNamespace(returncode=0)) as command:
            result=b.adoption(self.task(),'c'*40,12,None)
        self.assertEqual(result['commit'],'d'*40)
        self.assertIn('d'*40,command.call_args.args)

    def test_pr_with_newer_source_cannot_prove_old_head(self):
        b=self.backend();b.gh=lambda *a:dict(state='MERGED',headRefOid='e'*40,headRefName='codex/task-1',baseRefName='main',mergeCommit={'oid':'d'*40},url='verified-pr')
        with self.assertRaisesRegex(manage.Refusal,'PR'):b.adoption(self.task(),'c'*40,12,None)

    def test_remote_deletion_is_conditional_and_local_is_not_deleted_on_failure(self):
        b=self.backend();b.events_safe=lambda *a:None
        b.tips=lambda *a:({'codex/task-1':'c'*40},{'codex/task-1':'c'*40})
        with patch.object(manage.inventory,'git',return_value=SimpleNamespace(returncode=1,stderr='expected SHA mismatch')) as command:
            with self.assertRaisesRegex(manage.Refusal,'DELETE_FAILED'):b.delete_branch(self.task(),'c'*40)
        args=command.call_args.args
        self.assertIn('--force-with-lease=refs/heads/codex/task-1:'+('c'*40),args)
        self.assertIn(':refs/heads/codex/task-1',args)
        self.assertNotIn('update-ref',args)


if __name__=='__main__':unittest.main()
