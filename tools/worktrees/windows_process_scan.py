"""Windows 席位进程快照、路径匹配及脱敏诊断。"""

import json
import ntpath
import os
import re
import subprocess


def query():
    script = (
        '[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false);'
        "$ErrorActionPreference='Stop';"
        'Get-CimInstance Win32_Process | '
        'Select-Object ProcessId,ParentProcessId,Name,CommandLine,ExecutablePath | ConvertTo-Json -Compress'
    )
    result = subprocess.run(['powershell', '-NoProfile', '-NonInteractive', '-Command', script],
                            capture_output=True, text=True, encoding='utf-8', timeout=60, check=True)
    rows = json.loads(result.stdout)
    if isinstance(rows, dict):
        rows = [rows]
    if not isinstance(rows, list) or not rows or not all(
        isinstance(row, dict) and type(row.get('ProcessId')) is int and type(row.get('ParentProcessId')) is int
        and isinstance(row.get('Name'), str)
        and all(field in row and (row[field] is None or isinstance(row[field], str))
                for field in ('CommandLine', 'ExecutablePath'))
        for row in rows
    ):
        raise ValueError('Windows 进程快照格式不完整')
    return rows


def _ancestors(rows):
    parents = {row['ProcessId']: row['ParentProcessId'] for row in rows}
    current = os.getpid()
    excluded = set()
    while current not in excluded:
        excluded.add(current)
        if current not in parents:
            break
        current = parents[current]
    return excluded


def _key(value):
    return (value or '').replace('\\', '/').casefold()


def _literal_output(name, command, path):
    # 只识别完整的简单脚本。不能把任意引号、包装进程或第一个 echo 当成整行豁免。
    if name.casefold() not in {'bash.exe', 'sh.exe'}:
        return False
    wrapper = re.fullmatch(r'("[^"]+"|[^\s"]+)[ \t]+-l?c[ \t]+"([^"\r\n]+)"', command)
    if not wrapper:
        return False
    shell, script = wrapper.groups()
    if ntpath.basename(shell.strip('"')).casefold() not in {name.casefold(), name[:-4].casefold()} \
            or path.search(_key(shell)):
        return False
    for statement in re.split(r';|&&', script):
        statement = statement.strip(' \t')
        if not path.search(_key(statement)):
            if not re.fullmatch(r'[\w./: -]+', statement):
                return False
            continue
        # 限于普通文字，不解释变量、命令替换、通配、重定向和管道。
        if not re.fullmatch(r"(?:echo|printf '%s\\n') +(?:'[\w./: -]+'|[\w./: -]+)", statement):
            return False
    return True


_SAFE_WORD = re.compile(
    r'(?:git|dotnet|testhost|msbuild|node|postgres|codex|cmd|bash|sh|pwsh|powershell)(?:\.exe)?'
    r'|test|build|run|status|exec|cd|start|-C|-D|--cwd|/c|/d|-lc', re.I)


def _preview(command, root, name):
    # 仅保留已知操作、席位路径和项目文件。未知参数连同后文一起遮蔽，避免泄露分隔值或环境赋值。
    visible = []
    for match in re.finditer(r'(?:--cwd=)?"[^"\r\n]*"|\S+', command, re.I):
        word = match.group()
        value = word[6:] if word.lower().startswith('--cwd=') else word
        key = _key(value.strip('"'))
        if not visible and ntpath.basename(key) == name.casefold():
            word = name
        elif not (_SAFE_WORD.fullmatch(word) or key == root or
                  (key.startswith(root + '/') and
                   re.fullmatch(r'[\w./-]+\.(?:csproj|fsproj|vbproj|sln|dll|js)', key[len(root)+1:]))):
            return (' '.join(visible) + ' ')[:150].lstrip() + '<redacted>'
        visible.append(word)
    return ' '.join(visible)[:160]


def matches(root, rows, *, lifecycle=False):
    root = _key(ntpath.normpath(root)).removeprefix('//?/')
    path = re.compile(re.escape(root) + r'''(?=$|[/\s"',;:=&|<>()])''')
    excluded = _ancestors(rows) if lifecycle else set()
    blocked, mentions = [], []
    for row in rows:
        if row['ProcessId'] in excluded:
            continue
        command = row.get('CommandLine') or ''
        executable = _key(row.get('ExecutablePath')).removeprefix('//?/')
        item = dict(pid=row['ProcessId'], parent_pid=row['ParentProcessId'], name=row['Name'])
        if executable == root or executable.startswith(root + '/'):
            item['reason'] = '可执行文件位于工作树内'
        elif not path.search(_key(command)):
            continue
        elif _literal_output(row['Name'], command, path):
            mentions.append(dict(item, reason='仅文本提及工作树路径（输出文字）'))
            continue
        else:
            item['reason'] = '命令行引用工作树路径'
        if lifecycle:
            item['command_line'] = _preview(command, root, row['Name'])
        blocked.append(item)
    return blocked, mentions
