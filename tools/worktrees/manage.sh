#!/bin/sh
# 使用宿主已有的 Python，保留 manage.py 的生命周期合同。
set -eu
entry=$(CDPATH='' cd -- "$(dirname -- "$0")" && pwd -P)
exec /usr/bin/python3 -B "$entry/manage.py" "$@"
