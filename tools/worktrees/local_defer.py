"""Windows 本机暂缓与原席恢复；写操作由宿主持有统一登记锁。"""

from copy import deepcopy
from pathlib import Path
import re

import inventory
import local_bundle
from local_bundle import check, file_hash, local_path, oid, read_object, sha256


def is_local(record):
    proof = record.get('proof')
    return ('local_pending' in record or record.get('branch_disposition') == 'retained-local-bundle'
            or isinstance(proof, dict) and proof.get('method') == 'local-bundle-v1')


def arguments(sub):
    for action in ('defer-local', 'resume-local', 'verify-local'):
        parser = sub.add_parser(action, allow_abbrev=False)
        for field in ('repository', 'task', 'owner', 'head'):
            parser.add_argument('--' + field, required=True)
        if action == 'verify-local':
            parser.add_argument('--record', type=Path, help='原仓不可用时提供单卡登记副本，仅读演练')
        else:
            parser.add_argument('--approval-sha256', required=True)
            parser.add_argument('--reason', required=True)
            parser.add_argument('--dependencies-reviewed', action='store_true')
        if action == 'defer-local':
            parser.add_argument('--validation', required=True)
            parser.add_argument('--next-action', required=True)


def identity(policy, record, args):
    check(policy['current_platform'] == 'windows' and args.repository == 'CP6', '仅限 Windows 本机 CP6')
    check(isinstance(record, dict) and re.fullmatch(r'[A-Za-z0-9][A-Za-z0-9_.-]{1,79}', args.task)
          and record.get('repository') == 'CP6' and record.get('task') == args.task
          and record.get('branch') == 'codex/' + args.task.lower() and record.get('target') == 'main'
          and args.owner.strip() and record.get('owner') == args.owner and oid(args.head) and oid(record.get('base'))
          and not record.get('mode') and not record.get('switch_pending') and 'handed_off' not in record,
          '任务、负责人、分支、基线或交接状态不符')
    slot = record.get('slot')
    check(isinstance(slot, str) and slot.startswith('DEV-') and policy['active_platforms'].get(slot) == 'windows'
          and any(entry['id'] == slot and entry['kind'] == 'development' for entry in policy['slots']),
          '只允许本机活动开发席位')


def saved_proof(record, head, *, pending=False, read_only=False):
    proof = record.get('proof')
    check(record.get('status') == ('resuming' if pending else 'deferred')
          and record.get('seat_released') is (not pending) and record.get('outcome') == 'deferred'
          and record.get('branch_disposition') == 'retained-local-bundle'
          and record.get('finished_head', head) == head and isinstance(proof, dict)
          and proof.get('method') == 'local-bundle-v1' and proof.get('publish') is False
          and proof.get('ref') == record['branch'] and proof.get('head') == head
          and proof.get('base') == record['base'] and oid(proof.get('tree')) and 'remote_head' in proof
          and (proof['remote_head'] is None or oid(proof['remote_head']) and proof['remote_head'] != head),
          '本机暂缓状态或提交证明不符')
    for field in ('approval_sha256', 'receipt_sha256', 'bundle_sha256'):
        sha256(proof.get(field))
    if record.get('review') != 'BLOCKED':
        check(read_only and record.get('review') == 'BLOCKED，未通过独立复核，不得推送、重投或合并。'
              and 'local_resume_eligible' not in record and proof.get('independently_restored') is True,
              '只读旧稿的审核结论或保全标记不符')
        package = local_path(proof.get('bundle'))
        check(package.suffix == '.bundle' and local_path(proof.get('cold'), directory=True)
              == package.with_suffix('.restore.git'), '旧稿须使用同目录、同名前缀的包和还原裸库')
    return proof


def verify(policy, record, args):
    identity(policy, record, args)
    check('local_pending' not in record, '中断占用尚未核清')
    return local_bundle.verify(saved_proof(record, args.head, read_only=True))


