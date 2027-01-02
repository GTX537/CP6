"""CP6 task/seat lifecycle. Stdlib only; no daemon, automatic expiry or force cleanup.

Policy is versioned in CP6; mutable leases share CP6's common Git directory.
Raw git, filesystem copies and desktop worktree creation do not pass this gate.
"""
import argparse
import contextlib
import datetime
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import time

sys.dont_write_bytecode = True
import inventory
import local_defer
import registry_config
import windows_process_scan


WEB_CACHE = 'cp6.web/node_modules/'


class Refusal(RuntimeError):
    def __init__(self, code, message):
        self.code = code
        super().__init__(f'{code}: {message}')


def require(ok, code, message):
    if not ok:
        raise Refusal(code, message)


def now():
    return datetime.datetime.now(datetime.timezone.utc).isoformat()


def check_deferred(record, repository, task, owner, head, target):
    require(isinstance(record, dict), 'DISPOSITION', '需要原机的单卡交接记录')
    require(not local_defer.is_local(record), 'DISPOSITION', '本机保全稿不得交接或换席')
    require(owner.strip() and record.get('owner') == owner, 'OWNER', '须由原任务负责人续接')
    require(re.fullmatch('[0-9a-f]{40}', head) and record.get('finished_head') == head,
            'HEAD_CHANGED', '请核对暂缓时保存的完整提交')
    branch = 'codex/' + task.lower()
    require(record.get('repository') == repository and record.get('task') == task
            and record.get('branch') == branch and record.get('target') == target
            and record.get('status') == record.get('outcome') == 'deferred'
            and record.get('branch_disposition') == 'retained-remote' and record.get('seat_released') is True
            and record.get('proof') == dict(method='saved-remote-branch', ref=branch, head=head)
            and isinstance(record.get('base'), str) and re.fullmatch('[0-9a-f]{40}', record['base'])
            and isinstance(record.get('dependencies'), list)
            and all(isinstance(d, str) and d for d in record['dependencies']),
            'DISPOSITION', '原任务、暂缓状态或远端保存证明不符')


def check_instances(policy, slot, old_instance_dirs):
    require(old_instance_dirs is not None, 'INSTANCE_DIR', '换席须列出原隔离实例目录，未使用实例须明确声明')
    directories = [Path(path) for path in old_instance_dirs]
    if policy['current_platform'] == 'linux' and 'linux_runtime' in policy:
        root = Path(policy['linux_runtime']['data']) / slot
        directories.extend((root / 'pgdata', root / 'socket'))
    for directory in directories:
        require(directory.is_absolute() and directory.resolve() == directory and not directory.is_symlink(),
                'INSTANCE_DIR', f'请核实原隔离实例的绝对路径，不得使用链接：{directory}')
        try:
            with os.scandir(directory) as entries:
                require(next(entries, None) is None, 'INSTANCE_DIR', f'原隔离实例目录尚未清空：{directory}')
        except FileNotFoundError:
            continue


def check_listeners(platform, ports):
    first, last = ports
    if platform == 'windows':
        script = ("$ErrorActionPreference='Stop'; "
                  "$network=[System.Net.NetworkInformation.IPGlobalProperties]::GetIPGlobalProperties(); "
                  "$endpoints=@($network.GetActiveTcpListeners(); $network.GetActiveUdpListeners()); "
                  "ConvertTo-Json -Compress -InputObject @($endpoints | ForEach-Object { $_.Port })")
        command = ['powershell', '-NoProfile', '-NonInteractive', '-Command', script]
    else:
        command = ['ss', '-H', '-lnut', f'( sport >= :{first} and sport <= :{last} )']
    try:
        result = subprocess.run(command, capture_output=True, text=True, timeout=30)
    except (OSError, subprocess.TimeoutExpired) as error:
        raise Refusal('LISTENER_SCAN', '无法运行原席位监听检查，请核对宿主工具和权限') from error
    require(result.returncode == 0, 'LISTENER_SCAN', '无法核实原席位端口监听状态')
    if platform == 'windows':
        try:
            listeners = json.loads(result.stdout)
        except json.JSONDecodeError as error:
            raise Refusal('LISTENER_SCAN', '原席位监听扫描结果无效') from error
        require(isinstance(listeners, list) and all(type(port) is int for port in listeners),
                'LISTENER_SCAN', '原席位监听扫描结果无效')
        busy = any(first <= port <= last for port in listeners)
    else:
        busy = bool(result.stdout.strip())
    require(not busy, 'LISTENERS', f'原席位端口区间 {first}–{last} 仍有监听')


@contextlib.contextmanager
def exclusive(path, *, create=True):
    if create:
        path.parent.mkdir(parents=True, exist_ok=True)
    try:
        lock = path.open('a+b' if create else 'rb')
    except FileNotFoundError:
        if create:
            raise
        yield
        return
    with lock as f:
        deadline = time.monotonic() + 30
        while True:
            try:
                f.seek(0)
                if os.name == 'nt':
                    import msvcrt
                    msvcrt.locking(f.fileno(), msvcrt.LK_NBLCK, 1)
                else:
                    import fcntl
                    fcntl.flock(f, fcntl.LOCK_EX | fcntl.LOCK_NB)
                break
            except OSError:
                require(time.monotonic() < deadline, 'LOCKED', 'another lifecycle operation is running; retry later')
                time.sleep(.1)
        try:
            yield
        finally:
            f.seek(0)
            if os.name == 'nt':
                msvcrt.locking(f.fileno(), msvcrt.LK_UNLCK, 1)
            else:
                fcntl.flock(f, fcntl.LOCK_UN)


