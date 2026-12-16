"""Lifecycle behavior, including real OS lock contention; no product checkout is created."""
import importlib.util
import json
import multiprocessing
import tempfile
import unittest
from unittest.mock import Mock, patch
from types import SimpleNamespace
from pathlib import Path

if importlib.util.find_spec('manage'):
    import manage
else:
    manage = None


class FakeGit:
    def __init__(self):
        self.head = 'a' * 40
        self.roots = {'CP6': 'main'}
        self.current = 'old-task'
        self.dirty = []
        self.ignored = []
        self.extra = 0
        self.remote = {}
        self.locals = {}
        self.processes = []
        self.adopted = False
        self.deleted = []
        self.dependencies = []
        self.delete_fails = False

    def layout(self, policy, bindings):
        rows = [dict(path=v['path'], repository=v['repository'], primary=False)
                for v in bindings.values()]
        rows += [dict(path='extra'+str(i), repository='CP6', primary=False) for i in range(self.extra)]
        return rows

    def workspace(self, path):
        return dict(repository='CP6', head=self.head, branch=self.current, dirty=self.dirty,
                    local_files=self.ignored, processes=self.processes)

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


class LifecycleTests(unittest.TestCase):
    def setUp(self):
        self.assertIsNotNone(manage, 'Unified lifecycle entry manage.py is not implemented')
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.state = Path(self.temp.name)/'state.json'
        self.policy = dict(current_platform='windows', limits=dict(development_worktrees=2,integration_worktrees=1),
            slots=[dict(id='DEV-1',path='dev1',repository='CP6',kind='development'),
                   dict(id='DEV-2',path='dev2',repository='CP6.AI-Handoff',kind='development'),
                   dict(id='INTEGRATION-1',path='integration',repository='CP6',kind='integration')])
        self.policy['active_platforms'] = {slot['id']: 'windows' for slot in self.policy['slots']}
        self.git = FakeGit()
        self.manager = manage.Manager(self.policy, self.state, self.git)

    def start(self, task='TASK-1'):
        return self.manager.start('CP6','DEV-1',task,'OWNER',None,'main',None,[])

    def finish(self, outcome='merged'):
        return self.manager.finish('CP6','TASK-1','OWNER',self.git.head,outcome,
            'related verification passed','review passed','https://example.test/delivery',1,None,
            '','',True)

    def platform_manager(self, current, active):
        policy = dict(self.policy, current_platform=current,
                      active_platforms={slot['id']: active for slot in self.policy['slots']})
        return manage.Manager(policy, self.state.with_name(f'{current}.json'), FakeGit())

    def test_active_host_allows_start_resume_and_bind_on_both_platforms(self):
        for platform in ('windows', 'linux'):
            with self.subTest(platform=platform):
                manager = self.platform_manager(platform, platform)
                manager.git.roots['CP6.CRM'] = 'crm'
                with patch.object(manager.git, 'default_target', return_value='main', create=True), \
                        patch.object(manager.git, 'replace', create=True) as replace:
                    self.assertEqual(manager.bind('DEV-2', 'CP6.CRM', 'OWNER')['repository'], 'CP6.CRM')
                    replace.assert_called_once()
                manager.start('CP6', 'DEV-1', 'TASK-1', 'OWNER', None, 'main', None, [])
                resumed = manager.resume('CP6', 'TASK-1', 'OWNER', manager.git.head, '继续验证')
                self.assertEqual(resumed['status'], 'active')
                persisted = manager.path.read_bytes()
                self.assertNotIn('active_platform', manager.read()['slots']['DEV-1'])
                self.assertEqual(manager.status()['slots']['DEV-1'].get('active_platform'), platform)
                self.assertEqual(manager.path.read_bytes(), persisted)

    def test_inactive_host_rejects_start_and_bind_on_both_platforms(self):
        for current, active in (('windows', 'linux'), ('linux', 'windows')):
            for command, args in (
                ('bind', ('DEV-1', 'CP6', 'OWNER')),
                ('start', ('CP6', 'DEV-1', 'TASK-1', 'OWNER', None, 'main', None, [])),
            ):
                with self.subTest(current=current, command=command):
                    manager = self.platform_manager(current, active)
                    with self.assertRaisesRegex(manage.Refusal, f'^ACTIVE_PLATFORM: .*{current}.*{active}'):
                        getattr(manager, command)(*args)
                    self.assertFalse(manager.path.exists())
                    self.assertFalse(manager.git.locals)

    def test_real_registry_routes_remote_and_unknown_slots_before_local_access(self):
        registry = Path(manage.__file__).resolve().parents[2] / 'docs/development/worktrees/registry.json'
        for host, remote, slots in (('linux', 'windows', ('DEV-4', 'INTEGRATION-2')),
                                    ('windows', 'linux', ('DEV-1', 'DEV-3', 'INTEGRATION-1'))):
            policy = manage.registry_config.load(registry, platform=host, home=self.state.parent,
                                                 windows_root=self.state.parent)
            backend = Mock(wraps=self.git)
            manager = manage.Manager(policy, self.state, backend)
            for slot in (*slots, 'DEV-5'):
                self.assertNotIn(slot, manager.registered_slots)
                self.assertEqual(policy['active_platforms'].get(slot), None if slot == 'DEV-5' else remote)
                expected = 'SLOT' if slot == 'DEV-5' else 'ACTIVE_PLATFORM'
                state = dict(schema_version=2, slots={s['id']: s for s in policy['slots']},
                             tasks={'CP6:OLD': dict(slot=slot, owner='OWNER')})
                self.state.write_text(json.dumps(state), encoding='utf-8')
                before = self.state.read_bytes()
                for command, args in (
                    ('start', ('CP6', slot, 'TASK-1', 'OWNER', None, 'main', None, [])),
                    ('bind', (slot, 'CP6', 'OWNER')),
                    ('resume', ('CP6', 'OLD', 'OWNER', self.git.head, '续接')),
                    ('record_pr', ('CP6', 'OLD', 'OWNER', 1)),
                    ('finish', ('CP6', 'OLD', 'OWNER', self.git.head, 'merged', '验证', '复核', '报告',
                                1, None, '', '', True)),
                ):
                    with self.subTest(host=host, slot=slot, command=command):
                        backend.reset_mock()
                        with self.assertRaises(manage.Refusal) as exc:
                            getattr(manager, command)(*args)
                        self.assertEqual(exc.exception.code, expected)
                        self.assertIn(slot, str(exc.exception))
                        self.assertEqual(self.state.read_bytes(), before)
                        self.assertEqual(backend.mock_calls, [])

    def test_active_task_can_still_record_verified_pr(self):
        task = self.start()
        pr = dict(headRefName=task['branch'], headRefOid=self.git.head, baseRefName=task['target'],
                  url='https://example.test/pr/1')
        with patch.object(self.git, 'gh', create=True, return_value=pr):
            self.manager.record_pr('CP6', 'TASK-1', 'OWNER', 1)
        saved = self.manager.read()
        self.assertEqual(saved['tasks']['CP6:TASK-1']['pr'], 1)
        self.assertEqual(saved['slots']['DEV-1']['task'], 'CP6:TASK-1')

    def test_inactive_host_rejects_resume_and_reports_forged_state(self):
        for current, active in (('windows', 'linux'), ('linux', 'windows')):
            with self.subTest(current=current):
                original = self.platform_manager(current, current)
                original.start('CP6', 'DEV-1', 'TASK-1', 'OWNER', None, 'main', None, [])
                manager = self.platform_manager(current, active)
                with self.subTest(state='已有任务'):
                    report = manager.status()['slots']['DEV-1']
                    self.assertIn('ACTIVE_PLATFORM:', report.get('active_platform_error', ''))
                state = original.read()
                state['slots']['DEV-1']['active_platform'] = current
                original.write(state)
                persisted = original.path.read_bytes()

                manager.git = original.git
                with self.assertRaisesRegex(manage.Refusal, '^ACTIVE_PLATFORM:'):
                    manager.resume('CP6', 'TASK-1', 'OWNER', manager.git.head, '伪造主机')
                report = manager.status()['slots']['DEV-1']
                self.assertEqual(report['active_platform'], active)
                self.assertIn('ACTIVE_PLATFORM:', report['active_platform_error'])
                self.assertEqual(manager.path.read_bytes(), persisted)

    def test_forged_state_cannot_redirect_an_active_slot_to_another_path(self):
        policy = dict(self.policy, active_platforms={'DEV-1': 'windows', 'DEV-2': 'linux', 'INTEGRATION-1': 'windows'})
        manager = manage.Manager(policy, self.state, self.git)
        for field in ('path', 'replacement_path'):
            with self.subTest(field=field):
                state = dict(schema_version=2, tasks={}, slots={
                    slot['id']: dict(slot, task=None) for slot in self.policy['slots']})
                state['slots']['DEV-1'][field] = state['slots']['DEV-2']['path']
                manager.write(state)
                persisted = manager.path.read_bytes()
                with self.assertRaisesRegex(manage.Refusal, '^SLOT_STATE:'):
                    manager.bind('DEV-1', 'CP6', 'OWNER')
                self.assertEqual(manager.path.read_bytes(), persisted)
                self.assertFalse(manager.git.locals)

    def test_legacy_registry_defaults_to_windows_on_both_platforms(self):
        registry = self.state.with_name('registry.json')
        layout = {key: self.policy[key] for key in ('slots', 'limits')}
        for fixture in (dict(schema_version=2, **layout),
                        dict(schema_version=3, platforms=dict(windows=layout, linux=layout))):
            registry.write_text(json.dumps(fixture), encoding='utf-8')
            for platform in ('windows', 'linux'):
                with self.subTest(schema=fixture['schema_version'], platform=platform):
                    policy = manage.registry_config.load(registry, platform=platform)
                    state = self.state.with_name(f'{fixture["schema_version"]}-{platform}.json')
                    manager = manage.Manager(policy, state, FakeGit())
                    args = ('CP6', 'DEV-1', 'TASK-1', 'OWNER', None, 'main', None, [])
                    if platform == 'windows':
                        self.assertEqual(manager.start(*args)['status'], 'active')
                    else:
                        with self.assertRaisesRegex(manage.Refusal, '^ACTIVE_PLATFORM:'):
                            manager.start(*args)
                        self.assertFalse(state.exists())
                    self.assertEqual(manager.status()['slots']['DEV-1'].get('active_platform'), 'windows')

    def test_over_quota_is_rejected_before_checkout(self):
        self.git.extra = 1
        with self.assertRaisesRegex(manage.Refusal,'QUOTA'):
            self.start()
        self.assertEqual(self.git.current,'old-task')

    def test_new_seat_uses_existing_state_without_overwriting_current_binding(self):
        existing = self.manager.read()
        existing['slots']['DEV-2']['repository'] = 'CP6'
        self.manager.write(existing)
        persisted = self.state.read_bytes()
        third = dict(id='DEV-3', path='dev3', repository='CP6', kind='development')
        policy = dict(self.policy, current_platform='linux', slots=[*self.policy['slots'], third],
                      limits=dict(development_worktrees=3, integration_worktrees=1),
                      active_platforms={**self.policy['active_platforms'], 'DEV-3': 'linux'})
        manager = manage.Manager(policy, self.state, self.git)
        status = manager.status()
        self.assertEqual(status['slots']['DEV-3'], dict(third, task=None, active_platform='linux'))
        self.assertEqual(status['slots']['DEV-2']['repository'], 'CP6')
        self.assertEqual(self.state.read_bytes(), persisted)
        started = manager.start('CP6', 'DEV-3', 'TASK-3', 'OWNER', None, 'main', None, [])
        self.assertEqual(started['slot'], 'DEV-3')
        self.assertEqual(manager.read()['slots']['DEV-2']['repository'], 'CP6')

    def test_same_slot_cannot_be_claimed_twice(self):
        self.start()
        with self.assertRaisesRegex(manage.Refusal,'OCCUPIED'):
            self.start('TASK-2')

    def windows_with_old_slots(self):
        path = Path(manage.__file__).resolve().parents[2] / 'docs/development/worktrees/registry.json'
        # 还原复核目录仅保留、尚未启用 INTEGRATION-2 时的登记。
        registry = json.loads(path.read_text(encoding='utf-8'))
        windows = registry['platforms']['windows']
        review = next(s for s in windows['slots'] if s['id'] == 'INTEGRATION-2')
        windows['slots'].remove(review)
        del registry['active_platforms']['INTEGRATION-2']
        windows['retained_worktrees'] = [dict(path=review['path'], repository=review['repository'],
                                              previous_slot=review['previous_slot'], status='retained')]
        fixture = self.state.with_name('registry.json')
        fixture.write_text(json.dumps(registry), encoding='utf-8')
        policy = manage.registry_config.load(fixture, platform='windows', windows_root=self.state.parent)
        retained, = policy['retained_worktrees']
        self.assertEqual(Path(retained['path']), self.state.parent / 'CP6-worktrees/s02-00-20261012')
        self.assertEqual((retained['status'], retained['repository']), ('retained', 'CP6'))
        self.assertNotIn('id', retained)
        manager = manage.Manager(policy, self.state, self.git)
        previous = manager.read()
        old_path = previous['slots'].pop('DEV-4')['path']
        previous['slots']['DEV-1'] = dict(id='DEV-1', path=old_path, repository='CP6',
                                          kind='development', task=None)
        previous['slots']['INTEGRATION-1'] = dict(id='INTEGRATION-1', repository='CP6', kind='integration',
                                                  path=retained['path'], task=None)
        previous['slots']['DEV-2']['repository'] = 'CP6.CRM'
        previous['tasks']['CP6:OLD'] = dict(slot='DEV-1', status='merged', owner='OWNER', seat_released=True)
        manager.write(previous)
        return manager, previous

    def test_windows_can_claim_dev4_without_changing_other_bindings(self):
        manager, previous = self.windows_with_old_slots()
        before = self.state.read_bytes()
        state = manager.status()
        self.assertEqual(self.state.read_bytes(), before)
        self.assertEqual(set(state['slots']), {'DEV-4', 'DEV-2'})
        self.assertEqual(state['slots']['DEV-4']['path'], previous['slots']['DEV-1']['path'])
        rows = self.git.layout(manager.policy, previous['slots'])
        manager.policy['limits'].update(development_worktrees=2, integration_worktrees=0)
        with patch.object(self.git, 'layout', return_value=rows):
            retained = [r for r in manager.layout(state) if r.get('status') == 'retained']
            self.assertEqual([r['path'] for r in retained], [previous['slots']['INTEGRATION-1']['path']])
            record = manager.start('CP6', 'DEV-4', 'TASK-4', 'OWNER', None, 'main', None, [])
        self.assertEqual(record['slot'], 'DEV-4')
        saved = json.loads(self.state.read_text(encoding='utf-8'))
        self.assertEqual(set(saved['slots']), {'DEV-4', 'DEV-2'})
        self.assertEqual(saved['slots']['DEV-2'], previous['slots']['DEV-2'])
        self.assertEqual(saved['tasks']['CP6:OLD'], previous['tasks']['CP6:OLD'])
        with self.assertRaisesRegex(manage.Refusal, '^OCCUPIED:'):
            manager.start('CP6', 'DEV-4', 'OTHER', 'OWNER', None, 'main', None, [])

    def test_windows_old_slots_are_not_dispatchable(self):
        manager, previous = self.windows_with_old_slots()
        before = self.state.read_bytes()
        for slot in ('DEV-1', 'INTEGRATION-1'):
            with self.subTest(slot=slot), self.assertRaisesRegex(manage.Refusal, '^ACTIVE_PLATFORM:'):
                manager.start('CP6', slot, 'OTHER', 'OWNER', None, 'main', None, [])
        with self.assertRaisesRegex(manage.Refusal, '^ACTIVE_PLATFORM:'):
            manager.resume('CP6', 'OLD', 'OWNER', self.git.head, '已收尾')
        with self.assertRaisesRegex(manage.Refusal, '^ACTIVE_PLATFORM:'):
            manager.record_pr('CP6', 'OLD', 'OWNER', 1)
        with self.assertRaisesRegex(manage.Refusal, '^ACTIVE_PLATFORM:'):
            manager.finish('CP6', 'OLD', 'OWNER', self.git.head, 'merged', '验证', '复核', '报告',
                           1, None, '', '', True)
        with self.assertRaisesRegex(manage.Refusal, '^ACTIVE_PLATFORM:'):
            manager.bind('DEV-3', 'CP6.CRM', 'OWNER')
        self.git.roots['CP6.CRM'] = 'crm'
        if manager.active_platforms['DEV-2'] == 'windows':
            self.assertEqual(manager.bind('DEV-2', 'CP6.CRM', 'OWNER'), previous['slots']['DEV-2'])
        else:
            with self.assertRaisesRegex(manage.Refusal, '^ACTIVE_PLATFORM:'):
                manager.bind('DEV-2', 'CP6.CRM', 'OWNER')
        self.assertEqual(self.state.read_bytes(), before)

    def test_windows_rejects_unsafe_old_slot_without_overwriting_state(self):
        manager, previous = self.windows_with_old_slots()
        for slot in ('DEV-1', 'INTEGRATION-1'):
            for change in (dict(task='CP6:BUSY'), dict(replacement={'repository': 'CP6.CRM'}),
                           dict(repository='CP6.CRM'), dict(path='unexpected'), {}):
                snapshot = json.loads(json.dumps(previous))
                snapshot['slots'][slot].update(change)
                if not change:
                    snapshot['tasks']['CP6:BUSY'] = dict(slot=slot, status='closing')
                manager.write(snapshot)
                before = self.state.read_bytes()
                with self.subTest(slot=slot, change=change), self.assertRaisesRegex(manage.Refusal, '^SLOT_STATE:'):
                    manager.start('CP6', 'DEV-4', 'TASK-4', 'OWNER', None, 'main', None, [])
                self.assertEqual(self.state.read_bytes(), before)
                self.assertFalse(self.git.locals)

    def test_windows_missing_slot_does_not_hide_unreleased_task(self):
        manager, previous = self.windows_with_old_slots()
        del previous['slots']['DEV-1']
        previous['tasks']['CP6:BUSY'] = dict(slot='DEV-1', status='active')
        manager.write(previous)
        before = self.state.read_bytes()
        with self.assertRaisesRegex(manage.Refusal, '^SLOT_STATE:'):
            manager.start('CP6', 'DEV-4', 'TASK-4', 'OWNER', None, 'main', None, [])
        self.assertEqual(self.state.read_bytes(), before)

    def test_only_exact_retained_repository_and_path_can_skip_quota(self):
        manager, previous = self.windows_with_old_slots()
        state = manager.status()
        path = previous['slots']['INTEGRATION-1']['path']
        for repo, location in (('CP6.CRM', path), ('CP6', path + '-other')):
            rows = self.git.layout(manager.policy, state['slots'])
            rows.append(dict(path=location, repository=repo, primary=False))
            with self.subTest(repo=repo), patch.object(self.git, 'layout', return_value=rows), \
                    self.assertRaisesRegex(manage.Refusal, '^UNREGISTERED:'):
                manager.layout(state)

    def test_windows_stale_binding_cannot_share_reused_or_retained_path(self):
        manager, previous = self.windows_with_old_slots()
        rows = self.git.layout(manager.policy, {k: v for k, v in previous['slots'].items() if k != 'DEV-2'})
        for slot in ('DEV-1', 'INTEGRATION-1'):
            state = manager.status()
            state['slots']['DEV-2']['path'] = previous['slots'][slot]['path']
            state['slots']['DEV-2']['repository'] = 'CP6'
            with self.subTest(slot=slot), patch.object(self.git, 'layout', return_value=rows), \
                    self.assertRaisesRegex(manage.Refusal, '^SLOT_STATE:'):
                manager.layout(state)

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
