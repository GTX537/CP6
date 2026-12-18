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


def _path_key(value):
    return _key(ntpath.normpath(value)).removeprefix('//?/')


def _windows_arguments(command):
    # CommandLineToArgvW 单独处理程序名。其余参数允许引号片段与普通文字相接。
    program = re.match(r'"([^"]*)"?|[^ \t]*', command)
    yield program[1] if program[1] is not None else program[0]
    parts = []
    quoted = False
    for match in re.finditer(r'(\\*)("+)|[ \t]+|[^\\" \t]+|\\+', command[program.end():]):
        word = match[0]
        if match[2]:
            # 引号前的反斜杠每对还原为一个，奇数时首个引号为字面量。
            pairs, escaped = divmod(len(match[1]), 2)
            parts.append('\\' * pairs + '"' * escaped)
            # 连续引号计入已有的开引号。每三个产生一个字面引号，余一个时仍在引号内。
            literals, remainder = divmod(len(match[2]) - escaped + int(quoted), 3)
            parts.append('"' * literals)
            quoted = remainder == 1
        elif not quoted and word[0] in ' \t':
            if parts:
                yield ''.join(parts)
                parts.clear()
        else:
            parts.append(word)
    if parts:
        yield ''.join(parts)


def _has_path_argument(command, root):
    for argument in _windows_arguments(command):
        # 独立选项值和位置参数都按完整路径检查，连写选项只取等号右侧。
        if argument.startswith('-') and '=' in argument:
            argument = argument.partition('=')[2]
        if ntpath.isabs(argument):
            key = _path_key(argument)
            if key == root or key.startswith(root + '/'):
                return True
    return False


def _command_use(name, command, root, path):
    # 明确的路径参数优先。脚本仍保留原文检查，不能将整行按路径折叠。
    if _has_path_argument(command, root):
        return '占用'
    raw = '占用' if path.search(_key(command)) else None
    if name.casefold() not in {'bash.exe', 'sh.exe'}:
        return raw
    wrapper = re.fullmatch(r'("[^"]+"|[^\s"]+)[ \t]+-l?c[ \t]+"([^"\r\n]+)"', command)
    if not wrapper:
        return raw
    shell, script = wrapper.groups()
    if ntpath.basename(shell.strip('"')).casefold() not in {name.casefold(), name[:-4].casefold()} \
            or path.search(_key(shell)):
        return raw
    # 逐句检查，避免前面的 echo 掩盖后续工作路径。
    literal = True
    mentioned = False
    for statement in re.split(r';|&&', script):
        statement = statement.strip(' \t')
        if not path.search(_key(statement)) and not _has_path_argument(statement, root):
            if not re.fullmatch(r'[\w./: -]+', statement):
                literal = False
            continue
        mentioned = True
        if not re.fullmatch(r"(?:echo|printf '%s\\n') +(?:'[\w./: -]+'|[\w./: -]+)", statement):
            return '占用'
    if not mentioned:
        return raw
    return '提及' if literal else '占用'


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
    root = _path_key(root)
    # 原文中的双引号若紧接目录名后缀，仍是同一参数，如 ".../dev-2"-old。
    path = re.compile(re.escape(root) + r'''(?=$|[/\s',;:=&|<>()]|"(?![\w.-]))''')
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
        else:
            use = _command_use(row['Name'], command, root, path)
            if use is None:
                continue
            if use == '提及':
                mentions.append(dict(item, reason='仅文本提及工作树路径（输出文字）'))
                continue
            item['reason'] = '命令行引用工作树路径'
        if lifecycle:
            item['command_line'] = _preview(command, root, row['Name'])
        blocked.append(item)
    return blocked, mentions