class Manager:
    def __init__(self, policy, state_path, backend):
        self.policy, self.path, self.git = policy, Path(state_path), backend
        self.registered_slots = {seat['id']: seat for seat in policy['slots']}
        self.platform = policy['current_platform']
        self.active_platforms = policy['active_platforms']
        self.retained = policy.get('retained_worktrees', []) if self.platform == 'windows' else []

    def _prepare_slots(self, state):
        # 只转换登记明确指向的空闲旧席位。保留任务历史，不移动或删除目录。
        for entry in [*self.registered_slots.values(), *self.retained]:
            previous = entry.get('previous_slot')
            if not previous:
                continue
            require(all(t.get('seat_released') is True for t in state['tasks'].values()
                        if t.get('slot') == previous),
                    'SLOT_STATE', f'{previous} 仍有未释放的历史任务，请先核对原占用')
            if previous not in state['slots']:
                continue
            old = state['slots'][previous]
            require(previous not in self.registered_slots and old.get('id') == previous
                    and old.get('repository') == entry['repository']
                    and inventory.norm(old['path']) == inventory.norm(entry['path'])
                    and not old.get('task') and not old.get('replacement'),
                    'SLOT_STATE', f'{previous} 旧登记不符或尚未释放，请先核对原任务和绑定')
            del state['slots'][previous]
        # 旧状态加载新固定席位时，保留已有任务和跨仓绑定。
        for slot, seat in self.registered_slots.items():
            state['slots'].setdefault(slot, dict(seat, task=None))

    def _read_state(self):
        try:
            state = json.loads(self.path.read_text(encoding='utf-8'))
        except FileNotFoundError:
            state = dict(schema_version=2, tasks={}, slots={})
        require(state['schema_version'] == 2, 'STATE', 'unsupported runtime schema; do not delete leases')
        return state

    def read(self):
        state = self._read_state()
        self._prepare_slots(state)
        return state

    def write(self, state):
        state['updated_at'] = now()
        tmp = self.path.with_suffix('.new')
        with open(tmp, 'w', encoding='utf-8', newline='\n') as f:
            json.dump(state, f, ensure_ascii=False, indent=2); f.write('\n'); f.flush(); os.fsync(f.fileno())
        deadline = time.monotonic() + 1
        while True:
            try:
                os.replace(tmp, self.path)
                break
            except PermissionError as error:
                # 未初始化或迁移过来的 Windows 状态可能先于锁文件存在，首读可短暂占用旧文件。
                if os.name != 'nt' or error.winerror not in {5, 32} or time.monotonic() >= deadline:
                    raise
                time.sleep(.05)

    def layout(self, state):
        rows = self.git.layout(self.policy, state['slots'])
        seats = {inventory.norm(s['path']): s for s in state['slots'].values()}
        require(len(seats) == len(state['slots']), 'SLOT_STATE', '多个席位绑定同一工作树路径')
        nonprimary = []
        for row in rows:
            if row['primary']:
                continue
            if inventory.is_retained(self.policy, row):
                require(inventory.norm(row['path']) not in seats, 'SLOT_STATE', '保留目录不得同时绑定席位')
                row['status'] = 'retained'
            else:
                nonprimary.append(row)
        dev = sum(seats.get(inventory.norm(r['path']), {}).get('kind') != 'integration' for r in nonprimary)
        integ = len(nonprimary) - dev
        limits = self.policy['limits']
        require(dev <= limits['development_worktrees'] and integ <= limits['integration_worktrees'],
                'QUOTA', f'actual development={dev}, integration={integ}; family limit={limits}')
        require(all(inventory.norm(r['path']) in seats for r in nonprimary), 'UNREGISTERED', 'worktree outside fixed seats')
        for key, s in seats.items():
            matches = [r for r in nonprimary if inventory.norm(r['path']) == key]
            require(len(matches) == 1 and matches[0]['repository'] == s['repository'], 'REPOSITORY', f'invalid seat: {s["id"]}')
        return rows

    def build_scope(self, seat):
        return dict(platform=self.platform, slot=seat['id'], repository=seat['repository'], path=seat['path'])

    def clean(self, seat, *, reuse=False, finishing=False, replacing=False):
        ws = self.git.workspace(seat['path'])
        blocked = ws.get('build_outputs', [])
        if seat['kind'] == 'development' and ws['repository'] == seat['repository']:
            if finishing:
                blocked = []
            elif reuse:
                saved = seat.get('retained_build', {})
                if saved.get('scope') == self.build_scope(seat):
                    blocked = [root for root in blocked if root not in saved['roots']]
        files = ws['local_files'] + blocked
        require(not ws['dirty'] and not files, 'LOCAL_FILES',
                f'切换前请先保存或处理本地文件：{ws["dirty"][:8]} {files[:8]}')
        require(not ws['processes'], 'PROCESSES', f'请先核实并仅停止本任务的进程：{ws["processes"]}')
        if replacing:
            require(not ws.get('retained_caches'), 'RETAINED_CACHE', '移除工作树前请先核对并保全本席依赖缓存')
        return ws

    def active_platform_message(self, slot):
        return f'{slot} 当前平台为 {self.platform}，登记活动主机为 {self.active_platforms[slot]}'

    def admission_seat(self, state, slot):
        # 先按全局登记确定活动主机，另一端的席位可以没有本机路径。
        require(slot in self.active_platforms, 'SLOT', f'未登记席位 {slot}')
        require(self.platform == self.active_platforms[slot], 'ACTIVE_PLATFORM', self.active_platform_message(slot))
        self._prepare_slots(state)
        require(slot in self.registered_slots and slot in state['slots'], 'SLOT_STATE', f'{slot} 缺少本机席位登记')
        seat = state['slots'][slot]
        registered = self.registered_slots[slot]
        paths = {Path(registered[key]).resolve() for key in ('path', 'replacement_path') if key in registered}
        require(seat['id'] == slot and seat.get('kind') == registered['kind'] and Path(seat['path']).resolve() in paths
                and Path(seat.get('replacement_path', seat['path'])).resolve() in paths,
                'SLOT_STATE', f'{slot} 的本机状态与固定席位类型或路径不一致')
        return seat

    def _admit_task(self, key, *, resuming=False):
        state = self._read_state()
        require(key in state['tasks'], 'TASK', key)
        record = state['tasks'][key]
        seat = self.admission_seat(state, record['slot'])
        require(not local_defer.is_local(record), 'DISPOSITION', '本机保全稿或中断占用须由总控另行核对')
        require(resuming or not record.get('switch_pending'), 'SWITCH_PENDING', '换席检出尚未核实，请先在新席位续接')
        return state, record, seat

    def _admit_activation(self, state, key, seat, *, previous=None, resuming=False):
        # 调用方持有同一把状态锁。换席中断后原席可接别的卡，待核实占用仍须跨仓互斥。
        self.layout(state)
        repository, task = key.split(':', 1)
        seats = (seat,) if previous is None else (previous, seat)
        slots = {s['id'] for s in seats}
        require(all(s['repository'] == repository for s in seats), 'REPOSITORY', '请先核对任务与席位的仓库绑定')
        require(not any(s.get('replacement') for s in seats), 'INTERRUPTED_BIND', '请先核对未完成的换仓')
        if resuming:
            record = state['tasks'][key]
            require(record.get('repository') == repository, 'REPOSITORY', '任务记录与仓库不符')
            require(record.get('task') == task and inventory.norm(record['workspace']) == inventory.norm(seat['path']),
                    'SLOT_STATE', '任务编号或工作目录与续接席位不符')

        # 分别检查席位指针和任务记录，任一方残留都不能当作已释放。
        for slot, binding in state['slots'].items():
            pointer = binding['task']
            if pointer is None or (resuming and binding is seat and pointer == key):
                continue
            require(slot not in slots and pointer.partition(':')[2] != task,
                    'OCCUPIED', f'请先核对 {slot} 的占用：{pointer}')
        for other_key, other in state['tasks'].items():
            if other_key == key:
                continue
            if other.get('slot') in slots or other.get('task') == task or other_key.partition(':')[2] == task:
                require(other.get('seat_released') is True and not other.get('switch_pending')
                        and other.get('status') in ('merged', 'deferred', 'cancelled', 'superseded', 'verified'),
                        'OCCUPIED', f'请先核对任务占用：{other_key}')

    def handoff_route(self, previous, destination):
        hosts = self.active_platforms
        require(all(isinstance(s, str) and s.startswith('DEV-') and s in hosts for s in (previous, destination))
                and hosts[previous] != hosts[destination], 'DISPOSITION', '交接双方须为不同主机上的活动开发席位')
        return dict(from_platform=hosts[previous], to_platform=hosts[destination], to_slot=destination)

    def handoff(self, repository, task, owner, head, to_slot):
        # 只在原机执行。锁内标记交接，防止导出后又在原机领取。
        with exclusive(self.path.with_suffix('.lock')):
            key = repository + ':' + task
            state, record, seat = self._admit_task(key)
            check_deferred(record, repository, task, owner, head, self.git.default_target(repository))
            require(seat['kind'] == 'development' and seat['task'] != key, 'SLOT', '原开发席位尚未释放此任务')
            route = self.handoff_route(record['slot'], to_slot)
            if 'handed_off' in record:
                require(record['handed_off'] == route, 'HANDED_OFF', '已交接到其他席位，请两端总控核对')
            else:
                record.update(handed_off=route, next_action=f'由 {route["to_platform"]} 的 {to_slot} 从原分支续接',
                              updated_at=now())
                self.write(state)
            return {field: record[field] for field in (
                'task', 'repository', 'owner', 'branch', 'slot', 'target', 'base', 'dependencies',
                'status', 'outcome', 'branch_disposition', 'seat_released', 'finished_head', 'proof', 'handed_off')}

    def start(self, repository, slot, task, owner, branch, target, baseline, dependencies, source=None,
              *, continuation=None):
        require(bool(re.fullmatch(r'[A-Za-z0-9][A-Za-z0-9_.-]{1,79}', task)), 'TASK', 'use a stable task ID')
        branch = branch or 'codex/' + task.lower()
        require(branch == 'codex/' + task.lower(), 'TASK_BRANCH', 'one canonical branch per task/repository')
        key = repository + ':' + task
        with exclusive(self.path.with_suffix('.lock')):
            state = self._read_state()
            seat = self.admission_seat(state, slot)
            self._admit_activation(state, key, seat)
            verification = seat['kind'] == 'integration'
            require(not source or verification, 'SOURCE', 'source is only for detached integration verification')
            require(key not in state['tasks'], 'EXISTING_TASK', 'use resume; do not create another task branch')
            require(not any(local_defer.is_local(previous) and previous.get('repository') == repository
                            and (previous.get('branch') or '').casefold() == branch for previous in state['tasks'].values()),
                    'EXISTING_TASK', '本机保全稿不得另行领取')
            if continuation is not None:
                head, ticket = continuation
                check_deferred(ticket, repository, task, owner, head, target)
                previous = ticket.get('slot')
                require(not verification and not dependencies
                        and ticket.get('handed_off') == self.handoff_route(previous, slot),
                        'DISPOSITION', '须按原交接方向、开发席位和依赖续接')
                dependencies = ticket['dependencies']
            ws = self.clean(seat, reuse=continuation is None)
            require(ws['repository'] == repository, 'REPOSITORY', seat['path'])
            base = self.git.target(repository, target)
            require(baseline is None or baseline == base, 'BASELINE', f'actual target is {base}')
            require(self.git.saved(repository, ws['head']), 'UNSAVED_HEAD', ws['head'])
            local, remote = self.git.tips(repository)
            duplicates = {b for b in set(local) | set(remote) if b == branch or b.startswith((branch + '-', branch + '/'))}
            if continuation is not None:
                require(remote.get(branch) == head, 'REMOTE_CHANGED', '远端分支与暂缓提交不一致')
                require(branch not in local and duplicates == {branch}, 'DUPLICATE_BRANCH', str(sorted(duplicates)))
                require(self.git.prs(repository, branch, state='open') == [], 'OPEN_PR', '请先处置开放的 PR')
                self.git.fetch_deferred(repository, branch, head)
            elif not verification:
                require(not duplicates and not self.git.prs(repository, branch), 'DUPLICATE_BRANCH', str(sorted(duplicates)))
            source = source or base
            require(bool(re.fullmatch('[0-9a-f]{40}', source)) and (source == base or self.git.saved(repository, source)), 'UNSAVED_HEAD', source)
            current = self.clean(seat, reuse=continuation is None)
            require(current['head'] == ws['head'] and current['branch'] == ws['branch'],
                    'HEAD_CHANGED', 'workspace changed during admission; inspect it before retrying')
            record = dict(task=task, repository=repository, owner=owner, branch=branch, workspace=seat['path'],
                          slot=slot, target=target, base=base, status='starting', pr=None, dependencies=dependencies,
                          close_conditions='validation + review + saved disposition + processes stopped + branch/PR disposal + release',
                          created_at=now(), updated_at=now())
            if verification: record.update(branch=None, mode='verification', source=source)
            if continuation is not None:
                record.update(status='resuming', base=ticket['base'], continued_from=dict(
                    platform=self.active_platforms[previous], slot=previous, finished_head=head, target_head=base))
            seat.pop('retained_build', None)
            state['tasks'][key] = record; seat['task'] = key; self.write(state)
            # A crash here keeps the starting lease. Never automatically expire or steal it.
            if verification: self.git.detach(seat['path'], source)
            else: self.git.checkout(seat['path'], branch, head if continuation is not None else base)
            record['status'] = 'active'; self.write(state)
            return record

    def status(self):
        if os.name == 'nt':
            # Windows 的打开句柄会阻止原子替换。复用已有锁，且不创建或改写锁文件。
            with exclusive(self.path.with_suffix('.lock'), create=False):
                state = self.read()
        else:
            state = self.read()
        for slot, seat in state['slots'].items():
            if slot not in self.registered_slots:
                continue
            active = self.active_platforms[slot]
            if self.platform != active and (seat.get('task') or seat.get('replacement')
                                            or seat.get('active_platform', active) != active):
                seat['active_platform_error'] = f'ACTIVE_PLATFORM: {self.active_platform_message(slot)}'
            seat['active_platform'] = active
        return state

    def record_pr(self, repository, task, owner, pr):
        with exclusive(self.path.with_suffix('.lock')):
            key = repository + ':' + task
            state, r, seat = self._admit_task(key)
            require(r['owner'] == owner and seat['task'] == key, 'OWNER', 'not the active task')
            p = self.git.gh(repository, 'pr', 'view', str(pr), '--json', 'headRefName,headRefOid,baseRefName,url')
            ws = self.git.workspace(r['workspace'])
            require(p['headRefName'] == r['branch'] and p['headRefOid'] == ws['head'] and p['baseRefName'] == r['target'], 'PR', 'PR/source/target mismatch')
            r.update(pr=pr, pr_url=p['url'], updated_at=now()); self.write(state)
            return r

    def _checkout_deferred(self, state, key, seat, head):
        record = state['tasks'][key]
        seat.pop('retained_build', None)
        seat['task'] = key
        record.update(status='resuming', seat_released=False)
        self.write(state)
        self.git.resume_branch(seat['path'], record['branch'], head)

    def _check_switch_head(self, record, head):
        branch = record['branch']
        local, remote = self.git.tips(record['repository'])
        require(head == record['finished_head'] and local.get(branch, head) == head,
                'HEAD_CHANGED', '本地分支或指定提交与暂缓提交不一致')
        require(remote.get(branch) == head, 'REMOTE_CHANGED', '远端分支与暂缓提交不一致')

    def _switch_seat(self, state, key, previous, destination, head, reason, old_instance_dirs):
        record = state['tasks'][key]
        repository, task = key.split(':', 1)
        seats = (previous, destination)
        require(all(seat['kind'] == 'development' and seat['id'].startswith('DEV-') for seat in seats)
                and record.get('mode') != 'verification', 'SLOT', '只有开发席位之间可以换席续接')
        check_deferred(record, repository, task, record['owner'], head, self.git.default_target(repository))
        self._admit_activation(state, key, destination, previous=previous)
        require(inventory.norm(record['workspace']) == inventory.norm(previous['path']),
                'SLOT_STATE', '原任务目录与原席位不符')
        source, target = (self.registered_slots[seat['id']] for seat in seats)
        registry_config.validate_ports((source, target), windows=self.platform == 'windows')

        def inspect():
            workspaces = (self.clean(destination), self.clean(previous, reuse=True))
            require(all(workspace['repository'] == repository for workspace in workspaces),
                    'REPOSITORY', '换席工作树与登记仓库不符')
            require(not any(workspace['branch'] for workspace in workspaces), 'OCCUPIED', '换席前两棵工作树须已分离')
            return tuple(workspace['head'] for workspace in workspaces)

        heads = inspect()
        require(self.git.saved(repository, heads[0]), 'UNSAVED_HEAD', heads[0])
        self._check_switch_head(record, head)
        require(not self.git.branch_in_use(repository, record['branch']), 'OCCUPIED', '任务分支已被其他工作树检出')
        check_instances(self.policy, previous['id'], old_instance_dirs)
        check_listeners(self.platform, source['port_range'])
        # 外部扫描期间工作树可能变化，写入占用前复查两席，最后检查原席。
        require(inspect() == heads, 'HEAD_CHANGED', '换席检查期间工作树提交发生变化')
        resources = {field: target[field] for field in ('port_range', 'pg_port', 'proxy_port')}
        destination.update(resources)
        record.pop('workspace_status', None)
        record.update(resources, previous_slot=previous['id'], resumed_at=now(), slot=destination['id'],
                      workspace=destination['path'], switch_pending=True, resume_reason=reason)
        self._checkout_deferred(state, key, destination, head)

    def resume(self, repository, task, owner, head, reason, *, to_slot=None, old_instance_dirs=None):
        require(bool(reason), 'REASON', 'record why this interrupted/blocked task resumes')
        with exclusive(self.path.with_suffix('.lock')):
            key = repository + ':' + task
            state, record, seat = self._admit_task(key, resuming=True)
            destination = self.admission_seat(state, to_slot) if to_slot is not None else None
            require(record['owner'] == owner, 'OWNER', 'coordinate an explicit handoff; no automatic takeover')
            require('handed_off' not in record, 'HANDED_OFF', '原任务已交接，请按登记的接收席位续接')
            if destination is not None and destination is not seat:
                self._switch_seat(state, key, seat, destination, head, reason, old_instance_dirs)
                seat = destination
            else:
                require(old_instance_dirs is None, 'SLOT', '原实例声明仅用于换席续接')
                self._admit_activation(state, key, seat, resuming=True)
            if record.get('switch_pending'):
                require(record['status'] == 'resuming' and seat['task'] == key and record.get('seat_released') is False,
                        'OCCUPIED', '换席占用记录不符')
                self._check_switch_head(record, head)
                current = self.clean(seat)
                require(current['repository'] == repository and current['branch'] == record['branch']
                        and current['head'] == head, 'HEAD_CHANGED', '换席检出与暂缓分支或提交不符，请核对新席位')
                del record['switch_pending']
            elif record.get('mode') == 'verification':
                ws = self.clean(seat)
                require(seat['task'] == key and not ws['branch'] and ws['head'] == head == record['source'],
                        'HEAD_CHANGED', 'inspect interrupted verification before resuming')
            else:
                local, remote = self.git.tips(repository)
                require(local.get(record['branch'], remote.get(record['branch'])) == head, 'HEAD_CHANGED', 'review actual saved branch')
                if seat['task'] is None:
                    require(record['status'] == 'deferred', 'CLOSED', 'completed/cancelled tasks cannot silently restart')
                    ws = self.clean(seat, reuse=True)
                    require(self.git.saved(repository, ws['head']), 'UNSAVED_HEAD', ws['head'])
                    self._checkout_deferred(state, key, seat, head)
                else:
                    ws = self.git.workspace(seat['path'])
                    # 继续本席未完成的开发时允许保留改动，依赖目录里的私有文件仍须先处置。
                    private = [name for name in ws['local_files'] if in_web_cache(name, self.platform)]
                    require(not private, 'LOCAL_FILES', f'请先处理依赖缓存中的本地文件：{private[:8]}')
                    require(ws['head'] == head and ws['branch'] == record['branch'], 'HEAD_CHANGED', 'inspect interrupted checkout first')
            record.update(status='active', resume_reason=reason, updated_at=now()); self.write(state)
            return record

    def finish(self, repository, task, owner, head, outcome, validation, review, report, pr,
               adopted_commit, reason, next_action, dependencies_reviewed):
        require(validation and review and report, 'EVIDENCE', 'validation, review and durable delivery reference required')
        require(dependencies_reviewed, 'DEPENDENCIES', 'confirm undeclared consumers have been checked')
        with exclusive(self.path.with_suffix('.lock')):
            key = repository + ':' + task
            state, r, seat = self._admit_task(key)
            self.layout(state)
            require(r['owner'] == owner and seat['task'] == key, 'OWNER', 'not the current task lease')
            verification = r.get('mode') == 'verification'
            ws = self.clean(seat, finishing=not verification)
            require((ws['branch'] == (r['branch'] or '') and ws['head'] == head) or
                    (r['status'] == 'closing' and not ws['branch'] and r.get('finished_head') == head),
                    'HEAD_CHANGED', 'finish must name the exact reviewed task head')
            require(not any(key in t.get('dependencies', []) and t['status'] not in ('merged','cancelled','superseded','verified')
                            for t in state['tasks'].values()), 'DEPENDENCIES', 'another registered task depends on this task')
            target = self.git.target(repository, r['target'])
            local, remote = self.git.tips(repository)
            require(local.get(r['branch'], head) == head and remote.get(r['branch'], head) == head,
                    'REMOTE_CHANGED', 'local/remote branch has newer work; review it first')
            if verification:
                require(outcome == 'verified' and head == r['source'] and self.git.saved(repository, head),
                        'VERIFICATION', 'exact saved source and verified outcome required; no feature branch is created')
                proof = dict(method='verification-of-saved-source', head=head)
            elif outcome == 'merged':
                proof = self.git.adoption(r, head, pr, adopted_commit)
                require(not self.git.dependent_branches(r, head), 'DEPENDENCIES', 'branch/worktree/PR dependency still exists')
            else:
                require(outcome in ('deferred','cancelled','superseded') and reason and next_action,
                        'DISPOSITION', 'concrete reason and recovery/next action required')
                require(remote.get(r['branch']) == head, 'UNSAVED_HEAD', 'push and read back the exact task head first')
                proof = dict(method='saved-remote-branch', ref=r['branch'], head=head)
                require(not any(p['state'] == 'OPEN' for p in self.git.prs(repository, r['branch'])),
                        'OPEN_PR', 'close with disposition or merge the PR before releasing')
            r.update(status='closing', finished_head=head, outcome=outcome, validation=validation, review=review,
                     report=report, pr=pr, proof=proof, reason=reason, next_action=next_action, updated_at=now())
            self.write(state)
            self.git.detach(seat['path'], target)
            detached = self.clean(seat, finishing=not verification)
            if outcome == 'merged':
                self.git.delete_branch(r, head)
            r.update(status=outcome, branch_disposition='no-task-branch' if verification else ('deleted-local-and-remote' if outcome == 'merged' else 'retained-remote'),
                     workspace_status='fixed-seat-detached-for-reuse', seat_released=True, updated_at=now())
            if detached.get('build_outputs'):
                seat['retained_build'] = dict(scope=self.build_scope(seat), roots=detached['build_outputs'])
            seat['task'] = None; self.write(state)
            return r

    def bind(self, slot, repository, owner):
        with exclusive(self.path.with_suffix('.lock')):
            state = self._read_state()
            seat = self.admission_seat(state, slot)
            self.layout(state)
            require(not seat['task'], 'OCCUPIED', str(seat['task']))
            require(not seat.get('replacement'), 'INTERRUPTED_BIND', 'inspect recorded replacement and actual Git state; no automatic takeover')
            require(repository in self.git.roots, 'REPOSITORY', repository)
            if seat['repository'] == repository:
                return seat
            ws = self.clean(seat, replacing=True)
            require(self.git.saved(seat['repository'], ws['head']), 'UNSAVED_HEAD', ws['head'])
            newpath = seat.get('replacement_path', seat['path'])
            require(inventory.norm(newpath) == inventory.norm(seat['path']) or not Path(newpath).exists(),
                    'PATH_EXISTS', newpath)
            base = self.git.target(repository, self.git.default_target(repository))
            current = self.clean(seat, replacing=True)
            require(current['head'] == ws['head'] and current['branch'] == ws['branch'],
                    'HEAD_CHANGED', 'workspace changed during replacement checks')
            old = dict(seat)
            seat['replacement'] = dict(repository=repository, path=newpath, base=base, started_at=now(), owner=owner)
            self.write(state)
            # Normal remove only. No force, recursive shell delete, copying or transient extra seat.
            self.git.replace(old, repository, newpath, base)
            seat.pop('retained_build', None)
            seat.update(repository=repository, path=newpath, owner=owner, task=None)
            seat.pop('replacement'); self.write(state)
            return seat


