"""核对本机保全原件和恢复批准的来源。"""

import json
import os
from pathlib import Path
from unittest.mock import patch

import inventory
import manage
from test_local_defer import LocalDeferCase, digest


class LocalProofTests(LocalDeferCase):
    def test_approval_paths_compare_by_value_without_weakening_digest(self):
        approval = self.approve(bundle=self.bundle.as_posix(), receipt=self.receipt.as_posix(),
                                bundle_sha256=digest(self.bundle).upper())
        self.call(approval=approval.upper())
        other = self.put(self.root, 'copy.md', self.receipt.read_text(encoding='utf-8'))
        self.blocked('resume-local', self.approve('resume-local', receipt=str(other)))
        self.assertEqual(self.call('resume-local')['status'], 'active')

    def test_cold_reference_must_not_share_a_file_with_another_repository(self):
        self.call()
        os.link(self.cold / 'refs' / 'heads' / self.branch, self.root / 'shared-ref')
        self.blocked('verify-local')
        self.blocked('resume-local')

    def test_old_approval_cannot_omit_an_explicitly_absent_remote(self):
        approval = self.approve()
        self.call(approval=approval)
        folder = self.manager.path.parent / 'local-approvals'
        data = json.loads((folder / (approval + '.json')).read_text(encoding='utf-8'))
        del data['remote_head']
        incomplete = self.put(self.root, 'incomplete.json', json.dumps(data))
        signature = digest(incomplete)
        incomplete.rename(folder / (signature + '.json'))
        state = self.manager.read()
        state['tasks'][self.task_key]['proof']['approval_sha256'] = signature
        self.manager.write(state)
        self.blocked('resume-local')

    def test_final_pr_check_cannot_hide_a_changed_bundle(self):
        original = manage.GitBackend.prs

        def concurrent_change(backend, *args, **kwargs):
            rows = original(backend, *args, **kwargs)
            if not inventory.git(self.seat, 'branch', '--show-current'):
                self.bundle.write_bytes(b'changed')
            return rows

        with patch.object(manage.GitBackend, 'prs', concurrent_change), self.assertRaises(ValueError):
            self.call()
        self.assertEqual(self.bundle.read_bytes(), b'changed')
        self.assertIs(self.record()['seat_released'], False)
        self.assertEqual(self.manager.read()['slots']['DEV-4']['task'], self.task_key)

    def test_unrelated_cold_directory_is_rejected_before_traversal(self):
        result = self.call()
        unrelated = self.root / 'unrelated'
        unrelated.mkdir()
        result['proof']['cold'] = str(unrelated)
        ticket = self.put(self.root, 'ticket.json', json.dumps(result))
        with patch.object(Path, 'iterdir', side_effect=AssertionError('不得遍历无关目录')):
            self.blocked('verify-local', record=ticket)
