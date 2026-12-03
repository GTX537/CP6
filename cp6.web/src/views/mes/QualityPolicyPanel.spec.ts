import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { AUTH_EPOCH, AUTH_EVENT } from '@/auth/identity'
import { policyUuid, useQualityPolicyRecovery } from '@/auth/qualityPolicyRecovery'
import type { InspectionCommand, PolicyCommand, TaskContext } from '@/api/mes/qualityPolicy'
import View from './QualityPolicyPanel.vue'
import Entry from './QualityInspectionEntryView.vue'

const api=vi.hoisted(()=>({context:vi.fn(),options:vi.fn(),catalog:vi.fn(),save:vi.fn(),operation:vi.fn(),specs:vi.fn(),
  preview:vi.fn(),entry:vi.fn(),entryOperation:vi.fn(),baselines:vi.fn(),validate:vi.fn()}))
vi.mock('@/api/mes/qualityPolicy',()=>({policyApi:api}))
vi.mock('@/api/mes/qualitySpecification',()=>({qualityApi:{list:api.specs}}))
vi.mock('@/api/plm/engineeringBaselines',()=>({baselineApi:{list:api.baselines}}))
vi.mock('@/api/erp/uomProfiles',()=>({uomApi:{list:vi.fn()}}))
vi.mock('@/i18n/tOr',()=>({useTOr:()=>((key:string,fallback?:string)=>fallback||key)}))
vi.mock('vue-router',()=>({useRoute:()=>({query:{}})}))
vi.mock('vue-i18n',()=>({useI18n:()=>({t:(key:string)=>key})}))
vi.mock('@/api/mes/mes',()=>({qualityInspectionApi:{getAllTemplateCodes:async()=>({data:[]})},workOrderApi:{}}))
const id='935ced70-c131-4d77-8ac6-dad79aac7df8',hash='a'.repeat(64)
const ref={owner:'QUALITY',id,version:'1',digest:hash}
const scope={product:ref,site:ref,stage:'FQC',sourceKind:'OUTPUT',purpose:'FINAL',populationUnit:ref,minimum:'1',maximum:'20',
  from:'2026-01-01T00:00:00Z',until:'2027-01-01T00:00:00Z',supplier:null,supplierNotApplicable:ref}
const spec={version:{reference:ref,body:{name:'标签规格',site:ref,stage:'FQC',purposes:['FINAL'],requirements:[]}},controlReference:ref}
const option={schema:'QAP-STANDARD-1',reference:ref,control:null,original:{authorizedScope:scope,characteristics:[],decisions:null,purpose:'FINAL'}}
const binding={scope,specification:ref,specificationControl:ref,baseline:null,technicalNa:null,technicalNaControl:null,dispatchId:null,useAuthorization:null}
const parent={reference:{id,version:1,revision:3,digest:hash},expected:{draft:1,control:1,catalog:3},
  original:{kind:'PLAN',state:'FROZEN',input:{name:'已批准的旧计划',mode:'REQUIRED',bindings:[binding],professionalTerms:ref,characteristics:[],decisions:null,plan:null,ground:null},packet:null,approval:{actor:id}}}
