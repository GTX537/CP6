"""为席位工具单测构造独立环境，拒绝继承宿主认证和配置。"""

import argparse
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile


def test_environment(scratch, git_dir, system=None):
    home = scratch / 'home'
    home.mkdir()
    env = {'PATH': os.pathsep.join((str(git_dir), os.defpath)), 'HOME': str(home),
           'TEMP': str(scratch), 'TMP': str(scratch), 'TMPDIR': str(scratch),
           'GIT_CONFIG_NOSYSTEM': '1', 'GIT_CONFIG_GLOBAL': os.devnull, 'PYTHONIOENCODING': 'utf-8'}
    if system is not None:
        env.update(SystemRoot=str(system), WINDIR=str(system), USERPROFILE=str(home),
                   PATH=os.pathsep.join(map(str, (git_dir, system / 'System32'))))
    return env


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--scratch', type=Path)
    parser.add_argument('--pattern', default='test_*.py')
    args = parser.parse_args()
    git = shutil.which('git')
    if not git:
        parser.error('请使用已安装的 Git')
    system = Path(os.environ['SystemRoot']) if os.name == 'nt' else None
    with tempfile.TemporaryDirectory(prefix='cp6-seat-tests-', dir=args.scratch) as folder:
        env = test_environment(Path(folder), Path(git).resolve().parent, system)
        suite = Path(__file__).resolve().parent
        return subprocess.run([sys.executable, '-B', '-m', 'unittest', 'discover', '-v', '-s', str(suite),
                               '-p', args.pattern], env=env, cwd=suite, check=False).returncode


if __name__ == '__main__':
    sys.exit(main())
