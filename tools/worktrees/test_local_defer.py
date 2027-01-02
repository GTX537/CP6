"""仅使用临时合成仓与模拟的 PR、进程数据。"""

from contextlib import redirect_stderr, redirect_stdout
import hashlib
import io
import json
import os
from pathlib import Path
import sys
from unittest.mock import patch

import inventory
import manage
from test_build_resume import SeatTests


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


class LocalDeferCase(SeatTests):
    branch = 'codex/card-1'
    task_key = 'CP6:CARD-1'

    def setUp(self):
        super().setUp()
        self.manager, self.seat = self.host('windows', 'DEV-4')
        self.base = self.start(self.manager, slot='DEV-4')['base']
        self.put(self.seat, 'draft.txt', '未通过的本机稿')
        inventory.git(self.seat, 'add', 'draft.txt')
        self.commit(self.seat, '本机提交')
        self.head = inventory.git(self.seat, 'rev-parse', 'HEAD')
        self.tree = inventory.git(self.seat, 'rev-parse', 'HEAD^{tree}')
        self.bundle = self.root / 'archive' / 'only.bundle'
        self.bundle.parent.mkdir()
        self.cold = self.bundle.parent / 'cold.git'
        self.receipt = self.put(self.root, 'report.md', '尚未复核通过')
        self.make_bundle(self.branch)

    def make_bundle(self, *refs):
        inventory.git(self.seat, 'bundle', 'create', str(self.bundle), *refs)

    def record(self):
        return self.manager.read()['tasks'][self.task_key]

    def approve(self, action='defer-local', **changes):
        record = self.record()
        data = dict(authority='cp6-local-lead', approved=True, action=action, repository='CP6', task='CARD-1',
                    slot='DEV-4', owner='OWNER', branch=self.branch, base=self.base, head=self.head,
                    target_head=self.base, remote_head=None, publish=False, review_interrupted=False,
                    bundle=str(self.bundle), bundle_sha256=digest(self.bundle), receipt=str(self.receipt),
                    receipt_sha256=digest(self.receipt), lease_updated_at=record['updated_at'])
        if action == 'resume-local':
            data['defer_approval_sha256'] = record['proof']['approval_sha256']
        data.update(changes)
        text = json.dumps(data, ensure_ascii=False)
        signature = hashlib.sha256(text.encode()).hexdigest()
        self.put(self.manager.path.parent, f'local-approvals/{signature}.json', text)
        return signature

    def call(self, action='defer-local', approval=None, *, owner='OWNER', record=None, reviewed=True):
        args = ['manage.py', action, '--repository', 'CP6', '--task', 'CARD-1', '--owner', owner,
                '--head', self.head]
        if action == 'verify-local':
            if record:
                args.extend(['--record', str(record)])
        else:
            args.extend(['--approval-sha256', approval or self.approve(action), '--reason', '逐单决定'])
            if reviewed:
                args.append('--dependencies-reviewed')
            if action == 'defer-local':
                args.extend(['--validation', '仅已做定向检查', '--next-action', '等待另行批准'])
        output = io.StringIO()
        with patch.object(sys, 'argv', args), redirect_stdout(output), redirect_stderr(io.StringIO()), \
                patch.object(manage.registry_config, 'load', return_value=self.manager.policy):
            try:
                manage.main()
            except SystemExit as error:
                self.fail(f'本机入口未接受 {action}，退出码 {error.code}')
        return json.loads(output.getvalue())

    def blocked(self, *args, **kwargs):
        before = self.manager.path.read_bytes()
        with self.assertRaises((manage.Refusal, ValueError)):
            self.call(*args, **kwargs)
        self.assertEqual(self.manager.path.read_bytes(), before)