def approval(manager, record, args):
    signature = sha256(args.approval_sha256)
    folder = manager.path.parent / 'local-approvals'
    decision = read_object(folder / (signature + '.json'), signature)
    expected = dict(authority='cp6-local-lead', action=args.command, repository='CP6', task=args.task,
                    owner=args.owner, slot=record['slot'], branch=record['branch'], head=args.head,
                    base=record['base'], lease_updated_at=record.get('updated_at'))
    check(decision.get('approved') is True and expected['lease_updated_at']
          and all(decision.get(name) == value for name, value in expected.items())
          and decision.get('publish') is False and type(decision.get('review_interrupted')) is bool
          and (record.get('review_interrupted', False) is False or decision['review_interrupted'])
          and oid(decision.get('target_head')) and 'remote_head' in decision
          and (decision['remote_head'] is None or oid(decision['remote_head']) and decision['remote_head'] != args.head),
          '须由本机主总控逐单批准，明确原席、原提交、审核限制与远端预期')
    bundle = local_path(decision.get('bundle'))
    receipt = local_path(decision.get('receipt'))
    check(bundle != receipt and bundle.parent != Path(bundle.anchor) and bundle.suffix == '.bundle'
          and file_hash(receipt) == sha256(decision.get('receipt_sha256')), '专用包位置或回执不符')
    for field in ('bundle_sha256', 'receipt_sha256'):
        decision[field] = sha256(decision.get(field))
    if args.command == 'resume-local':
        proof = saved_proof(record, args.head, pending='local_pending' in record)
        previous = sha256(proof['approval_sha256'])
        check(record.get('local_resume_eligible') is True and decision['review_interrupted'] is False
              and sha256(decision.get('defer_approval_sha256')) == previous and previous != signature,
              '没有原席恢复资格或新的逐单批准，禁止续投')
        original = read_object(folder / (previous + '.json'), previous)
        check(original.get('approved') is True and original.get('action') == 'defer-local'
              and original.get('review_interrupted') is False and original.get('publish') is False
              and original.get('lease_updated_at') and oid(original.get('target_head'))
              and all(original.get(name) == decision.get(name) for name in (
                  'authority', 'repository', 'task', 'slot', 'owner', 'branch', 'base', 'head'))
              and 'remote_head' in original and original['remote_head'] == decision['remote_head'] == proof['remote_head']
              and local_path(original.get('receipt')) == receipt
              and local_path(original.get('bundle')) == bundle == local_path(proof.get('bundle'))
              and all(sha256(original.get(name)) == decision[name] == sha256(proof[name])
                      for name in ('bundle_sha256', 'receipt_sha256'))
              and local_path(proof.get('cold'), directory=True) == bundle.parent / 'cold.git',
              '原批准、证明或本次恢复来源不符')
    return decision


def check_refs(backend, path, record, decision):
    branch, target = record['branch'], record['target']
    local, remote = backend.tips('CP6')
    # tips 先读本地再查远端。用原席回读保存目标时，一起核对等待期间的本地变化。
    saved_target = 'refs/remotes/origin/' + target
    refs = inventory.git(path, 'for-each-ref', '--format=%(refname) %(objectname)', 'refs/heads', saved_target)
    current = dict(line.split(' ', 1) for line in refs.splitlines())
    check(local.get(branch) == current.get('refs/heads/' + branch) == decision['head']
          and remote.get(branch) == decision['remote_head']
          and remote.get(target) == current.get(saved_target) == decision['target_head'],
          '任务本地头、远端头或目标发生变化')
    names = set(local) | set(remote)
    names.update(ref.removeprefix('refs/heads/') for ref in current if ref.startswith('refs/heads/'))
    check(not any(name != branch and (name.casefold() == branch or name.casefold().startswith((branch + '-', branch + '/')))
                  for name in names), '存在未核清的同任务变体分支')