def in_web_cache(name, platform):
    if platform == 'windows':
        name = inventory.windows_path_key(name)
    return name.startswith(WEB_CACHE)


def ignored_files(path, platform=None):
    # bin/ 常被 Git 折叠成一项。逐文件核对，不能让 Release 掩盖 Debug 或本地配置。
    ignored = inventory.git(path, 'ls-files', '--others', '--ignored', '--exclude-standard', '-z')
    if not ignored:
        return [], [], []
    projects = inventory.git(path, 'ls-files', '-z', '--', '*.csproj', '*.fsproj', '*.vbproj')
    roots = []
    for project in projects.split('\0'):
        if project:
            parent, slash, _ = project.rpartition('/')
            parent += slash
            roots.extend((parent + 'bin/Release/', parent + 'obj/'))
    # 按路径分量拦截 .env 前缀、本地和生产配置及其备份，避免误拦 dotenv 等正常依赖。
    private = re.compile(r'(?:^|/)(?:\.env[^/]*|[^/]*\.user(?:[.~_-][^/]*)?|'
                         r'appsettings\.(?:(?:[^/]*\.)?local|production)\.json[^/]*|'
                         r'[^/]*\.(?:trx|log)|pgdata|PG_VERSION)(?:/|$)', re.I)
    files, caches, outputs = [], set(), set()
    for name in ignored.split('\0'):
        if not name:
            continue
        parts = inventory.windows_path_key(name, preserve_case=True) if platform == 'windows' else name
        if parts.endswith('/') or private.search(parts):
            files.append(name)
        elif in_web_cache(name, platform):
            # 全大写的末级目录沿用基线拒绝，恢复时也按缓存归属检查。
            if parts.split('/', 2)[1] == 'NODE_MODULES':
                files.append(name)
            else:
                caches.add(WEB_CACHE)
        else:
            # 编译目录只用 Git 原始路径精确匹配。
            root = next((root for root in roots if name.startswith(root)), None)
            if root:
                outputs.add(root)
            else:
                files.append(name)
    return files, sorted(caches), sorted(outputs)


