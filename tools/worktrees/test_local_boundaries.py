"""旧保全稿只读演练和最后一次查询期间的引用与现场变化。"""

import json
from unittest.mock import patch

import inventory
import local_bundle
import manage
from test_local_defer import LocalDeferCase, digest


class LegacyProofTests(LocalDeferCase):
    review = 'BLOCKED，未通过独立复核，不得推送、重投或合并。'

    def setUp(self):
        super().setUp()
        approval = self.approve()
        self.cold = self.bundle.with_suffix('.restore.git')
        inventory.git(self.root, 'init', '--bare', str(self.cold))
        inventory.git(self.cold, 'bundle', 'unbundle', str(self.bundle))
        inventory.git(self.cold, 'update-ref', 'refs/heads/' + self.branch, self.head)
        inventory.git(self.seat, 'switch', '--detach', self.base)
        state = self.manager.read()
        record = state['tasks'][self.task_key]
        record.update(status='deferred', outcome='deferred', seat_released=True, finished_head=self.head,
                      branch_disposition='retained-local-bundle', review=self.review,
                      proof=dict(method='local-bundle-v1', ref=self.branch, head=self.head, tree=self.tree,
                                 base=self.base, bundle=str(self.bundle), bundle_sha256=digest(self.bundle),
                                 cold=str(self.cold), remote_head=None, receipt_sha256=digest(self.receipt),
                                 approval_sha256=approval, publish=False, independently_restored=True))
        state['slots']['DEV-4']['task'] = None
        self.manager.write(state)
        self.ticket = self.put(self.root, 'record.json', json.dumps(record))

    def test_legacy_offline_verification_preserves_originals(self):
        original = local_bundle.restore

        def inspect_copy(root, proof):
            self.assertNotEqual(root, self.cold)
            self.assertFalse(root.exists())
            original(root, proof)
            self.assertEqual(inventory.git(root, 'show', self.head + ':draft.txt'), '未通过的本机稿')
            self.assertEqual(inventory.git(root, 'rev-parse', self.head + '^'), self.base)

        self.origin.rename(self.root / 'disconnected')
        expected = dict(method='local-bundle-v1', ref=self.branch, head=self.head, tree=self.tree, publish=False)
        for ticket in (None, self.ticket):
            with self.subTest(source='登记' if ticket is None else '副本'):
                if ticket:
                    (self.root / 'windows').rename(self.root / 'unavailable')
                before = {p: digest(p) for p in self.root.rglob('*') if p.is_file()}
                with patch.object(local_bundle, 'restore', side_effect=inspect_copy) as restore:
                    try:
                        result = self.call('verify-local', record=ticket)
                    except ValueError as error:
                        self.fail(f'旧稿只读核验被拒绝，{error}')
                    self.assertEqual(result, expected)
                    restore.assert_called_once()
                self.assertEqual({p: digest(p) for p in self.root.rglob('*') if p.is_file()}, before)

    def test_legacy_verification_requires_exact_record_and_intact_package(self):
        record = self.record()
        proof = record['proof']
        for change in (dict(review=self.review + ' '), dict(review=self.review[:-1]), dict(review='BLOCKED，已通过'),
                       dict(local_resume_eligible=True), dict(local_resume_eligible=False),
                       dict(proof=dict(proof, independently_restored=1)), dict(proof=dict(proof, publish=True)),
                       dict(proof=dict(proof, approval_sha256='')), dict(proof=dict(proof, tree=self.head))):
            with self.subTest(change=change):
                self.put(self.root, 'record.json', json.dumps(dict(record, **change)))
                self.blocked('verify-local', record=self.ticket)
        for field in ('independently_restored', 'remote_head', 'approval_sha256', 'receipt_sha256', 'publish'):
            with self.subTest(missing=field):
                incomplete = proof.copy()
                del incomplete[field]
                self.put(self.root, 'record.json', json.dumps(dict(record, proof=incomplete)))
                self.blocked('verify-local', record=self.ticket)
        other = self.bundle.with_name('different.bundle')
        other.write_bytes(self.bundle.read_bytes())
        self.put(self.root, 'record.json', json.dumps(dict(record, proof=dict(proof, bundle=str(other)))))
        self.blocked('verify-local', record=self.ticket)
        self.bundle.write_bytes(self.bundle.read_bytes()[:-1])
        self.blocked('verify-local')
        proof['bundle_sha256'] = digest(self.bundle)
        self.put(self.root, 'record.json', json.dumps(record))
        self.blocked('verify-local', record=self.ticket)

    def test_legacy_verification_grants_no_resume_or_transfer(self):
        before = self.manager.path.read_bytes()
        self.blocked('resume-local', self.approve('resume-local', approved=False))
        self.blocked('resume-local', self.approve('resume-local'))
        for slot in (None, 'DEV-3'):
            with self.assertRaisesRegex(manage.Refusal, '^DISPOSITION:'):
                self.manager.resume('CP6', 'CARD-1', 'OWNER', self.head, '普通续接', to_slot=slot)
        with self.assertRaisesRegex(manage.Refusal, '^DISPOSITION:'):
            self.manager.handoff('CP6', 'CARD-1', 'OWNER', self.head, 'DEV-3')
        with self.assertRaisesRegex(manage.Refusal, '^EXISTING_TASK:'):
            self.start(self.manager, task='card-1', slot='DEV-4')
        self.assertEqual(self.manager.path.read_bytes(), before)
        self.assertEqual(inventory.git(self.seat, 'branch', '--show-current'), '')


