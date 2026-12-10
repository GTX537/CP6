"""验证只读盘点的主机选择、进程引用和目录保护。"""
import io
import json
import ntpath
import os
import sys
import tempfile
import unittest
from pathlib import Path
from types import SimpleNamespace
from unittest.mock import patch

import inventory
import process_scan
import registry

class InventorySafety(unittest.TestCase):
    def test_exact_repository_allowlist(self):
        for url in ['https://github.com/GTX537/CP6.git','git@github.com:GTX537/CP6.CRM.git','ssh://git@github.com/GTX537/CP6.Platform.git']:
            self.assertIsNotNone(inventory.repository(url))
        for url in ['https://github.com/Other/CP6.git','https://github.com.evil/GTX537/CP6.git','https://github.com/GTX537/CP6.CloudPackages.git','https://github.com/GTX537/CP6.git/extra']:
            self.assertIsNone(inventory.repository(url))

    def test_nested_checkout_not_double_counted_and_scan_leaves_files(self):
        with tempfile.TemporaryDirectory() as folder:
            root=Path(folder);(root/'file.txt').write_bytes(b'abc');child=root/'child';child.mkdir();(child/'file.txt').write_bytes(b'12345')
            result=inventory.size_scan(root,{inventory.norm(root),inventory.norm(child)})
            self.assertEqual(result['logical_bytes'],3)
            self.assertEqual(len(result['nested_roots']),1)
            self.assertEqual((child/'file.txt').read_bytes(),b'12345')

    def test_missing_directory_reports_error_instead_of_safe_empty(self):
        with tempfile.TemporaryDirectory() as folder:
            result=inventory.size_scan(Path(folder)/'absent',set())
            self.assertTrue(result['scan_errors'])
            self.assertEqual(result['logical_bytes'],0)

    def test_windows_extended_path_has_same_identity(self):
        if inventory.os.name=='nt':
            self.assertEqual(inventory.norm('D:/CP6-worktrees/example'),inventory.norm('\\\\?\\D:\\CP6-worktrees\\example'))

    @unittest.skipIf(os.name == 'nt', 'POSIX 路径区分大小写')
    def test_posix_norm_preserves_case_and_literal_backslash(self):
        self.assertNotEqual(inventory.norm('/tmp/DEV-1'), inventory.norm('/tmp/dev-1'))
        self.assertEqual(inventory.norm('/tmp/DEV-1\\extra'), '/tmp/DEV-1\\extra')

    def test_inventory_defaults_follow_selected_host(self):
        for host in ('cp6dev', 'windows-dev'):
            with self.subTest(host=host), patch.dict(os.environ, {'CP6_HOST': host}, clear=True), \
                 patch.object(sys, 'argv', ['inventory.py']), patch('sys.stdout', new_callable=io.StringIO) as output, \
                 patch.object(inventory, 'discover', return_value=([], {}, [])) as discover, \
                 patch.object(inventory, 'unregistered_candidates', return_value=[]) as candidates, \
                 patch.object(process_scan, 'processes', return_value=process_scan.Scan([], [])) as scan:
                inventory.main()
                policy = registry.load(registry.default_path())
                discover.assert_called_once_with([p['path'] for p in policy['primary_checkouts']],
                                                 policy['scan_containers'])
                candidates.assert_called_once_with(policy['scan_containers'], [])
                report = json.loads(output.getvalue())
                self.assertEqual(report['host'], host)
                self.assertIsNone(report['process_query_error'])
                scan.assert_called_once_with(units_directory=None, seat_ids={s['id'] for s in policy['slots']},
                                             include_windows_ancestors=True)
                self.assertEqual(set(report['volumes']),
                                 {path for path in policy['capacity']['min_free_gib'] if Path(path).exists()})

    def test_windows_cim_keeps_case_insensitive_reference_matching(self):
        process = dict(ProcessId=89, ParentProcessId=1, Name='tool',
                       CommandLine=r'tool --path=\TMP\DEV-1\file', ExecutablePath=r'\bin\tool')
        result = SimpleNamespace(returncode=0, stdout=json.dumps(process))
        with patch.object(process_scan.subprocess, 'run', return_value=result) as command, \
             patch.object(process_scan.os, 'getpid', return_value=90), patch.object(process_scan.os, 'name', 'nt'):
            rows = process_scan.processes().rows
            path = '/tmp/dev-1'
            if sys.platform == 'win32':
                path = os.path.abspath(path)
                rows[0]['CommandLine'] = f'tool --path={path.upper()}'
            self.assertEqual(process_scan.references(path, rows), [{'pid': 89, 'name': 'tool'}])
        self.assertIn('Get-CimInstance Win32_Process', command.call_args.args[0][-1])

    def test_windows_inventory_keeps_cim_caller_and_ancestors(self):
        seat = 'D:/CP6-worktrees/dev-1'
        rows = [dict(ProcessId=pid, ParentProcessId=parent, Name='fixture', CommandLine=cmd, ExecutablePath=exe)
                for pid, parent, cmd, exe in (
                    (40, 20, seat, ''), (20, 10, seat, ''), (10, 0, seat, ''),
                    (42, 10, r'D:\CP6-WORKTREES\DEV-10', ''), (43, 20, None, None),
                    (44, 20, '', r'd:\cp6-worktrees\dev-1\bin\tool.exe'),
                )]
        fake_os = SimpleNamespace(name='nt', path=ntpath, getpid=lambda: 40)
        response = SimpleNamespace(returncode=0, stdout=json.dumps(rows))
        with patch.object(process_scan, 'os', fake_os), patch.object(process_scan.subprocess, 'run', return_value=response):
            lifecycle = process_scan.processes()
            inventory_scan = process_scan.processes(include_windows_ancestors=True)
            self.assertEqual([p['pid'] for p in process_scan.references(seat, lifecycle.rows)], [42, 44])
            self.assertEqual([p['pid'] for p in process_scan.references(seat, inventory_scan.rows)], [40, 20, 10, 42, 44])

    def test_unregistered_source_copy_is_reported_without_assuming_ownership(self):
        with tempfile.TemporaryDirectory() as folder:
            root=Path(folder);copy=root/'old-copy';copy.mkdir();source=copy/'source.cs';source.write_bytes(b'original')
            registered=root/'retained';registered.mkdir();(registered/'file').write_bytes(b'kept')
            nested=root/'other-project'/'repo';nested.mkdir(parents=True);(nested/'.git').mkdir()
            rows=inventory.unregistered_candidates([root],[{'path':str(registered)}])
            self.assertEqual(len(rows),1)
            self.assertEqual(rows[0]['path'],str(copy))
            self.assertIsNone(rows[0]['repository'])
            self.assertEqual(rows[0]['logical_bytes'],8)
            self.assertEqual(source.read_bytes(),b'original')

if __name__=='__main__':unittest.main()