const inspection={workOrderNo:'WO-A',inspectionNo:'',inspectionDate:'2026-12-02',inspectionType:3,inspectorCd:'QC',itemCount:0,passCount:0,passRate:0,items:[]}
let view:VueWrapper
const ok=<T,>(data:T)=>({code:0,data})
const buttons=()=>view.findAll('button')
async function click(label:string){const b=buttons().find(x=>x.text()===label);expect(b,label).toBeTruthy();await b!.trigger('click');await flushPromises()}
const field=(label:string)=>view.findAll('label').find(l=>l.text().startsWith(label))!
const saved=()=>JSON.parse(sessionStorage.getItem('cp6-quality-policy-originals-v1')||'[]')
async function open(){view=mount(View,{props:{inspection}});await flushPromises();await field('独立质量规格').find('select').setValue('0');await flushPromises()}
async function fill(label='本轮计划'){await field('名称').find('input').setValue(label);await field('专业批准原件').find('select').setValue(0);await field('操作原因').find('input').setValue('核对专业原件')}
const success=(c:PolicyCommand)=>ok({operationId:c.operationId.toUpperCase(),action:c.action,reference:{...parent.reference,id:c.objectId.toUpperCase(),version:c.version},state:'DRAFT',catalog:3})
function savedCommand(index: number): PolicyCommand {
  const command = api.save.mock.calls[index]?.[0]
  if (!command) throw Error(`缺少第 ${index + 1} 次策略提交`)
  return command as PolicyCommand
}
const failure=(status:number,message:string)=>({response:{status,data:{message}}})
beforeEach(()=>{
  vi.resetAllMocks();localStorage.clear();sessionStorage.clear();localStorage.setItem(AUTH_EPOCH,'身份一')
  api.context.mockResolvedValue(ok({environmentId:id,tenantId:id,actorId:id,evidenceMode:'DEMO',catalog:3}))
  api.specs.mockResolvedValue(ok([spec]));api.catalog.mockResolvedValue(ok([parent]));api.options.mockResolvedValue(ok([option]))
  api.baselines.mockResolvedValue(ok([]));api.save.mockImplementation(async c=>success(c))
})
afterEach(()=>view?.unmount())

it('已保存版本预检显示准确原因，保留原草稿且不提交命令',async()=>{
  await open();await click('已批准的旧计划')
  api.validate.mockResolvedValueOnce({data:{reference:parent.reference,complete:false,reason:'PLAN_MISSING'}})
  await click('核验已保存版本')
  expect(api.validate).toHaveBeenCalledWith(parent.reference.id,parent.reference.version)
  expect(view.text()).toContain('计划');expect(api.save).not.toHaveBeenCalled()
  await click('关闭编辑');expect(saved()).toEqual([])
})

it('实际新建、关闭、选中旧版和后继按钮使旧提交键失效，确认回滚仍能原键同体重试',async()=>{
  await open();await click('新建检验计划');await fill()
  api.save.mockRejectedValueOnce(failure(503,'TECHNICAL_RETRY'))
  await click('保存新版本');const first=savedCommand(0)
  expect(saved()[0].intent.command).toEqual(first);expect(view.text()).toContain('事务已回滚')
  await click('按原键及原正文重试');expect(savedCommand(1)).toEqual(first);expect(saved()).toEqual([])
  await field('独立质量规格').find('select').setValue('0');await flushPromises()
  await click('新建检验计划');await fill();api.save.mockRejectedValueOnce(failure(422,'MANDATORY_NOT_WAIVABLE'))
  await click('保存新版本');expect(savedCommand(2).operationId).not.toBe(first.operationId)
  expect(view.text()).toContain('不可豁免');expect(saved()).toEqual([])
  await click('关闭编辑');await click('已批准的旧计划');await click('新建后继版本');await fill('后继')
  await click('保存新版本');const last=savedCommand(3);expect(last.version).toBe(2);expect(last.previous).toEqual(parent.reference)
  expect(last.operationId).not.toBe(first.operationId)
})

it('迟到失败不能覆盖切换后的编辑器，换身份会清除原正文',async()=>{
  await open();await click('新建检验计划');await fill()
  let reject!:(e:unknown)=>void
  api.save.mockImplementationOnce(()=>new Promise((_,no)=>{reject=no}))
  await click('保存新版本');expect(saved()).toHaveLength(1)
  await click('新建豁免依据');reject(failure(422,'MANDATORY_NOT_WAIVABLE'));await flushPromises()
  expect(view.text()).not.toContain('本规格有不可豁免的必检项')
  await click('新建检验计划');await fill();api.save.mockRejectedValueOnce(failure(503,'OPERATIONS_OUTCOME_UNKNOWN'))
  await click('保存新版本');expect(saved()).toHaveLength(1);expect(buttons().some(b=>b.text()==='按原键及原正文重试')).toBe(false)
  localStorage.setItem(AUTH_EPOCH,'身份二');window.dispatchEvent(new Event(AUTH_EVENT));await flushPromises();expect(saved()).toEqual([])
})