def inspect(manager, state, record, seat, decision, *, attached, resuming, final_proof=None):
    branch, head = record['branch'], decision['head']
    target, remote_head = decision['target_head'], decision['remote_head']
    task_key = 'CP6:' + record['task']
    manager._admit_activation(state, task_key, seat, resuming=True)
    for other_key, other in state['tasks'].items():
        if other_key == task_key:
            continue
        check(other_key.casefold() != task_key.casefold() and not (other.get('repository') == 'CP6'
              and (other.get('branch') or '').casefold() == branch), '存在歧义任务或重复分支登记')
        check(other.get('status') in ('merged', 'cancelled', 'superseded', 'verified')
              or not any(name.casefold() in (task_key.casefold(), record['task'].casefold())
                         for name in other.get('dependencies', [])), '仍有登记任务依赖本卡')
    backend = manager.git
    path = seat['path']
    check(backend.default_target('CP6') == 'main' and Path(inventory.git(path, 'rev-parse', '--show-toplevel'))
          == Path(path) and Path(inventory.git(path, 'rev-parse', '--path-format=absolute', '--git-common-dir'))
          == manager.path.parent.parent, '工作树目录、公共仓或目标不符')
    check(inventory.git(path, '--no-replace-objects', 'merge-base', '--is-ancestor', record['base'], target,
                        check=False).returncode == 0, '请先核实原基线和已保存的目标提交')
    check(not any(line and not line.startswith('H ') for line in inventory.git(path, 'ls-files', '-v', '-z').split('\0')),
          '存在跳过检查、未合并或异常的索引项')
    check_refs(backend, path, record, decision)
    rows = backend.prs('CP6', branch)
    check(isinstance(rows, list) and len(rows) == (0 if record.get('pr') is None else 1), '关联 PR 与登记不符')
    for row in rows:
        check(row.get('state') == 'CLOSED' and row.get('number') == record['pr'] and row.get('headRefName') == branch
              and row.get('baseRefName') == 'main' and oid(row.get('headRefOid'))
              and (remote_head is None or row['headRefOid'] == remote_head)
              and not inventory.git(path, '--no-replace-objects', 'merge-base', '--is-ancestor', row['headRefOid'], head,
                                    check=False).returncode, '关联 PR 尚未妥善处置或来源不符')
    check(not backend.dependent_branches(record, head)
          and backend.gh('CP6', 'pr', 'list', '--base', branch, '--state', 'open', '--limit', '1', '--json', 'number') == [],
          '存在工作树、分支或开放 PR 依赖')
    # 最后一轮外部查询可能耗时，查询完成后再核对裸库、现场与保全原件。
    if final_proof is not None:
        local_bundle.check_cold(Path(final_proof['cold']), final_proof)
    workspace = manager.clean(seat, finishing=not resuming, reuse=resuming)
    check(workspace['repository'] == 'CP6' and workspace['branch'] == (branch if attached else '')
          and workspace['head'] == (head if attached else target)
          and inventory.git(path, 'rev-parse', 'refs/heads/' + branch) == head, '工作树仓库、分支或准确提交不符')
    return workspace, rows[0]['headRefOid'] if rows else None