class GitBackend:
    def __init__(self, policy):
        self.policy = policy
        self.roots = {p['repository']: p['path'] for p in policy['primary_checkouts']}
        for repo, path in self.roots.items():
            require(inventory.repository(inventory.git(path, 'remote', 'get-url', 'origin')) == repo,
                    'REPOSITORY', f'canonical origin mismatch: {path}')

    def default_target(self, repo):
        return next(p.get('target', 'main') for p in self.policy['primary_checkouts'] if p['repository'] == repo)

    def layout(self, policy, bindings):
        records, _, errors = inventory.discover(list(self.roots.values()), policy.get('scan_containers', []),
                                                inventory.discovery_root(policy))
        require(not any('error' in e for e in errors), 'SCAN_ERROR', str(errors)[:500])
        result = []
        for r in records:
            primary = r['is_primary']
            require(not primary or inventory.norm(r['path']) == inventory.norm(self.roots[r['repository']]),
                    'EXTRA_CLONE', r['path'])
            require(Path(r['path']).exists(), 'MISSING_TREE', r['path'])
            result.append(dict(path=r['path'], repository=r['repository'], primary=primary))
        return result

    def workspace(self, path):
        require(not Path(path).is_symlink() and not getattr(Path(path), 'is_junction', lambda: False)(), 'LINK', path)
        origin = inventory.repository(inventory.git(path, 'remote', 'get-url', 'origin'))
        ignored, caches, outputs = ignored_files(path, self.policy['current_platform'])
        process = self.workspace_processes(path)
        return dict(repository=origin, head=inventory.git(path, 'rev-parse', 'HEAD'),
                    branch=inventory.git(path, 'branch', '--show-current'),
                    dirty=[x for x in inventory.git(path, 'status', '--porcelain=v1', '-z', '--untracked-files=all').split('\0') if x],
                    local_files=ignored, retained_caches=caches, build_outputs=outputs, processes=process)

    def workspace_processes(self, path):
        if sys.platform == 'linux':
            slot = next((seat['id'] for seat in self.policy['slots'] if inventory.norm(seat['path']) == inventory.norm(path)), None)
            require(slot is not None, 'SLOT', '进程扫描仅接受已登记席位')
            rows, errors = inventory.process_scan.linux_matches({slot: str(path)})
            require(not errors, 'PROCESS_SCAN_PARTIAL', f'无法确认 Linux 进程归属，PID：{errors[:16]}')
            return rows[slot]
        require(os.name == 'nt', 'PROCESS_SCAN', '当前平台没有席位进程扫描实现')
        rows, error = inventory.processes()
        require(not error, 'PROCESS_SCAN', error)
        blocked, mentions = windows_process_scan.matches(path, rows, lifecycle=True)
        for mention in mentions:
            print(f'进程放行：{mention}', file=sys.stderr)
        return blocked

    def target(self, repo, target):
        require(target == self.default_target(repo), 'TARGET', 'use the registered target; changes need coordinator review')
        root = self.roots[repo]
        inventory.git(root, 'fetch', '--no-tags', 'origin', target)
        actual = inventory.git(root, 'ls-remote', 'origin', 'refs/heads/'+target).split()[0]
        require(inventory.git(root, 'rev-parse', 'refs/remotes/origin/'+target) == actual, 'REMOTE_CHANGED', 'target moved during fetch')
        return actual

    def tips(self, repo):
        root = self.roots[repo]
        local = dict(line.split(' ',1) for line in inventory.git(root, 'for-each-ref', '--format=%(refname:strip=2) %(objectname)', 'refs/heads').splitlines())
        remote = {line.split()[1].removeprefix('refs/heads/'): line.split()[0] for line in inventory.git(root, 'ls-remote', '--heads', 'origin').splitlines()}
        return local, remote

    def saved(self, repo, head):
        _, remote = self.tips(repo)
        if head in remote.values():
            return True
        root = self.roots[repo]
        containing = set(inventory.git(root, 'for-each-ref', '--contains='+head, '--format=%(objectname)', 'refs/remotes/origin').splitlines())
        return bool(containing & set(remote.values()))

    def gh(self, repo, *args):
        r = subprocess.run(['gh', *args, '--repo', 'GTX537/'+repo], capture_output=True, text=True, encoding='utf-8', timeout=120)
        require(r.returncode == 0, 'GITHUB', r.stderr[:400])
        return json.loads(r.stdout or 'null')

    def prs(self, repo, branch, *, state='all'):
        return self.gh(repo, 'pr', 'list', '--head', branch, '--state', state, '--limit', '100', '--json', 'number,state,headRefName,headRefOid,baseRefName,url')

    def fetch_deferred(self, repo, branch, head):
        root = self.roots[repo]
        inventory.git(root, 'fetch', '--no-tags', 'origin', 'refs/heads/' + branch)
        require(inventory.git(root, 'rev-parse', 'FETCH_HEAD') == head, 'REMOTE_CHANGED', '交接期间远端分支已变化')

    def checkout(self, path, branch, base):
        inventory.git(path, 'switch', '--no-track', '-c', branch, base)

    def resume_branch(self, path, branch, head):
        if inventory.git(path, 'show-ref', '--verify', 'refs/heads/'+branch, check=False).returncode:
            inventory.git(path, 'fetch', '--no-tags', 'origin', 'refs/heads/'+branch+':refs/heads/'+branch)
        require(inventory.git(path, 'rev-parse', 'refs/heads/'+branch) == head, 'HEAD_CHANGED', branch)
        inventory.git(path, 'switch', branch)

    def branch_in_use(self, repository, branch):
        return any(tree.get('branch') == 'refs/heads/' + branch for tree in inventory.registered(self.roots[repository]))

    def adoption(self, task, head, pr, adopted_commit):
        root = self.roots[task['repository']]; target = self.target(task['repository'], task['target'])
        require(pr is not None, 'PR', 'normal reviewed PR required; no direct-main bypass')
        p = self.gh(task['repository'], 'pr', 'view', str(pr), '--json', 'state,headRefOid,headRefName,baseRefName,mergeCommit,url')
        require(p['headRefOid'] == head and p['headRefName'] == task['branch'] and p['baseRefName'] == task['target'], 'PR', 'PR does not match exact task head/target')
        merge = (p.get('mergeCommit') or {}).get('oid')
        if p['state'] == 'MERGED' and merge and inventory.git(root, 'merge-base', '--is-ancestor', merge, target, check=False).returncode == 0:
            return dict(method='GitHub-merged-PR-in-remote-target (merge/squash/rebase)', pr=p['url'], commit=merge, target_head=target)
        # Cherry-pick adoption requires a closed PR and exact aggregate patch equality.
        require(p['state'] == 'CLOSED' and adopted_commit, 'NOT_ADOPTED', 'PR not merged; provide closed-PR cherry-pick evidence')
        require(inventory.git(root, 'merge-base', '--is-ancestor', adopted_commit, target, check=False).returncode == 0, 'NOT_ADOPTED', adopted_commit)
        def patchid(before, after):
            diff = inventory.git(root, 'diff', '--binary', before, after)
            out = subprocess.run(['git', 'patch-id', '--stable'], input=diff, text=True, capture_output=True, encoding='utf-8', check=True).stdout.split()
            return out[0] if out else None
        task_patch = patchid(task['base'], head)
        require(task_patch and task_patch == patchid(adopted_commit+'^', adopted_commit), 'NOT_ADOPTED', 'patch differs; explicit content review/fix required')
        return dict(method='closed-PR-exact-aggregate-patch', commit=adopted_commit, target_head=target)

    def dependent_branches(self, task, head):
        root = self.roots[task['repository']]; branch = task['branch']; found = []
        for t in inventory.registered(root):
            if t.get('branch') == 'refs/heads/'+branch and inventory.norm(t['worktree']) != inventory.norm(task['workspace']):
                found.append(t['worktree'])
        found.extend('PR#'+str(p['number']) for p in self.gh(task['repository'], 'pr', 'list', '--state', 'open', '--limit', '1000', '--json', 'number,baseRefName,headRefName') if p['baseRefName'] == branch or p['headRefName'] == branch)
        # Ancestor relationships alone include merged main and archives. Explicit upstream
        # dependencies are actionable; other consumers must also be reviewed by the owner.
        for line in inventory.git(root, 'for-each-ref', '--format=%(refname:short) %(upstream:short)', 'refs/heads').splitlines():
            cols = line.split()
            if len(cols) == 2 and cols[0] != branch and cols[1] in (branch, 'origin/'+branch):
                found.append(cols[0])
        return found

    def detach(self, path, target):
        inventory.git(path, 'switch', '--detach', target)

    def delete_branch(self, task, head):
        repo, branch = task['repository'], task['branch']; root = self.roots[repo]
        local, remote = self.tips(repo)
        require(local.get(branch, head) == head and remote.get(branch, head) == head, 'REMOTE_CHANGED', branch)
        if branch in remote:
            self.events_safe(root, head, task['target'])
            # Conditional ref deletion: expected SHA lease prevents deleting a raced push.
            # This does not authorize force-updating any commit history or protected branch.
            proxy = ['-c', 'http.proxy='+os.environ['CP6_GIT_PUSH_PROXY']] if os.environ.get('CP6_GIT_PUSH_PROXY') else []
            result = inventory.git(root, *proxy, 'push', '--no-follow-tags', '--force-with-lease=refs/heads/'+branch+':'+head,
                                   'origin', ':refs/heads/'+branch, check=False)
            require(result.returncode == 0, 'DELETE_FAILED', result.stderr[:500])
            require(branch not in self.tips(repo)[1], 'REMOTE_CHANGED', 'remote branch still exists')
        if branch in local:
            inventory.git(root, 'update-ref', '-d', 'refs/heads/'+branch, head)
        require(inventory.git(root, 'show-ref', '--verify', '--quiet', 'refs/heads/'+branch, check=False).returncode == 1,
                'LOCAL_CHANGED', 'task branch reappeared during cleanup')
        config = inventory.git(root, 'config', '--local', '--get-regexp', '^branch\\.'+re.escape(branch)+r'\.', check=False)
        require(config.returncode in (0, 1), 'CONFIG', 'could not inspect this task branch configuration')
        if config.returncode == 0:
            inventory.git(root, 'config', '--local', '--remove-section', 'branch.'+branch)

    def events_safe(self, root, head, target):
        """Conservative allowlist of already understood event shapes; fail closed on changes."""
        narrow = {'.github/workflows/p10-rfc3161-preflight.yml', 'tests/CP6.Platform.ReleaseTests/P10Rfc3161PreflightWorkflowContractTests.cs'}
        base = inventory.git(root, 'rev-parse', 'origin/'+target)
        paths = set(inventory.git(root, 'diff', '--name-only', base+'...'+head).splitlines())
        for ref in (base, head):
            for file in inventory.git(root, 'ls-tree', '-r', '--name-only', ref, '--', '.github/workflows').splitlines():
                raw = inventory.git(root, 'show', ref+':'+file)
                m = re.search(r'^on:\s*\n(.*?)(?=^[^\s#]|\Z)', raw, re.M | re.S)
                require(m is not None, 'ACTIONS', file)
                body = m.group(1); events = re.findall(r'^  ([\w_]+):', body, re.M)
                safe = events == ['workflow_dispatch']
                if file == '.github/workflows/r2-candidate.yml':
                    safe = events == ['push'] and bool(re.search(r'^    tags:\s*\n\s+- "v\*\.\*\.\*"\s*$', body, re.M)) and not re.search(r'^    (branches|paths)', body, re.M)
                if file == '.github/workflows/p10-rfc3161-preflight.yml':
                    safe = events == ['workflow_dispatch','pull_request'] and set(re.findall(r'^      - "([^"]+)"', body, re.M)) == narrow and not(paths & narrow) and len(paths) < 300
                require(safe, 'ACTIONS', 'review workflow events before remote mutation: '+file)

    def replace(self, old, repository, path, base):
        oldpath = Path(old['path']).resolve(); newpath = Path(path).resolve()
        require(inventory.norm(oldpath) == inventory.norm(old['path']) and inventory.norm(newpath) == inventory.norm(path),
                'LINK', 'resolved replacement paths differ from registered absolute paths')
        require(inventory.norm(oldpath) not in {inventory.norm(v) for v in self.roots.values()}, 'PRIMARY', str(oldpath))
        require(inventory.norm(oldpath) != inventory.norm(Path.cwd()) and not inventory.norm(Path.cwd()).startswith(inventory.norm(oldpath)+'/'), 'CWD', 'cannot remove current execution directory')
        require(inventory.norm(newpath) == inventory.norm(Path(old.get('replacement_path', old['path'])).resolve()), 'PATH', 'unregistered destination')
        inventory.git(self.roots[old['repository']], 'worktree', 'remove', str(oldpath))
        inventory.git(self.roots[repository], 'worktree', 'add', '--detach', str(newpath), base)


