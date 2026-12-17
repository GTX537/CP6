"""使用合成 CIM 快照验证 Windows 进程门禁，不查询宿主进程。"""

import io
import json
from contextlib import redirect_stderr
from pathlib import Path
import subprocess
import tempfile
import unittest
from unittest.mock import patch

import inventory
import manage


ROOT = 'D:/临时席位/dev-2'


def process(command, name='git.exe', *, pid=42, parent=17, exe=None):
    return dict(ProcessId=pid, ParentProcessId=parent, Name=name,
                CommandLine=command, ExecutablePath=exe)


class WindowsProcessTests(unittest.TestCase):
    def setUp(self):
        self.backend = manage.GitBackend(dict(primary_checkouts=[]))
        self.notes = io.StringIO()

    def scan(self, *rows, root=ROOT):
        snapshot = json.dumps(rows, ensure_ascii=False)
        with patch.object(manage.sys, 'platform', 'win32'), patch.object(manage.os, 'name', 'nt'), \
                patch.object(manage.os, 'getpid', return_value=123), redirect_stderr(self.notes), \
                patch.object(subprocess, 'run', return_value=subprocess.CompletedProcess([], 0, snapshot)):
            return self.backend.workspace_processes(root)

    def assert_paths(self, command, expected, *, root='D:/Work Trees/dev-2', name='git.exe'):
        row = process(command, name)
        managed = self.scan(row, root=root)
        refs, mentions = inventory.windows_process_scan.matches(root, [row])
        self.assertEqual((len(managed), len(refs), len(mentions)), (expected, expected, 0))
        self.assertNotIn('command_line', str(refs))

    def test_quoted_parent(self):
        self.assert_paths('git -C "D:/Work Trees"/dev-2 status', 1)

    def test_quoted_segment(self):
        self.assert_paths(r'git -C D:/"Work Trees"\DEV-2 status', 1)

    def test_joined_slashes(self):
        self.assert_paths('git -C "D:/Work Trees//dev-2" status', 1)

    def test_dot_segment(self):
        self.assert_paths('git -C "D:/Work Trees/./dev-2" status', 1)

    def test_whole_quoted(self):
        self.assert_paths('git -C "D:/Work Trees/dev-2" status', 1)

    def test_normalized_siblings(self):
        for sibling in ('dev-2-old', 'dev-20'):
            for path in ('"D:/Work Trees"/{}', 'D:/"Work Trees"\\{}', '"D:/Work Trees//{}"',
                         '"D:/Work Trees/./{}"', '"D:/Work Trees/{}"'):
                with self.subTest(path=path, sibling=sibling):
                    self.assert_paths(f'git -C {path.format(sibling)} status', 0)

    def test_quoted_root_with_joined_sibling_suffix(self):
        for suffix in ('-old', '0'):
            with self.subTest(suffix=suffix):
                self.assert_paths(f'git -C "D:/Work Trees/dev-2"{suffix} status', 0)

    def test_separate_and_attached_work_paths(self):
        for option in ('-C', '--cwd', '-D', '--project', '--prefix'):
            for separator in (' ', '='):
                with self.subTest(option=option, separator=separator):
                    self.assert_paths(f'tool {option}{separator}"D:/Work Trees/./DEV-2/src"', 1, name='tool.exe')

    def test_positional_project_and_separate_arguments(self):
        self.assert_paths(r'dotnet test D:/"Work Trees"\./dev-2\项目.csproj', 1, name='dotnet.exe')
        self.assert_paths('git -C "D:/Work Trees" "/dev-2" status', 0)
        self.assert_paths('git -C "D:/Work Trees/./dev-2-old" "../dev-2"', 0)

    def test_work_argument_beats_literal_mention(self):
        command = f'bash -lc "echo {ROOT} && git -C D:/临时席位/./dev-2 status"'
        self.assert_paths(command, 1, root=ROOT, name='bash.exe')
        self.assertEqual(self.notes.getvalue(), '')

    def test_normalized_script_path_with_unverified_statement(self):
        command = 'bash -lc "echo D:/临时席位/./dev-2 && other | sh"'
        self.assert_paths(command, 1, root=ROOT, name='bash.exe')

    def test_windows_escaped_quotes_and_trailing_slashes(self):
        program = r'"C:\Program Files\Git\git.exe"'
        self.assert_paths(program + r' -C "D:/Work Trees/./dev-2\\" status', 1)
        self.assert_paths(program + r' -C "D:/Work Trees/./dev-2\"-old" status', 0)

    def test_sibling_suffix_is_not_a_path_boundary(self):
        for suffix in ('-old', 'x', '_2', '.bak', '旧'):
            with self.subTest(suffix=suffix):
                self.assertEqual(self.scan(process(f'git -C {ROOT}{suffix} status',
                                                   exe=f'{ROOT}{suffix}/git.exe')), [])

    def test_root_and_argument_boundaries(self):
        for end in ('', ' status', '"', "'", ';next', ',other', '&&exit', '|more', ')', '/src', '\\src'):
            with self.subTest(end=end):
                self.assertEqual(len(self.scan(process(f'git -C {ROOT}{end}'))), 1)

    def test_mixed_slashes_and_case_in_project(self):
        rows = self.scan(process(r'dotnet test "d:\临时席位/DEV-2\项目.csproj"', 'dotnet.exe'))
        self.assertEqual(len(rows), 1)
        self.assertIn('命令行', rows[0].get('reason', ''))

    def test_executable_wins_even_without_arguments_or_with_literal_output(self):
        for command in (None, f'bash -lc "echo {ROOT}"'):
            with self.subTest(command=command):
                rows = self.scan(process(command, 'bash.exe', exe=f'{ROOT}/bin/bash.exe'))
                self.assertEqual(len(rows), 1)
                self.assertIn('可执行文件', rows[0].get('reason', ''))
        self.assertEqual(self.notes.getvalue(), '')

    def test_working_paths_and_ambiguous_mentions_block(self):
        for name, args in (
            ('git', f'-C "{ROOT}" status'), ('postgres', f'-D {ROOT}/data'),
            ('dotnet', f'test {ROOT}/x.csproj'), ('MSBuild', f'{ROOT}/x.sln'),
            ('testhost', f'--source {ROOT}/x.dll'), ('node', f'--cwd={ROOT}'),
            ('codex', f'exec -C {ROOT}'), ('unknown', f'--note "提到 {ROOT}"'),
            ('bash', f'-lc "git -C {ROOT} status && manage.ps1 start"'),
        ):
            with self.subTest(name=name):
                self.assertEqual(len(self.scan(process(f'{name} {args}', name + '.exe'))), 1)

    def test_cmd_cd_then_build_is_not_just_text(self):
        rows = self.scan(process(f'cmd /c "cd /d {ROOT} && dotnet build"', 'cmd.exe'))
        self.assertEqual(len(rows), 1)
        self.assertEqual(rows[0].get('parent_pid'), 17)

    def test_bash_literal_with_other_checkout_reports_why(self):
        for script in (f"echo '复核记录 {ROOT}' && git -C D:/other status",
                       f"printf '%s\\n' '提及 {ROOT}'", f'echo {ROOT}'):
            with self.subTest(script=script):
                self.assertEqual(self.scan(process(f'bash -lc "{script}"', 'bash.exe')), [])
        self.assertIn('仅文本提及', self.notes.getvalue())
        self.assertIn('42', self.notes.getvalue())

    def test_shell_evaluation_and_second_use_still_block(self):
        for script in (f'echo {ROOT} && cd {ROOT}', f'echo $(git -C {ROOT} status)',
                       f'echo x > {ROOT}/out', f'echo cd {ROOT} | bash',
                       f'echo {ROOT}; node --cwd={ROOT}', f"echo 'x; cd {ROOT}",
                       f'echo {ROOT}/*', f'echo {ROOT}\ncd {ROOT}'):
            with self.subTest(script=script):
                self.assertEqual(len(self.scan(process(f'bash -lc "{script}"', 'bash.exe'))), 1)
        self.assertEqual(len(self.scan(process(f'bash -lc "echo {ROOT}"', 'codex.exe'))), 1)

    def test_ancestors_excluded_but_sibling_remains(self):
        command = f'bash -lc "git -C {ROOT} status && manage.ps1 start"'
        rows = self.scan(*(process(command, 'bash.exe', pid=pid, parent=parent)
                           for pid, parent in ((123, 8), (8, 6), (6, 0), (9, 8))))
        self.assertEqual([row['pid'] for row in rows], [9])

    def test_powershell_uses_utf8_before_cim_and_accepts_single_object(self):
        command = f'dotnet test {ROOT}/中文项目.csproj'
        data = json.dumps(process(command, 'dotnet.exe'), ensure_ascii=False)

        def powershell(args, **options):
            script = args[-1]
            prefix = script.split('Get-CimInstance')[0].replace(' ', '').lower()
            self.assertIn('[console]::outputencoding=[text.utf8encoding]::new($false)', prefix)
            self.assertIn('ParentProcessId', script)
            return subprocess.CompletedProcess(args, 0, data.encode('utf-8').decode(options['encoding']))

        with patch.object(manage.sys, 'platform', 'win32'), patch.object(manage.os, 'name', 'nt'), \
                patch.object(subprocess, 'run', side_effect=powershell):
            self.assertEqual(inventory.processes(), ([process(command, 'dotnet.exe')], None))
            rows = self.backend.workspace_processes(ROOT)
            self.assertEqual(rows[0].get('command_line'), command)

    def test_scan_failure_is_not_an_empty_table(self):
        incomplete = dict(ProcessId=42, ParentProcessId=17, Name='git.exe')
        for code, output in ((1, ''), (0, ''), (0, '[]'), (0, 'bad json'), (0, '[{}]'),
                             (0, json.dumps(incomplete))):
            with self.subTest(code=code, output=output), patch.object(manage.sys, 'platform', 'win32'), \
                    patch.object(manage.os, 'name', 'nt'), \
                    patch.object(subprocess, 'run', return_value=subprocess.CompletedProcess([], code, output)), \
                    self.assertRaisesRegex(manage.Refusal, '^PROCESS_SCAN:'):
                self.backend.workspace_processes(ROOT)

    def test_processes_refusal_preserves_useful_quoted_arguments(self):
        root = 'D:/临时 席位/dev-2'
        command = f'"C:/Program Files/dotnet/dotnet.exe" test "{root}/中文项目.csproj" --token fixture'
        rows = self.scan(process(command, 'dotnet.exe'), root=root)
        seat = dict(kind='development', path=root, repository='CP6')
        workspace = dict(repository='CP6', dirty=[], local_files=[], processes=rows)
        policy = dict(slots=[], current_platform='windows', active_platforms={})
        with tempfile.TemporaryDirectory() as temp, patch.object(self.backend, 'workspace', return_value=workspace):
            manager = manage.Manager(policy, Path(temp) / 'state.json', self.backend)
            with self.assertRaisesRegex(manage.Refusal, '^PROCESSES:') as refusal:
                manager.clean(seat)
        message = str(refusal.exception)
        for evidence in ("'pid': 42", "'parent_pid': 17", 'dotnet.exe', '命令行', 'test', '中文项目.csproj',
                         '<redacted>'):
            self.assertIn(evidence, message)
        self.assertNotIn('fixture', message)

    def test_quoted_cwd_and_real_truncation(self):
        root = 'D:/临时 席位/dev-2'
        command = f'node --cwd="{root}"'
        self.assertEqual(self.scan(process(command, 'node.exe'), root=root)[0]['command_line'], command)
        command = f'dotnet test {ROOT}/' + '项' * 180 + '.csproj'
        self.assertEqual(self.scan(process(command, 'dotnet.exe'))[0]['command_line'], command[:160])

    def test_diagnostic_is_bounded_and_masks_before_truncating(self):
        for argument in ('password="fixture value"', '--ToKen "fixture value"', 'MY_VAR=fixture',
                         '$env:fixture', '%fixture%', 'https://user:fixture@example.test',
                         '--api-key fixture', 'Authorization: Bearer fixture', '--secret ' + 'fixture' * 40):
            with self.subTest(kind=argument.split('fixture')[0]):
                rows = self.scan(process(f'git -C {ROOT} status {argument}'))
                self.assertNotIn('fixture', str(rows) + self.notes.getvalue())
                self.assertIn('<redacted>', rows[0].get('command_line', ''))
        rows = self.scan(process(f'git -C {ROOT} status ' + 'x' * 300))
        self.assertLessEqual(len(rows[0]['command_line']), 160)
        self.assertTrue(rows[0]['command_line'].startswith('git -C '))

    def test_inventory_shares_matcher_and_keeps_text_out_of_process_refs(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder).as_posix()
            record = dict(path=folder, common_dir=folder, repository='CP6', is_primary=False)
            rows = [process(f'git -C {root}-old status'),
                    process(f'bash -lc "echo {root}"', 'bash.exe', pid=43),
                    process(f'node --cwd {root}', 'node.exe', pid=44)]
            with patch.object(inventory, 'git', side_effect=RuntimeError('模拟无远端')):
                report = inventory.inspect(record, set(), {}, rows, set())
            self.assertEqual([row['pid'] for row in report['process_refs']], [44])
            self.assertIn('仅文本提及', report['process_mentions'][0]['reason'])
            self.assertNotIn('command_line', str(report))


if __name__ == '__main__':
    unittest.main()