def execute(manager, args, now):
    initial = manager._read_state()
    state = deepcopy(initial)
    task_key = args.repository + ':' + args.task
    record = state['tasks'].get(task_key)
    identity(manager.policy, record, args)
    seat = manager.admission_seat(state, record['slot'])
    resuming = args.command == 'resume-local'
    pending = 'local_pending' in record
    marker = dict(action=args.command, approval_sha256=sha256(args.approval_sha256), reason=args.reason)
    if not resuming:
        marker.update(validation=args.validation, next_action=args.next_action)
    check(args.dependencies_reviewed and args.reason.strip() and isinstance(record.get('dependencies'), list)
          and all(isinstance(name, str) and name for name in record['dependencies']), '须说明原因并核查依赖')
    check(seat['task'] == (None if resuming and not pending else task_key)
          and seat['repository'] == 'CP6' and not seat.get('replacement')
          and (not pending or record.get('seat_released') is False),
          '本机占用或中断凭据不符')
    if not resuming:
        check(record.get('status') == ('closing' if pending else 'active') and not record.get('seat_released')
              and args.validation.strip() and args.next_action.strip(), '需要在本人活动席位提供验证及下一步')
    decision = approval(manager, record, args)
    path = seat['path']
    attached = bool(inventory.git(path, 'branch', '--show-current')) if pending else not resuming
    _, marker['pr_head'] = inspect(manager, state, record, seat, decision, attached=attached, resuming=resuming)
    check(not pending or record['local_pending'] == marker, '中断后须按原批准、证据和 PR 状态复核')
    if resuming:
        proof = record['proof']
        local_bundle.verify(proof)
    else:
        package = Path(decision['bundle'])
        proof = dict(method='local-bundle-v1', ref=record['branch'], head=args.head, base=record['base'],
                     tree=inventory.git(path, '--no-replace-objects', 'rev-parse', args.head + '^{tree}'),
                     bundle=str(package), bundle_sha256=sha256(decision['bundle_sha256']),
                     cold=str(package.parent / 'cold.git'), remote_head=decision['remote_head'],
                     receipt_sha256=sha256(decision['receipt_sha256']), approval_sha256=marker['approval_sha256'],
                     publish=False)
        if pending:
            local_bundle.verify(proof)
        else:
            local_bundle.restore(Path(proof['cold']), proof)
    if attached != resuming:
        local_bundle.check_package(proof)
        _, pr_head = inspect(manager, state, record, seat, decision, attached=attached, resuming=resuming)
        check(pr_head == marker['pr_head'], '保全期间关联 PR 已变化')
        check(approval(manager, record, args) == decision and manager._read_state() == initial,
              '保全期间批准或登记发生变化')
        if not pending:
            seat['task'] = task_key
            record.update(local_pending=marker, status='resuming' if resuming else 'closing', seat_released=False)
            manager.write(state)
            initial = deepcopy(state)
        if resuming:
            inventory.git(path, 'switch', '--no-overwrite-ignore', '--no-guess', record['branch'])
        else:
            inventory.git(path, 'switch', '--no-overwrite-ignore', '--detach', decision['target_head'])
    workspace, pr_head = inspect(manager, state, record, seat, decision, attached=resuming, resuming=resuming,
                                 final_proof=proof)
    local_bundle.check_package(proof)
    check(approval(manager, record, args) == decision, '切换期间批准或回执已变化')
    # 登记锁不能锁定远端。耗时查询和完整性检查结束后，再按原批准回读引用。
    check_refs(manager.git, path, record, decision)
    check(pr_head == marker['pr_head'] and manager._read_state() == initial, '切换期间关联 PR 或登记已变化')
    del record['local_pending']
    seat.pop('retained_build', None)
    if resuming:
        record.setdefault('local_history', []).append(dict(proof=proof, resume_approval_sha256=marker['approval_sha256']))
        for field in ('outcome', 'proof', 'branch_disposition', 'finished_head', 'workspace_status', 'local_resume_eligible'):
            record.pop(field, None)
        record.update(status='active', resume_reason=args.reason, resumed_at=now())
    else:
        record.update(status='deferred', outcome='deferred', finished_head=args.head, proof=proof,
                      branch_disposition='retained-local-bundle', review='BLOCKED', validation=args.validation,
                      report=decision['receipt'], reason=args.reason, next_action=args.next_action,
                      local_resume_eligible=not decision['review_interrupted'], seat_released=True,
                      workspace_status='fixed-seat-detached-for-reuse')
        if workspace.get('build_outputs'):
            seat['retained_build'] = dict(scope=manager.build_scope(seat), roots=workspace['build_outputs'])
        seat['task'] = None
    record['updated_at'] = now()
    manager.write(state)
    return record