class FinalRefsTests(LocalDeferCase):
    def check_late_change(self, change, *, pinned=False, resuming=False, local_ref=None,
                          during_wait=None, refusal='发生变化|变体分支|模拟远端失联'):
        if pinned:
            inventory.git(self.origin, 'update-ref', 'refs/heads/' + self.branch, self.base)
        if resuming:
            self.call()
        action = 'resume-local' if resuming else 'defer-local'
        approval = self.approve(action, remote_head=self.base if pinned else None)
        originals = digest(self.bundle), digest(self.receipt)
        tips = manage.GitBackend.tips
        queried = False

        def github(repo, *args):
            nonlocal queried
            if '--head' in args and bool(inventory.git(self.seat, 'branch', '--show-current')) == resuming:
                queried = True
            return []

        def changed(backend, repo):
            nonlocal originals
            local, remote = tips(backend, repo)
            if queried:
                if change is None:
                    raise RuntimeError('模拟远端失联')
                if during_wait:
                    during_wait()
                    originals = digest(self.bundle), digest(self.receipt)
                if local_ref:
                    # tips 先取得本地快照，等待远端返回时本地引用仍可能改变。
                    inventory.git(self.seat, 'update-ref', 'refs/heads/' + local_ref, self.base)
                remote.update(change)
            return local, remote

        self.prs.side_effect = github
        with patch.object(manage.GitBackend, 'tips', changed), self.assertRaisesRegex(
                (ValueError, RuntimeError), refusal):
            self.call(action, approval)
        self.assertTrue(queried)
        record = self.record()
        self.assertEqual(record['status'], 'resuming' if resuming else 'closing')
        self.assertEqual(record['local_pending']['approval_sha256'], approval)
        self.assertIs(record['seat_released'], False)
        self.assertEqual(self.manager.read()['slots']['DEV-4']['task'], self.task_key)
        if local_ref:
            self.assertEqual(inventory.git(self.seat, 'rev-parse', local_ref), self.base)
        if local_ref != self.branch:
            self.assertEqual(inventory.git(self.seat, 'rev-parse', self.branch), self.head)
        self.assertEqual(inventory.git(self.seat, 'rev-parse', 'HEAD'), self.head if resuming else self.base)
        self.assertEqual((digest(self.bundle), digest(self.receipt)), originals)
        self.assertEqual(inventory.git(self.cold, 'show', self.head + ':draft.txt'), '未通过的本机稿')
        return approval

    def test_remote_appears_during_final_pr_query(self):
        self.check_late_change({self.branch: self.base})

    def test_pinned_remote_moves_during_final_pr_query(self):
        self.check_late_change({self.branch: self.head}, pinned=True)

    def test_target_moves_during_final_pr_query(self):
        self.check_late_change({'main': self.head})

    def test_local_branch_moves_while_waiting_for_remote(self):
        self.check_late_change({}, local_ref=self.branch)

    def test_local_variant_appears_while_waiting_for_remote(self):
        self.check_late_change({}, local_ref=self.branch.upper() + '-v2')

    def test_bundle_changes_while_waiting_for_remote(self):
        self.check_late_change({}, during_wait=lambda: self.bundle.write_bytes(b'changed'),
                               refusal='单分支包摘要不符')
        self.assertEqual(self.bundle.read_bytes(), b'changed')

    def test_untracked_file_appears_while_waiting_for_remote(self):
        self.check_late_change({}, during_wait=lambda: self.put(self.seat, 'late.txt', '尚未保存'),
                               refusal='^LOCAL_FILES:.*late.txt')
        self.assertEqual((self.seat / 'late.txt').read_text(encoding='utf-8'), '尚未保存')

    def test_original_approval_changes_during_final_resume_query(self):
        def change_original():
            signature = self.record()['proof']['approval_sha256']
            self.put(self.manager.path.parent, f'local-approvals/{signature}.json', '{}')

        self.check_late_change({}, resuming=True, during_wait=change_original, refusal='批准文件摘要不符')

    def test_receipt_changes_while_waiting_for_remote(self):
        self.check_late_change({}, during_wait=lambda: self.receipt.write_bytes(b'changed'),
                               refusal='回执不符')
        self.assertEqual(self.receipt.read_bytes(), b'changed')

    def test_cold_ref_changes_while_waiting_for_remote(self):
        def add_ref():
            inventory.git(self.cold, 'update-ref', 'refs/heads/other', self.base)

        self.check_late_change({}, during_wait=add_ref, refusal='裸库分支、提交或树不符')
        self.assertEqual(inventory.git(self.cold, 'rev-parse', 'other'), self.base)

    def test_process_starts_during_final_resume_query(self):
        with patch.object(manage.GitBackend, 'workspace_processes', return_value=[]) as processes:
            self.check_late_change({}, resuming=True, during_wait=lambda: processes.return_value.append(123),
                                   refusal='^PROCESSES:')

    def test_variant_appears_during_final_resume_query(self):
        approval = self.check_late_change({self.branch.upper() + '-v2': self.base}, resuming=True)
        self.assertEqual(self.call('resume-local', approval)['status'], 'active')

    def test_lost_remote_retains_lease_until_manual_recheck(self):
        approval = self.check_late_change(None)
        self.blocked(approval=self.approve(approved=False))
        self.assertEqual(self.call(approval=approval)['status'], 'deferred')

    def change_at_package_check(self, path, ref, value):
        original = local_bundle.check_package

        def change(proof):
            package = original(proof)
            if not inventory.git(self.seat, 'branch', '--show-current'):
                inventory.git(path, 'update-ref', ref, value)
            return package

        approval = self.approve()
        with patch.object(local_bundle, 'check_package', side_effect=change), self.assertRaises(ValueError):
            self.call(approval=approval)
        self.assertEqual(inventory.git(path, 'rev-parse', ref), value)
        self.assertEqual(self.record()['local_pending']['approval_sha256'], approval)
        self.assertIs(self.record()['seat_released'], False)
        self.assertEqual(self.manager.read()['slots']['DEV-4']['task'], self.task_key)
        self.blocked(approval=approval)

    def test_saved_target_moves_during_final_package_check(self):
        self.change_at_package_check(self.seat, 'refs/remotes/origin/main', self.head)

    def test_remote_variant_appears_during_final_package_check(self):
        self.change_at_package_check(self.origin, 'refs/heads/' + self.branch + '-v2', self.base)