class LocalDeferTests(LocalDeferCase):
    def test_exact_proof_offline_restore_without_source_or_origin(self):
        approval = self.approve()
        result = self.call(approval=approval)
        self.assertEqual(result, self.record())
        self.assertEqual((result['status'], result['outcome'], result['branch_disposition'], result['review']),
                         ('deferred', 'deferred', 'retained-local-bundle', 'BLOCKED'))
        self.assertIs(result['seat_released'], True)
        self.assertIsNone(self.manager.read()['slots']['DEV-4']['task'])
        self.assertEqual(result['proof'], dict(method='local-bundle-v1', ref=self.branch, head=self.head,
                         tree=self.tree, base=self.base, bundle=str(self.bundle), bundle_sha256=digest(self.bundle),
                         cold=str(self.cold), remote_head=None, receipt_sha256=digest(self.receipt),
                         approval_sha256=approval, publish=False))
        self.assertEqual(inventory.git(self.seat, 'rev-parse', self.branch), self.head)
        self.assertEqual(inventory.git(self.seat, 'rev-parse', 'HEAD'), self.base)
        self.assertEqual(inventory.git(self.seat, 'branch', '--show-current'), '')
        self.assertEqual(inventory.git(self.origin, 'branch', '--format=%(refname:short)'), 'main')
        before = self.manager.path.read_bytes()
        self.assertEqual(self.call('verify-local')['head'], self.head)
        self.assertEqual(self.manager.path.read_bytes(), before)
        result.pop('local_resume_eligible', None)
        ticket = self.put(self.root, 'record.json', json.dumps(result))
        (self.root / 'windows').rename(self.root / 'unavailable')
        self.origin.rename(self.root / 'disconnected')
        with patch.object(manage, 'GitBackend', side_effect=AssertionError('不得借用原仓')):
            self.assertEqual(self.call('verify-local', record=ticket)['tree'], self.tree)
        self.assertEqual(inventory.git(self.cold, 'show', self.head + ':draft.txt'), '未通过的本机稿')
        self.assertEqual(inventory.git(self.cold, 'rev-parse', self.head + '^'), self.base)
        self.assertEqual(inventory.git(self.cold, 'remote'), '')
        self.assertFalse((self.cold / 'objects/info/alternates').exists())

    def test_legacy_local_record_cannot_use_ordinary_resume_or_handoff(self):
        state = self.manager.read()
        state['tasks'][self.task_key].update(status='deferred', outcome='deferred', seat_released=True,
            branch_disposition='retained-local-bundle', finished_head=self.head, review='BLOCKED',
            proof=dict(method='local-bundle-v1', publish=False))
        state['slots']['DEV-4']['task'] = None
        self.manager.write(state)
        inventory.git(self.seat, 'switch', '--detach', self.base)
        with self.assertRaises(manage.Refusal):
            self.manager.handoff('CP6', 'CARD-1', 'OWNER', self.head, 'DEV-3')
        with self.assertRaises(manage.Refusal):
            self.manager.resume('CP6', 'CARD-1', 'OWNER', self.head, '普通续接')

    def test_only_explicit_new_approval_original_seat_and_scoped_cache(self):
        self.put(self.seat, self.outputs[0])
        self.put(self.seat, self.web_cache)
        approval = self.approve()
        self.call(approval=approval)
        seat = self.manager.read()['slots']['DEV-4']
        self.assertEqual(seat['retained_build'], dict(scope=self.manager.build_scope(seat), roots=['src/App/bin/Release/']))
        self.blocked('resume-local', approval)
        self.blocked('resume-local', self.approve('resume-local', slot='DEV-3'))
        self.blocked('resume-local', self.approve('resume-local', defer_approval_sha256='a' * 64))
        stale = self.approve('resume-local')
        state = self.manager.read()
        state['slots']['DEV-4']['retained_build']['scope']['slot'] = 'DEV-3'
        self.manager.write(state)
        self.blocked('resume-local', stale)
        state['slots']['DEV-4'] = seat
        self.manager.write(state)
        result = self.call('resume-local', stale)
        self.assertEqual((result['status'], result['review'], result['slot']), ('active', 'BLOCKED', 'DEV-4'))
        self.assertEqual(inventory.git(self.seat, 'branch', '--show-current'), self.branch)
        self.assertEqual(inventory.git(self.seat, 'rev-parse', 'HEAD'), self.head)
        self.assertNotIn('retained_build', self.manager.read()['slots']['DEV-4'])
        self.assertTrue((self.seat / self.outputs[0]).exists())
        self.blocked(approval=approval)

    def test_no_replay_after_review_interruption_or_unknown_eligibility(self):
        self.call(approval=self.approve(review_interrupted=True))
        self.blocked('resume-local')
        state = self.manager.read()
        state['tasks'][self.task_key].pop('local_resume_eligible', None)
        self.manager.write(state)
        self.blocked('resume-local')
        with self.assertRaises(manage.Refusal):
            self.manager.resume('CP6', 'CARD-1', 'OWNER', self.head, '禁止重投')

    def test_missing_wrong_or_unbound_approval_and_owner(self):
        self.blocked(approval='a' * 64)
        self.blocked(owner='OTHER')
        self.blocked(reviewed=False)
        for change in (dict(authority='OTHER'), dict(task='CARD-2'), dict(head=self.base), dict(base=self.head),
                       dict(publish=True), dict(review_interrupted=None), dict(receipt_sha256='0' * 64),
                       dict(bundle_sha256='f' * 64), dict(lease_updated_at='')):
            with self.subTest(change=change):
                self.blocked(approval=self.approve(**change))
        self.assertFalse(self.cold.exists())

    def test_non_windows_inactive_wrong_kind_and_ambiguous_registration(self):
        policy = self.manager.policy
        with patch.dict(policy, current_platform='linux'):
            self.blocked()
        with patch.dict(policy['active_platforms'], {'DEV-4': 'linux'}):
            self.blocked()
        with patch.dict(policy['slots'][0], kind='integration'):
            self.blocked()
        state = self.manager.read()
        state['tasks']['CP6:card-1'] = dict(state['tasks'][self.task_key], task='card-1',
                                             status='deferred', seat_released=True)
        self.manager.write(state)
        self.blocked()

    def test_corruption_incremental_extra_ref_wrong_head_or_branch(self):
        inventory.git(self.seat, 'branch', 'other', self.head)
        for refs in [(self.branch, '^' + self.base), (self.branch, 'other'), ('other',)]:
            with self.subTest(refs=refs):
                self.make_bundle(*refs)
                self.blocked()
        self.make_bundle(self.branch)
        data = self.bundle.read_bytes()
        self.bundle.write_bytes(data.replace(self.head.encode(), self.base.encode(), 1))
        self.blocked()
        self.bundle.write_bytes(data[:-20])
        self.blocked()
        self.assertEqual(inventory.git(self.seat, 'rev-parse', 'HEAD'), self.head)

    def test_path_inside_worktree_hardlink_and_existing_cold_are_rejected(self):
        inside = Path(self.manager.git.roots['CP6']) / 'archive.bundle'
        inside.write_bytes(self.bundle.read_bytes())
        self.blocked(approval=self.approve(bundle=str(inside)))
        self.blocked(approval=self.approve(bundle='relative.bundle'))
        alias = self.root / 'alias.bundle'
        os.link(self.bundle, alias)
        self.blocked()
        self.bundle = self.root / 'another' / 'new.bundle'
        self.bundle.parent.mkdir()
        self.make_bundle(self.branch)
        marker = self.put(self.bundle.parent, 'cold.git/keep.txt', '原件')
        self.blocked()
        self.assertEqual(marker.read_text(encoding='utf-8'), '原件')

    def test_workspace_process_dependency_and_open_pr(self):
        for name in ('scratch.txt', 'src/App/obj/local.log', self.web_manifest):
            with self.subTest(name=name):
                file = self.seat / name
                original = file.read_bytes() if file.exists() else None
                self.put(self.seat, name, '不可丢弃')
                self.blocked()
                self.assertEqual(file.read_text(encoding='utf-8'), '不可丢弃')
                if original is None:
                    file.rename(self.root / file.name)
                else:
                    file.write_bytes(original)
        with patch.object(manage.GitBackend, 'workspace_processes', return_value=[123]):
            self.blocked()
        self.prs.return_value = [dict(number=2, state='OPEN', headRefName=self.branch, baseRefName='main')]
        self.blocked()
        self.prs.return_value = []
        with patch.object(manage.GitBackend, 'dependent_branches', return_value=['consumer']):
            self.blocked()
        state = self.manager.read()
        state['tasks']['CP6:OTHER'] = dict(task='OTHER', slot='DEV-3', status='active', dependencies=[self.task_key])
        self.manager.write(state)
        self.blocked()
        self.assertFalse(self.cold.exists())

    def test_pinned_remote_ancestor_and_closed_pr_are_preserved(self):
        inventory.git(self.origin, 'update-ref', 'refs/heads/' + self.branch, self.base)
        self.blocked()
        state = self.manager.read()
        state['tasks'][self.task_key].update(pr=7, hours=11, budget=23)
        self.manager.write(state)
        self.blocked(approval=self.approve(remote_head=self.base))
        row = dict(number=7, headRefName=self.branch, headRefOid=self.base, baseRefName='main', state='CLOSED')
        self.prs.side_effect = lambda repo, *args: [] if 'open' in args else [row]
        result = self.call(approval=self.approve(remote_head=self.base))
        self.assertEqual(result['proof']['remote_head'], self.base)
        self.assertEqual((result['pr'], result['hours'], result['budget'], result['owner']), (7, 11, 23, 'OWNER'))

    def test_variant_and_branch_drift_never_overwrite(self):
        with patch.object(manage.GitBackend, 'tips', return_value=({self.branch: self.head},
                {'main': self.base, self.branch.upper() + '-v2': self.base})):
            self.blocked()
        self.call()
        inventory.git(self.seat, 'update-ref', 'refs/heads/' + self.branch, self.base, self.head)
        self.blocked('resume-local')
        self.assertEqual(inventory.git(self.seat, 'rev-parse', self.branch), self.base)

    def test_after_detach_drift_keeps_lease_and_rechecks_before_release(self):
        approval = self.approve()
        original = inventory.git

        def drift(path, *args, **kwargs):
            result = original(path, *args, **kwargs)
            if 'switch' in args and '--detach' in args:
                original(self.origin, 'update-ref', 'refs/heads/' + self.branch, self.base)
            return result

        with patch.object(inventory, 'git', side_effect=drift), self.assertRaises((manage.Refusal, ValueError)):
            self.call(approval=approval)
        self.assertEqual(self.manager.read()['slots']['DEV-4']['task'], self.task_key)
        self.assertIs(self.record()['seat_released'], False)
        self.assertTrue(self.bundle.exists())
        with self.assertRaises(manage.Refusal):
            self.manager.resume('CP6', 'CARD-1', 'OWNER', self.head, '普通续接')
        self.blocked(approval=approval)

    def test_interruption_after_switch_never_replays_checkout(self):
        self.call()
        approval = self.approve('resume-local')
        original = inventory.git

        def interrupt(path, *args, **kwargs):
            result = original(path, *args, **kwargs)
            if 'switch' in args:
                raise InterruptedError('模拟检出后中断')
            return result

        with patch.object(inventory, 'git', side_effect=interrupt):
            with self.assertRaises(InterruptedError):
                self.call('resume-local', approval)
            self.assertEqual(self.manager.read()['slots']['DEV-4']['task'], self.task_key)
            with self.assertRaises(manage.Refusal):
                self.defer(self.manager, self.head)
            self.assertEqual(self.call('resume-local', approval)['status'], 'active')

    def test_interruption_before_switch_requires_same_manual_operation(self):
        original = inventory.git

        def interrupt(path, *args, **kwargs):
            if 'switch' in args:
                raise InterruptedError('模拟切换前中断')
            return original(path, *args, **kwargs)

        for action, expected in [('defer-local', 'deferred'), ('resume-local', 'active')]:
            approval = self.approve(action)
            with patch.object(inventory, 'git', side_effect=interrupt), self.assertRaises(InterruptedError):
                self.call(action, approval)
            self.assertEqual(self.manager.read()['slots']['DEV-4']['task'], self.task_key)
            self.assertIs(self.record()['seat_released'], False)
            self.blocked(action, '0' * 64)
            self.assertEqual(self.call(action, approval)['status'], expected)

    def test_closed_pr_drift_during_cold_restore_refuses_detach(self):
        state = self.manager.read()
        state['tasks'][self.task_key]['pr'] = 7
        self.manager.write(state)
        row = dict(number=7, headRefName=self.branch, baseRefName='main', state='CLOSED')

        def changed(repo, *args):
            if 'open' in args:
                return []
            return [dict(row, headRefOid=self.head if self.cold.exists() else self.base)]

        self.prs.side_effect = changed
        self.blocked()
        self.assertEqual(inventory.git(self.seat, 'branch', '--show-current'), self.branch)

    def test_header_without_prerequisite_cannot_hide_missing_history(self):
        self.make_bundle(self.branch, '^' + self.base)
        version, rest = self.bundle.read_bytes().split(b'\n', 1)
        prerequisite, pack = rest.split(b'\n', 1)
        self.assertTrue(prerequisite.startswith(b'-'))
        self.bundle.write_bytes(version + b'\n' + pack)
        self.blocked()
        self.assertEqual(inventory.git(self.seat, 'rev-parse', 'HEAD'), self.head)

    def test_cold_must_be_independent_and_single_branch(self):
        self.call()
        alternates = self.put(self.cold, 'objects/info/alternates', str(self.origin / 'objects'))
        self.blocked('verify-local')
        alternates.rename(self.root / 'unused')
        inventory.git(self.cold, 'update-ref', 'refs/heads/other', self.base)
        self.blocked('verify-local')
        self.blocked('resume-local')

    def test_reject_conflicting_approval_and_noncanonical_identity(self):
        self.blocked(approval=self.approve(approved=False))
        self.blocked(approval=self.approve(head=self.head.upper()))
        self.assertFalse(self.cold.exists())

    def test_original_review_stop_cannot_be_overridden_by_approval(self):
        state = self.manager.read()
        state['tasks'][self.task_key]['review_interrupted'] = True
        self.manager.write(state)
        self.blocked()
        self.call(approval=self.approve(review_interrupted=True))
        self.blocked('resume-local')

    def test_dirty_after_backup_keeps_original_lease_and_user_file(self):
        original = manage.local_defer.local_bundle.restore

        def add_file(root, proof):
            original(root, proof)
            self.put(self.seat, 'new.txt', '切换前新增')

        with patch.object(manage.local_defer.local_bundle, 'restore', side_effect=add_file):
            self.blocked()
        self.assertEqual((self.seat / 'new.txt').read_text(encoding='utf-8'), '切换前新增')
        self.assertEqual(inventory.git(self.seat, 'branch', '--show-current'), self.branch)

    def test_lost_final_write_reply_does_not_repeat_switch(self):
        approval = self.approve()
        original = manage.Manager.write

        def lose_reply(manager, state):
            original(manager, state)
            if state['tasks'][self.task_key]['status'] == 'deferred':
                raise InterruptedError('模拟最终登记已落盘但回包丢失')

        with patch.object(manage.Manager, 'write', lose_reply), self.assertRaises(InterruptedError):
            self.call(approval=approval)
        self.assertTrue(self.record()['seat_released'])
        self.assertEqual(self.call('verify-local')['head'], self.head)
        self.blocked(approval=approval)

    def test_unrelated_remote_and_wrong_target_cannot_release(self):
        other = inventory.git(self.seat, '-c', 'user.name=Tester', '-c', 'user.email=test@example.invalid',
                              'commit-tree', self.tree, '-m', '无关历史')
        self.blocked(approval=self.approve(target_head=self.head))
        with patch.object(manage.GitBackend, 'tips', return_value=({self.branch: self.head},
                {'main': self.base, self.branch: other})):
            self.blocked(approval=self.approve(remote_head=other))

    def test_competing_seat_and_registration_change_cannot_be_overwritten(self):
        state = self.manager.read()
        state['tasks']['CP6:OTHER'] = dict(task='OTHER', slot='DEV-4', status='active', dependencies=[])
        self.manager.write(state)
        self.blocked()
        state['tasks'].pop('CP6:OTHER')
        self.manager.write(state)
        original = manage.local_defer.local_bundle.restore

        def change_registration(root, proof):
            original(root, proof)
            state['tasks'][self.task_key]['owner'] = 'OTHER'
            self.manager.write(state)

        with patch.object(manage.local_defer.local_bundle, 'restore', side_effect=change_registration), \
                self.assertRaises((manage.Refusal, ValueError)):
            self.call()
        self.assertEqual(self.record()['owner'], 'OTHER')
        self.assertEqual(inventory.git(self.seat, 'branch', '--show-current'), self.branch)

    def test_verification_rejects_damaged_proof_or_bundle(self):
        result = self.call()
        for change in (dict(publish=True), dict(ref='other'), dict(tree=self.head), dict(approval_sha256=''),
                       dict(receipt_sha256=None), dict(remote_head=self.head), dict(method='saved-remote-branch')):
            with self.subTest(change=change):
                ticket = dict(result, proof=dict(result['proof'], **change))
                self.blocked('verify-local', record=self.put(self.root, 'ticket.json', json.dumps(ticket)))
        self.bundle.write_bytes(self.bundle.read_bytes()[:-1])
        self.blocked('verify-local')
        self.blocked('resume-local')