it('未知提交只查原键、回执须匹配对象，成功支持大写 UUID',async()=>{
  await open();await click('新建检验计划');await fill();api.save.mockRejectedValueOnce(failure(503,'OPERATIONS_OUTCOME_UNKNOWN'))
  await click('保存新版本');const c=savedCommand(0)
  api.operation.mockResolvedValueOnce(ok({...success(c).data,reference:{...parent.reference,id:crypto.randomUUID()}}))
  await click('查询原操作');expect(saved()).toHaveLength(1);expect(view.text()).toContain('与本次提交不符')
  api.operation.mockResolvedValueOnce(success(c));await click('查询原操作')
  expect(saved()).toEqual([]);expect(api.save).toHaveBeenCalledTimes(1);expect(api.operation).toHaveBeenNthCalledWith(2,c)
  expect(policyUuid('{'+id.toUpperCase()+'}')).toBe(policyUuid(id));expect(policyUuid(id.replace('-','--'))).toBe('')
})

it('编制后继时保留多项准确绑定、原冻结和已签用途许可', async () => {
  const signed = { owner: 'REL', id, version: '3', digest: hash }
  const first = { ...binding, baseline: { ...ref, owner: 'ENG' }, dispatchId: id, useAuthorization: signed }
  const bindings = [first, { ...first, scope: { ...scope, minimum: '21', maximum: '30' } }]
  api.catalog.mockResolvedValue(ok([{ ...parent, original: { ...parent.original,
    input: { ...parent.original.input, bindings } } }]))
  await open()
  await click('已批准的旧计划')
  await click('新建后继版本')
  await field('名称').find('input').setValue('沿用准确用途的后继')
  await field('操作原因').find('input').setValue('仅变更名称')
  await click('保存新版本')
  expect(savedCommand(0).input?.bindings).toEqual(bindings)
})

it('原键查询已确认时，原提交迟到的回滚错误不会重建恢复记录', async () => {
  await open()
  await click('新建检验计划')
  await fill()
  let rejectOriginal!: (e: unknown) => void
  api.save.mockImplementationOnce(() => new Promise((_, reject) => { rejectOriginal = reject }))
  await click('保存新版本')
  const original = savedCommand(0)
  expect(saved()).toHaveLength(1)
  await click('新建豁免依据')
  api.operation.mockResolvedValueOnce(success(original))
  await click('查询原操作')
  expect(saved()).toEqual([])
  rejectOriginal(failure(503, 'TECHNICAL_RETRY'))
  await flushPromises()
  expect(saved()).toEqual([])
  expect(view.text()).not.toContain('事务已回滚')
  expect(api.save).toHaveBeenCalledTimes(1)
})

it.each(['成功', '回滚', '业务拒绝'])('同键的较新尝试写入存储后，迟到的%s不能改写它或旁边的原件', async outcome => {
  await open(); await click('新建检验计划'); await fill()
  let complete!: () => void
  api.save.mockImplementationOnce((command: PolicyCommand) => new Promise((resolve, reject) => {
    complete = () => outcome === '成功' ? resolve(success(command)) : reject(outcome === '回滚'
      ? failure(503, 'TECHNICAL_RETRY') : failure(422, 'MANDATORY_NOT_WAIVABLE'))
  }))
  await click('保存新版本')
  const [first] = saved()
  const current = { ...first, attempt: crypto.randomUUID(), retry: false }
  const other = structuredClone(first)
  other.intent.command.operationId = crypto.randomUUID()
  // 在 storage 事件送达前结束旧请求，检验实际写回使用的依据。
  sessionStorage.setItem('cp6-quality-policy-originals-v1', JSON.stringify([current, other]))
  complete(); await flushPromises()
  expect(saved()).toEqual([current, other])
  expect(view.text()).toContain(current.intent.command.operationId)
  expect(view.text()).toContain(other.intent.command.operationId)
  expect(view.text()).not.toContain('事务已回滚')
  expect(api.save).toHaveBeenCalledTimes(1)
})