def capacity(policy, state):
    discovered, _, discovery_errors = inventory.discover([p['path'] for p in policy['primary_checkouts']],
                                                          policy.get('scan_containers', []), inventory.discovery_root(policy))
    paths = list({inventory.norm(p): p for p in policy['capacity']['paths'] + [s['path'] for s in state['slots'].values()] + [r['path'] for r in discovered]}.values())
    existing = [p for p in paths if Path(p).exists()]
    roots = [p for p in existing if not any(inventory.norm(p).startswith(inventory.norm(q)+'/') for q in existing if p != q)]
    rows = [dict(path=p, **inventory.size_scan(p, set())) for p in roots]
    total = sum(r['logical_bytes'] for r in rows); warnings = []
    limits = policy['capacity']
    if total >= limits['warn_total_gib'] * 2**30:
        warnings.append('TOTAL_GROWTH: identify changed paths; no automatic deletion')
    seats = [dict(slot=k, **inventory.size_scan(v['path'], set())) for k,v in state['slots'].items()]
    warnings += ['SEAT_GROWTH: '+r['slot'] for r in seats if r['logical_bytes'] >= limits['warn_seat_gib'] * 2**30]
    disks = {d: shutil.disk_usage(d)._asdict() for d in limits['min_free_gib']}
    warnings += ['LOW_FREE: '+d for d,x in disks.items() if x['free'] < limits['min_free_gib'][d] * 2**30]
    return dict(logical_bytes=total, roots=rows, seats=seats, disks=disks, warnings=warnings, discovery_errors=discovery_errors)


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument('--registry', type=Path, default=registry_config.default_path())
    sub = p.add_subparsers(dest='command', required=True)
    local_defer.arguments(sub)
    status = sub.add_parser('status'); status.add_argument('--capacity', action='store_true'); status.add_argument('--output')
    bind = sub.add_parser('bind'); bind.add_argument('--slot', required=True); bind.add_argument('--repository', required=True); bind.add_argument('--owner', required=True)
    record = sub.add_parser('record-pr')
    for flag in ('repository','task','owner'): record.add_argument('--'+flag, required=True)
    record.add_argument('--pr', type=int, required=True)
    for name in ('start','resume','finish','handoff'):
        s = sub.add_parser(name)
        for flag in ('repository','task','owner'): s.add_argument('--'+flag, required=True)
        if name == 'start':
            s.add_argument('--slot', required=True); s.add_argument('--branch'); s.add_argument('--target'); s.add_argument('--baseline'); s.add_argument('--depends-on', action='append', default=[]); s.add_argument('--source')
            s.add_argument('--continue-from', metavar='SHA', help='核对暂缓提交，从标准输入读取原机 handoff 输出')
        elif name == 'handoff':
            s.add_argument('--head', required=True)
            s.add_argument('--to-slot', required=True)
        else:
            s.add_argument('--head', required=True); s.add_argument('--reason', default='')
        if name == 'resume':
            s.add_argument('--to-slot', help='从暂缓记录换到本机同仓的空闲开发席位')
            instances = s.add_mutually_exclusive_group()
            instances.add_argument('--old-instance-dir', dest='old_instance_dirs', action='append', type=Path,
                                   help='原席位外部隔离实例的绝对目录，可重复指定')
            instances.add_argument('--no-old-instance', dest='old_instance_dirs', action='store_const', const=(),
                                   help='确认本任务未使用外部隔离实例')
        if name == 'finish':
            s.add_argument('--outcome', choices=['merged','deferred','cancelled','superseded','verified'], required=True)
            for flag in ('validation','review','report'): s.add_argument('--'+flag, required=True)
            s.add_argument('--pr', type=int); s.add_argument('--adopted-commit'); s.add_argument('--next-action', default=''); s.add_argument('--dependencies-reviewed', action='store_true')
    a = p.parse_args(); policy = registry_config.load(a.registry)
    if a.command == 'verify-local' and a.record is not None:
        result = local_defer.verify(policy, local_defer.read_object(a.record), a)
        print(json.dumps(result, ensure_ascii=False, indent=2))
        return
    git = GitBackend(policy)
    common = Path(inventory.git(git.roots['CP6'], 'rev-parse', '--path-format=absolute', '--git-common-dir'))
    mgr = Manager(policy, common/'cp6-workspaces/state.json', git)
    if a.command == 'verify-local':
        with exclusive(mgr.path.with_suffix('.lock'), create=False):
            result = local_defer.verify(policy, mgr._read_state()['tasks'].get(a.repository + ':' + a.task), a)
    elif a.command in ('defer-local', 'resume-local'):
        with exclusive(mgr.path.with_suffix('.lock')):
            try:
                result = local_defer.execute(mgr, a, now)
            except FileNotFoundError as error:
                raise Refusal('LOCAL_DEFER', '批准、回执、保全文件或依赖不存在，保留占用并核对') from error
    elif a.command == 'status':
        result = mgr.status()
        try: result['actual_layout'] = mgr.layout(result)
        except Refusal as e: result['layout_error'] = str(e)
        result['workspace_checks'] = {}
        for key, seat in result['slots'].items():
            try: result['workspace_checks'][key] = git.workspace(seat['path'])
            except (Refusal, OSError, RuntimeError, subprocess.SubprocessError) as e: result['workspace_checks'][key] = dict(error=str(e))
        result['runtime_path'] = str(mgr.path)
        if a.capacity: result['capacity'] = capacity(policy, result)
        if a.output: Path(a.output).write_text(json.dumps(result, ensure_ascii=False, indent=2)+'\n', encoding='utf-8')
    elif a.command == 'start':
        continuation = (a.continue_from, json.load(sys.stdin.buffer)) if a.continue_from is not None else None
        result = mgr.start(a.repository, a.slot, a.task, a.owner, a.branch, a.target or git.default_target(a.repository),
                           a.baseline, a.depends_on, a.source, continuation=continuation)
    elif a.command == 'handoff':
        result = mgr.handoff(a.repository, a.task, a.owner, a.head, a.to_slot)
    elif a.command == 'resume':
        result = mgr.resume(a.repository, a.task, a.owner, a.head, a.reason,
                            to_slot=a.to_slot, old_instance_dirs=a.old_instance_dirs)
    elif a.command == 'bind': result = mgr.bind(a.slot, a.repository, a.owner)
    elif a.command == 'record-pr': result = mgr.record_pr(a.repository, a.task, a.owner, a.pr)
    else:
        result = mgr.finish(a.repository, a.task, a.owner, a.head, a.outcome, a.validation, a.review, a.report, a.pr, a.adopted_commit, a.reason, a.next_action, a.dependencies_reviewed)
    print(json.dumps(result, ensure_ascii=a.command == 'handoff', indent=2))


if __name__ == '__main__':
    sys.stdout.reconfigure(encoding='utf-8'); sys.stderr.reconfigure(encoding='utf-8')
    try: main()
    except (Refusal, OSError, RuntimeError, ValueError, subprocess.SubprocessError) as exc:
        print(str(exc), file=sys.stderr); sys.exit(2)
