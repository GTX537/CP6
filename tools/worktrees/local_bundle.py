"""本机单分支包：只信任从空对象库独立还原的 Git 历史。"""

import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import stat
import subprocess
import tempfile


def check(condition, message):
    if not condition:
        raise ValueError('LOCAL_DEFER: ' + message)


def oid(value):
    return isinstance(value, str) and re.fullmatch('[0-9a-f]{40}', value) is not None


def sha256(value):
    check(isinstance(value, str) and re.fullmatch('[0-9a-fA-F]{64}', value), '需要完整的 SHA256')
    return value.lower()


def local_path(value, *, directory=False, external=True):
    check(isinstance(value, (str, Path)), '需要本机绝对路径')
    path = Path(value)
    check(path.is_absolute() and '..' not in path.parts and not str(path).startswith(('\\\\', '//')),
          '不得使用网络、设备、相对或回退路径')
    if os.name == 'nt':
        import ctypes
        check(ctypes.windll.kernel32.GetDriveTypeW(path.anchor) == 3 and all(
            ':' not in part and not part.endswith((' ', '.')) for part in path.parts[1:]), '只允许本机固定磁盘的普通路径')
    for component in (*reversed(path.parents), path):
        info = component.lstat()
        check(not stat.S_ISLNK(info.st_mode) and not getattr(info, 'st_file_attributes', 0) & 0x400,
              '路径不得经过链接或重解析点')
        if external and stat.S_ISDIR(info.st_mode):
            check(component.name.casefold() != '.git' and not (component / '.git').exists()
                  and not ((component / 'HEAD').exists() and (component / 'objects').exists() and component != path),
                  '请使用仓库与工作树之外的专用目录')
    check(stat.S_ISDIR(info.st_mode) if directory else stat.S_ISREG(info.st_mode) and info.st_nlink == 1,
          '目录或独立普通文件不符')
    return path


def file_hash(path):
    result = hashlib.sha256()
    with local_path(path).open('rb') as stream:
        check(stream.read(1), '不接受空文件')
        stream.seek(0)
        for block in iter(lambda: stream.read(1024 * 1024), b''):
            result.update(block)
    return result.hexdigest()


def read_object(path, expected=None):
    def unique(pairs):
        result = dict(pairs)
        check(len(result) == len(pairs), '单卡记录不得重复字段')
        return result

    data = local_path(path, external=expected is None).read_bytes()
    if expected is not None:
        check(hashlib.sha256(data).hexdigest() == sha256(expected), '批准文件摘要不符')
    result = json.loads(data.decode('utf-8-sig'), object_pairs_hook=unique)
    check(isinstance(result, dict), '需要单卡 JSON 对象')
    return result


def offline(root, *args):
    executable = shutil.which('git')
    check(executable, '缺少 Git')
    env = {name: os.environ[name] for name in ('SystemRoot', 'WINDIR', 'TEMP', 'TMP') if name in os.environ}
    env.update(PATH=os.pathsep.join((str(Path(executable).parent), os.defpath)), GIT_CONFIG_NOSYSTEM='1',
               GIT_CONFIG_GLOBAL=os.devnull, GIT_ALLOW_PROTOCOL='', GIT_NO_LAZY_FETCH='1',
               GIT_NO_REPLACE_OBJECTS='1', GIT_OPTIONAL_LOCKS='0', GIT_TERMINAL_PROMPT='0')
    result = subprocess.run([executable, '-c', 'core.longpaths=true', '-c', 'core.fsmonitor=false',
                             '-c', 'core.hooksPath=' + os.devnull, *args], cwd=root, env=env,
                            capture_output=True, timeout=900)
    check(result.returncode == 0, f'离线 {args[0]} 校验失败，请保留原件并核对完整历史')
    return result.stdout.decode('utf-8').rstrip('\r\n')


def check_package(proof):
    package = local_path(proof.get('bundle'))
    check(file_hash(package) == sha256(proof.get('bundle_sha256')), '单分支包摘要不符')
    with package.open('rb') as stream:
        version = stream.readline(64)
        check(version in (b'# v2 git bundle\n', b'# v3 git bundle\n'), '不支持的包版本')
        if version == b'# v3 git bundle\n':
            check(stream.readline(64) == b'@object-format=sha1\n', '只接受无过滤的完整包')
        expected = f"{proof['head']} refs/heads/{proof['ref']}\n".encode()
        check(stream.readline(256) == expected and stream.readline(2) == b'\n' and stream.read(4) == b'PACK',
              '只接受无前置对象、唯一原分支和准确提交的包')
    return package


def check_cold(root, proof):
    local_path(root, directory=True)
    check(root != root.parent and (root / 'HEAD').is_file() and (root / 'refs').is_dir()
          and (root / 'objects').is_dir(), '请指定独立裸库目录')
    objects = local_path(root / 'objects', directory=True, external=False)
    # 引用、配置和对象均须独立。先逐层核对，再让 Git 读取裸库。
    folders = [root]
    while folders:
        for item in folders.pop().iterdir():
            info = item.lstat()
            check(not getattr(info, 'st_file_attributes', 0) & 0x400 and (stat.S_ISDIR(info.st_mode)
                  or stat.S_ISREG(info.st_mode) and info.st_nlink == 1), '裸库不得借用链接')
            if stat.S_ISDIR(info.st_mode):
                folders.append(item)
    check(not any((root / name).exists() for name in ('shallow', 'commondir', 'info/grafts',
              'objects/info/alternates', 'objects/info/http-alternates')) and not list(objects.glob('pack/*.promisor')),
          '裸库不得借用对象、截短历史或延迟取回')
    branch, head = 'refs/heads/' + proof['ref'], proof['head']
    check(offline(root, 'rev-parse', '--is-bare-repository') == 'true'
          and offline(root, 'for-each-ref', '--format=%(objectname) %(refname)') == f'{head} {branch}'
          and offline(root, 'cat-file', '-t', head) == 'commit'
          and offline(root, 'rev-parse', head + '^{tree}') == proof['tree'], '裸库分支、提交或树不符')
    for ancestor in (proof['base'], proof['remote_head']):
        if ancestor is not None:
            offline(root, 'merge-base', '--is-ancestor', ancestor, head)
    check(not offline(root, 'fsck', '--full', '--strict', '--no-reflogs', '--unreachable'), '裸库含额外不可达对象')


def restore(root, proof):
    package = check_package(proof)
    try:
        root.mkdir()
    except FileExistsError as error:
        raise ValueError('LOCAL_DEFER: 恢复位置已存在，禁止覆盖') from error
    local_path(root, directory=True)
    offline(root, 'init', '--bare', '--template=', '-b', proof['ref'], '.')
    offline(root, 'bundle', 'verify', str(package))
    offline(root, 'bundle', 'unbundle', str(package))
    offline(root, 'update-ref', 'refs/heads/' + proof['ref'], proof['head'], '0' * 40)
    check_cold(root, proof)


def verify(proof):
    package = check_package(proof)
    cold = local_path(proof.get('cold'), directory=True)
    check_cold(cold, proof)
    with tempfile.TemporaryDirectory(prefix='cp6-offline-') as temporary:
        restore(Path(temporary) / 'verify.git', proof)
    check(file_hash(package) == sha256(proof['bundle_sha256']), '演练期间包已变化')
    return dict(method=proof['method'], ref=proof['ref'], head=proof['head'], tree=proof['tree'], publish=False)