it('刷新质量目录后，迟到的确定回执清除原键及查询按钮', async () => {
  await open()
  await click('新建检验计划')
  await fill()
  let completeOriginal!: (result: ReturnType<typeof success>) => void
  api.save.mockImplementationOnce(() => new Promise<ReturnType<typeof success>>(resolve => { completeOriginal = resolve }))
  await click('保存新版本')
  const original = savedCommand(0)

  await click('刷新质量目录')
  await field('独立质量规格').find('select').setValue('0')
  await flushPromises()
  await click('新建豁免依据')
  await field('名称').find('input').setValue('刷新后的豁免依据')
  expect(saved().map((row: { intent: { command: PolicyCommand } }) => row.intent.command.operationId)).toEqual([original.operationId])
  expect(view.text()).toContain(original.operationId)
  expect(buttons().some(button => button.text() === '查询原操作')).toBe(true)

  completeOriginal(success(original))
  await flushPromises()
  expect(saved()).toEqual([])
  expect(view.text()).not.toContain(original.operationId)
  expect(buttons().some(button => button.text() === '查询原操作')).toBe(false)
  expect((field('名称').find('input').element as HTMLInputElement).value).toBe('刷新后的豁免依据')
  expect(api.context).toHaveBeenCalledTimes(2)
})

it('第二次工单读取先返回时拒收旧工单的迟到成功',async()=>{
  await open();let finish!:(v:unknown)=>void
  api.preview.mockImplementationOnce(()=>new Promise(yes=>{finish=yes}))
  await click('解析本工单的当前策略');await view.setProps({inspection:{...inspection,workOrderNo:'WO-B'}})
  api.preview.mockResolvedValueOnce(ok({workOrderId:id,sourceRevision:2,resolution:{mode:'UNKNOWN',reason:'NO_RULE',catalog:3,policy:null,sampling:[]}}))
  await click('解析本工单的当前策略')
  finish(ok({workOrderId:id,sourceRevision:1,resolution:{mode:'REQUIRED',reason:null,catalog:1,policy:parent.reference,sampling:[]}}));await flushPromises()
  expect(view.text()).toContain('没有覆盖该工单的启用策略');expect(buttons().some(b=>b.text()==='采用计划并保存待检记录')).toBe(false)
})

it('登记分段保留局部和永久坐标，未知提交只取原键，错目录回执不清原件',async()=>{
  await open()
  const resolution={mode:'REQUIRED',reason:null,catalog:3,policy:parent.reference,sampling:[]}
  const source={producer:'MES',sourceKind:'OUTPUT',documentId:'WO-A',lineId:'1',executionKey:'CONFIRM-1',sourceVersion:'1'}
  const taskContext={populationQuantity:'100',populationRanges:[{from:'0',to:'100'}],mapping:{partKey:'分段D',revision:2,stage:'FQC',
    source,domain:{owner:'MES',id,version:'1',digest:hash}},directoryRevision:5,directoryDigest:hash,
    familyId:'族D',localRanges:[{from:'0',to:'60'}],canonicalRanges:[{from:'40',to:'100'}]}
  api.preview.mockResolvedValueOnce(ok({workOrderId:id,sourceRevision:4,resolution,contextStamp:hash,taskContext}))
  await click('解析本工单的当前策略')
  expect(view.text()).toContain('分段D');expect(view.text()).toContain('检验总体 100')
  api.entry.mockRejectedValueOnce(failure(503,'OPERATIONS_OUTCOME_UNKNOWN'))
  await click('采用计划并保存待检记录')
  const command=api.entry.mock.calls[0]?.[0]
  if (!command) throw Error('缺少登记分段的质检命令')
  expect(command.expectedTaskContext).toBe(hash)
  expect(saved()[0].intent.command).toEqual(command)
  const receipt={operationId:command.operationId.toUpperCase(),workOrderId:id.toUpperCase(),inspectionNo:'QC-D',
    sourceRevision:4,resolution,taskContext,submittedContext:'b'.repeat(64)}
  api.entryOperation.mockResolvedValueOnce(ok(receipt))
  await click('查询原操作')
  expect(saved()[0].intent.command).toEqual(command)
  api.entryOperation.mockResolvedValueOnce(ok({...receipt,submittedContext:hash,taskContext:{...taskContext,canonicalRanges:taskContext.localRanges}}))
  await click('查询原操作')
  expect(saved()[0].intent.command).toEqual(command)
  for(const changed of [{...taskContext,mapping:{...taskContext.mapping,source:{...source,documentId:'WO-B'}}},
    {...taskContext,directoryRevision:7},{...taskContext,directoryDigest:'c'.repeat(64)}]){
    api.entryOperation.mockResolvedValueOnce(ok({...receipt,submittedContext:hash,taskContext:changed}))
    await click('查询原操作')
    expect(saved()[0].intent.command).toEqual(command)
  }
  api.entryOperation.mockResolvedValueOnce(ok({...receipt,submittedContext:hash,taskContext:{...taskContext,directoryRevision:6,directoryDigest:'c'.repeat(64)}}))
  await click('查询原操作')
  expect(saved()).toEqual([]);expect(api.entry).toHaveBeenCalledTimes(1)
})

const mappedResolution = { mode: 'REQUIRED', reason: null, catalog: 3, policy: parent.reference, sampling: [] }
function mappedTask(): TaskContext {
  return {
    mapping: {
      source: { producer: 'MES', sourceKind: 'OUTPUT', documentId: 'WO-A', lineId: '1', executionKey: 'CONFIRM-1', sourceVersion: '1' },
      stage: 'FQC', domain: { ...ref, owner: 'MES' }, partKey: '分段D', revision: 2,
    },
    populationQuantity: '100', populationRanges: [{ from: '0', to: '100' }],
    localRanges: [{ from: '0', to: '60' }], canonicalRanges: [{ from: '40', to: '100' }],
    familyId: '族D', directoryRevision: 5, directoryDigest: hash,
  }
}
function omit<T extends object, K extends keyof T>(value: T, field: K) {
  const copy = { ...value }
  delete copy[field]
  return copy as Omit<T, K>
}
const completeTask = (task: TaskContext) => task
const withoutSourceVersion = (task: TaskContext) => ({
  ...task, mapping: { ...task.mapping, source: omit(task.mapping.source, 'sourceVersion') },
})
const withoutDirectoryDigest = (task: TaskContext) => omit(task, 'directoryDigest')
const emptyPolicyRef = { id }
const inspectionReceipt = (command: InspectionCommand, taskContext?: object, resolution: object = mappedResolution) => ok({
  operationId: command.operationId.toUpperCase(), workOrderId: id.toUpperCase(), inspectionNo: 'QC-D',
  sourceRevision: 4, resolution,
  ...(taskContext ? { taskContext, submittedContext: hash } : {}),
})
async function previewInspection(taskContext?: object, resolution: object = mappedResolution) {
  api.preview.mockResolvedValueOnce(ok({
    workOrderId: id, sourceRevision: 4, resolution,
    ...(taskContext ? { taskContext, contextStamp: hash } : {}),
  }))
  await click('解析本工单的当前策略')
}
function expectUnknown(command: { operationId: string }) {
  expect(saved()).toEqual([expect.objectContaining({ retry: false, intent: expect.objectContaining({ command }) })])
  expect(view.text()).toContain(command.operationId)
  expect(buttons().some(b => b.text() === '查询原操作')).toBe(true)
  expect(buttons().some(b => b.text() === '按原键及原正文重试')).toBe(false)
  expect(view.emitted('adopted')).toBeUndefined()
}

it.each<[string, (task: TaskContext) => object, (task: TaskContext) => object]>([
  ['意图与回执均缺来源版本', withoutSourceVersion, withoutSourceVersion],
  ['仅意图缺来源版本', withoutSourceVersion, completeTask],
  ['仅回执缺来源版本', completeTask, withoutSourceVersion],
  ['意图与回执均缺目录摘要', withoutDirectoryDigest, withoutDirectoryDigest],
  ['仅回执缺目录摘要', completeTask, withoutDirectoryDigest],
  ['意图的来源版本为继承属性', task => ({
    ...task, mapping: { ...task.mapping, source: Object.assign(
      Object.create({ sourceVersion: task.mapping.source.sourceVersion }), omit(task.mapping.source, 'sourceVersion'),
    ) },
  }), completeTask],
  ['回执的范围端点为空', completeTask, task => ({ ...task, localRanges: [{ from: ' ', to: '60' }] })],
  ['回执的任务族为空', completeTask, task => ({ ...task, familyId: null })],
  ['回执的映射修订为无穷数', completeTask, task => ({ ...task, mapping: { ...task.mapping, revision: Infinity } })],
])('%s时，直接回执和原键查询均保留 UNKNOWN', async (_case, previewTask, receiptTask) => {
  await open()
  await previewInspection(previewTask(mappedTask()))
  api.entry.mockImplementationOnce(async (command: InspectionCommand) => inspectionReceipt(command, receiptTask(mappedTask())))
  await click('采用计划并保存待检记录')
  const command = api.entry.mock.calls[0]?.[0] as InspectionCommand
  expect(command.expectedTaskContext).toBe(hash)
  expectUnknown(command)
  expect(view.text()).toContain('与本次提交不符')

  api.entryOperation.mockResolvedValueOnce(inspectionReceipt(command, receiptTask(mappedTask())))
  await click('查询原操作')
  expectUnknown(command)
  expect(api.entryOperation).toHaveBeenCalledExactlyOnceWith(command)
  expect(api.entry).toHaveBeenCalledTimes(1)
})

it('复核原步骤：提交 UNKNOWN 后以原 UUID 查询，两侧缺来源版本仍保留原键', async () => {
  await open()
  const task = withoutSourceVersion(mappedTask())
  await previewInspection(task)
  api.entry.mockRejectedValueOnce(failure(503, 'OPERATIONS_OUTCOME_UNKNOWN'))
  await click('采用计划并保存待检记录')
  const command = api.entry.mock.calls[0]?.[0] as InspectionCommand
  expectUnknown(command)
  api.entryOperation.mockResolvedValueOnce(inspectionReceipt(command, task))
  await click('查询原操作')
  expectUnknown(command)
  expect(api.entryOperation).toHaveBeenCalledExactlyOnceWith(command)
  expect(api.entry).toHaveBeenCalledTimes(1)
})

it('两侧策略引用均缺 version、revision 和 digest 时，直接回执和原键查询均保留 UNKNOWN', async () => {
  await open()
  const resolution = { ...mappedResolution, policy: emptyPolicyRef }
  await previewInspection(mappedTask(), resolution)
  api.entry.mockImplementationOnce(async (command: InspectionCommand) => inspectionReceipt(command, mappedTask(), resolution))
  await click('采用计划并保存待检记录')
  const command = api.entry.mock.calls[0]?.[0] as InspectionCommand
  expectUnknown(command)
  api.entryOperation.mockResolvedValueOnce(inspectionReceipt(command, mappedTask(), resolution))
  await click('查询原操作')
  expectUnknown(command)
  expect(api.entryOperation).toHaveBeenCalledExactlyOnceWith(command)
  expect(api.entry).toHaveBeenCalledTimes(1)
})

it('预览与质检回执均缺来源修订时，直接回执和原键查询均保留 UNKNOWN', async () => {
  await open()
  api.preview.mockResolvedValueOnce(ok({
    workOrderId: id, resolution: mappedResolution, contextStamp: hash, taskContext: mappedTask(),
  }))
  await click('解析本工单的当前策略')
  const incomplete = (command: InspectionCommand) => ok(omit(inspectionReceipt(command, mappedTask()).data, 'sourceRevision'))
  api.entry.mockImplementationOnce(async (command: InspectionCommand) => incomplete(command))
  await click('采用计划并保存待检记录')
  const command = api.entry.mock.calls[0]?.[0] as InspectionCommand
  const original = omit(command, 'expectedSource')
  expectUnknown(original)
  api.entryOperation.mockResolvedValueOnce(incomplete(command))
  await click('查询原操作')
  expectUnknown(original)
  expect(api.entryOperation).toHaveBeenCalledExactlyOnceWith(original)
  expect(api.entry).toHaveBeenCalledTimes(1)
})

it('预览只有映射摘要时，直接回执与原键查询不能按旧质检协议解除原键', async () => {
  await open()
  api.preview.mockResolvedValueOnce(ok({ workOrderId: id, sourceRevision: 4, resolution: mappedResolution, contextStamp: hash }))
  await click('解析本工单的当前策略')
  api.entry.mockImplementationOnce(async (command: InspectionCommand) => inspectionReceipt(command))
  await click('采用计划并保存待检记录')
  const command = api.entry.mock.calls[0]?.[0] as InspectionCommand
  expectUnknown(command)
  expect(command.expectedTaskContext).toBe(hash)
  api.entryOperation.mockResolvedValueOnce(inspectionReceipt(command))
  await click('查询原操作')
  expectUnknown(command)
  expect(api.entryOperation).toHaveBeenCalledExactlyOnceWith(command)
  expect(api.entry).toHaveBeenCalledTimes(1)
})

it('已存版本与预检回包均缺引用字段时，不显示核验通过', async () => {
  api.catalog.mockResolvedValueOnce(ok([{ ...parent, reference: emptyPolicyRef }]))
  await open()
  await click('已批准的旧计划')
  api.validate.mockResolvedValueOnce(ok({ reference: emptyPolicyRef, complete: true, reason: null }))
  await click('核验已保存版本')
  expect(view.text()).toContain('与本次提交不符')
  expect(view.text()).not.toContain('通过当前核验')
})

it('旧存档的来源版本空位不能与不完整回执匹配', async () => {
  await open()
  await previewInspection(mappedTask())
  api.entry.mockRejectedValueOnce(failure(503, 'OPERATIONS_OUTCOME_UNKNOWN'))
  await click('采用计划并保存待检记录')
  const command = api.entry.mock.calls[0]?.[0] as InspectionCommand
  const [old] = saved()
  const fields = JSON.parse(old.intent.taskBasis)
  fields[5] = null
  old.intent.taskBasis = JSON.stringify(fields)
  sessionStorage.setItem('cp6-quality-policy-originals-v1', JSON.stringify([old]))
  await click('刷新质量目录')
  api.entryOperation.mockResolvedValueOnce(inspectionReceipt(command, withoutSourceVersion(mappedTask())))
  await click('查询原操作')
  expectUnknown(command)
  expect(api.entryOperation).toHaveBeenCalledExactlyOnceWith(command)
})

it('策略回执缺修订、结果状态或目录版本时，直接回执和原键查询均保留 UNKNOWN', async () => {
  await open()
  await click('新建检验计划'); await fill()
  api.save.mockImplementationOnce(async (command: PolicyCommand) => {
    const receipt = success(command).data
    return ok({ ...receipt, reference: omit(receipt.reference, 'revision') })
  })
  await click('保存新版本')
  const command = savedCommand(0)
  expectUnknown(command)
  for (const field of ['state', 'catalog'] as const) {
    api.operation.mockResolvedValueOnce(ok(omit(success(command).data, field)))
    await click('查询原操作')
    expectUnknown(command)
  }
  api.operation.mockResolvedValueOnce(success(command))
  await click('查询原操作')
  expect(saved()).toEqual([])
  expect(api.save).toHaveBeenCalledTimes(1)
})

it('质检回执的旧协议可省略映射上下文，两侧齐备的原键仍能解除', async () => {
  await open()
  await previewInspection()
  api.entry.mockRejectedValueOnce(failure(503, 'OPERATIONS_OUTCOME_UNKNOWN'))
  await click('采用计划并保存待检记录')
  const command = api.entry.mock.calls[0]?.[0] as InspectionCommand
  expect(command).not.toHaveProperty('expectedTaskContext')
  expectUnknown(command)
  api.entryOperation.mockResolvedValueOnce(inspectionReceipt(command))
  await click('查询原操作')
  expect(saved()).toEqual([])
  expect(view.emitted('adopted')).toEqual([['QC-D', 'WO-A', null]])
})

it('作用域各段为空时，提交和查询均保留待确认原件', async () => {
  await open()
  await previewInspection(mappedTask())
  api.entry.mockRejectedValueOnce(failure(503, 'OPERATIONS_OUTCOME_UNKNOWN'))
  await click('采用计划并保存待检记录')
  const [original] = saved()
  const context = { environmentId: '', tenantId: '', actorId: '', evidenceMode: '', catalog: 3 }
  api.context.mockResolvedValueOnce(ok(context))
  await click('刷新质量目录')
  await previewInspection(mappedTask())
  await click('采用计划并保存待检记录')
  expect(api.entry).toHaveBeenCalledTimes(1)
  expect(saved()).toEqual([original])

  // 模拟旧客户端已按空段拼接保存的待确认记录，再从页面刷新上下文。
  const old = { ...original, scope: '///' }
  sessionStorage.setItem('cp6-quality-policy-originals-v1', JSON.stringify([old]))
  const recovery = useQualityPolicyRecovery()
  recovery.configure(context)
  await recovery.recover(old, false)
  api.context.mockResolvedValueOnce(ok(context))
  await click('刷新质量目录')
  expect(buttons().some(b => b.text() === '查询原操作')).toBe(false)
  expect(api.entryOperation).not.toHaveBeenCalled()
  expect(saved()).toEqual([old])
})

it('质检录入折叠并重开面板后，旧回执清除新面板的原键并保留新输入', async () => {
  view = mount(Entry, { global: { stubs: { ElCard: true }, directives: { permission: {} }, config: { warnHandler: () => {} } } })
  const details = view.get('details')
  async function toggle(open: boolean) {
    ;(details.element as HTMLDetailsElement).open = open
    await details.trigger('toggle')
    await flushPromises()
  }
  await toggle(true)
  await field('独立质量规格').find('select').setValue('0')
  await flushPromises()
  await click('新建检验计划')
  await fill()
  let finish!: (result: ReturnType<typeof success>) => void
  api.save.mockImplementationOnce(() => new Promise(resolve => { finish = resolve }))
  await click('保存新版本')
  const original = savedCommand(0)
  const first = view.getComponent(View).vm
  await toggle(false)
  expect(view.findComponent(View).exists()).toBe(false)
  await toggle(true)
  expect(view.getComponent(View).vm).not.toBe(first)
  expect(view.text()).toContain(original.operationId)
  await field('独立质量规格').find('select').setValue('0')
  await flushPromises()
  await click('新建豁免依据')
  await field('名称').find('input').setValue('重开后填写的依据')
  expect(buttons().some(button => button.text() === '查询原操作')).toBe(true)
  finish(success(original))
  await flushPromises()
  expect(saved()).toEqual([])
  expect(view.text()).not.toContain(original.operationId)
  expect(buttons().some(button => button.text() === '查询原操作')).toBe(false)
  expect((field('名称').find('input').element as HTMLInputElement).value).toBe('重开后填写的依据')
  expect(api.save).toHaveBeenCalledTimes(1)
  expect(api.context).toHaveBeenCalledTimes(2)
})
