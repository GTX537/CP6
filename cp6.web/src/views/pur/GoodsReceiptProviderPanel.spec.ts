import { flushPromises, shallowMount } from '@vue/test-utils'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { grProviderApi, matchGrProviderCommand, type GrProviderPending } from '@/api/pur/goodsReceiptProvider'
import { AUTH_EPOCH, AUTH_EVENT } from '@/auth/identity'
import GoodsReceiptProviderPanel from './GoodsReceiptProviderPanel.vue'

vi.mock('@/api/http', () => ({ default: {} }))
vi.mock('vue-i18n', () => ({ useI18n: () => ({ t: (value: string) => value }) }))

const key = 'de49fdd4-5999-4fa2-9297-efb287332a43'
const id = '8b63a18a-a716-4153-874c-195736802252'
const arrivalId = 'd35db4c1-d16e-424a-b127-87f210ce02d2'
const revision = '0bc9881e-231a-4d65-a45a-a8ca8e3ba7f0'
const pending: GrProviderPending = { stamp: '测试身份', key, kind: 'RECEIPT', body: { arrivalId, poRevisionId: revision, lines: [] } }
const original = { id, arrivalId, poRevisionId: revision }
const response = { requestKey: key, kind: 'RECEIPT', state: 'COMMITTED', resourceId: id, original }
const storage = 'cp6_gr_provider_original_v1'

const open = () => shallowMount(GoodsReceiptProviderPanel, {
  global: { directives: { permission: {} }, config: { warnHandler: () => {} }, stubs: { ElTable: true, ElTableColumn: true } },
})

const action = (panel: ReturnType<typeof open>, label: string) =>
  panel.findAll('el-button, el-button-stub, button').find(item => item.text() === label)

async function fillArrival(panel: ReturnType<typeof open>, po = id) {
  const inputs = panel.findAll('fieldset input')
  for (const [index, value] of [po, '模拟到货签发方', '到货原件1', '1', 'a'.repeat(64)].entries())
    await inputs[index]!.setValue(value)
  await panel.findAll('form')[1]!.trigger('submit')
  await flushPromises()
}

afterEach(() => {
  vi.restoreAllMocks()
  sessionStorage.clear()
  localStorage.clear()
})

describe('采购收货原回执匹配', () => {
  it('按 UUID 值匹配当前请求和原件', () => {
    expect(matchGrProviderCommand({ ...response, requestKey: key.toUpperCase() }, pending)).toBe(true)
  })

  it('双侧缺失、单侧缺失或原型继承的字段均不能完成恢复', () => {
    const incomplete = { ...pending, body: { arrivalId, lines: [] } } as unknown as GrProviderPending
    const missing = { ...response, original: { id, arrivalId } }
    expect(matchGrProviderCommand(missing, incomplete)).toBe(false)
    expect(matchGrProviderCommand(response, incomplete)).toBe(false)
    expect(matchGrProviderCommand(missing, pending)).toBe(false)
    expect(matchGrProviderCommand({ ...response, original: Object.assign(Object.create({ poRevisionId: revision }), { id, arrivalId }) },
      pending)).toBe(false)
  })

  it('旧意图、其他对象或未确定结果不清除原请求', () => {
    expect(matchGrProviderCommand({ ...response, requestKey: arrivalId }, pending)).toBe(false)
    expect(matchGrProviderCommand({ ...response, original: { ...original, id: arrivalId } }, pending)).toBe(false)
    expect(matchGrProviderCommand({ ...response, state: 'UNKNOWN' }, pending)).toBe(false)
  })

  it('失去写响应后重开面板按原键查询，匹配已提交结果后清除存档', async () => {
    vi.spyOn(grProviderApi, 'scope').mockResolvedValue({ tenantId: arrivalId, actorId: id })
    const sent = vi.spyOn(grProviderApi, 'submit').mockRejectedValue(new Error('模拟回包丢失'))
    const first = open()
    await fillArrival(first)
    const original = sent.mock.calls[0]![0]
    expect(JSON.parse(sessionStorage.getItem(storage)!)).toEqual(original)
    first.unmount()
    const query = vi.spyOn(grProviderApi, 'command').mockResolvedValue({
      requestKey: original.key, kind: 'ARRIVAL', resourceId: arrivalId, state: 'COMMITTED',
      original: { id: arrivalId, poId: id },
    })
    const reopened = open()
    await flushPromises()
    expect(query).toHaveBeenCalledWith(original.key)
    expect(sent).toHaveBeenCalledTimes(1)
    expect(sessionStorage.getItem(storage)).toBeNull()
    reopened.unmount()
  })

  it('回滚后重开可重试同键同体，再次失去回包后只能查询原键', async () => {
    vi.spyOn(grProviderApi, 'scope').mockResolvedValue({ tenantId: arrivalId, actorId: id })
    const sent = vi.spyOn(grProviderApi, 'submit')
      .mockRejectedValueOnce({ response: { status: 503, data: { message: 'TECHNICAL_RETRY' } } })
      .mockRejectedValueOnce(new Error('模拟重试回包丢失'))
    const query = vi.spyOn(grProviderApi, 'command').mockRejectedValue({ response: { status: 404 } })
    const first = open()
    await fillArrival(first)
    const original = sent.mock.calls[0]![0]
    first.unmount()
    const reopened = open()
    await flushPromises()
    expect(query).toHaveBeenCalledWith(original.key)
    const retry = action(reopened, '按原请求重试')
    expect(retry).toBeDefined()
    await retry!.trigger('click')
    await flushPromises()
    const replay = sent.mock.calls[1]![0]
    expect(replay.key).toBe(original.key)
    expect(replay.body).toEqual(original.body)
    reopened.unmount()
    const unknown = open()
    await flushPromises()
    expect(action(unknown, '按原请求重试')).toBeUndefined()
    expect(action(unknown, '修改已回滚请求')).toBeUndefined()
    expect(query).toHaveBeenLastCalledWith(original.key)
    expect(sent).toHaveBeenCalledTimes(2)
    unknown.unmount()
  })

  it('明确放弃已回滚请求后，改稿以新键提交', async () => {
    vi.spyOn(grProviderApi, 'scope').mockResolvedValue({ tenantId: arrivalId, actorId: id })
    const sent = vi.spyOn(grProviderApi, 'submit')
      .mockRejectedValueOnce({ response: { status: 503, data: { message: 'TECHNICAL_RETRY' } } })
      .mockRejectedValueOnce(new Error('模拟回包丢失'))
    const panel = open()
    await fillArrival(panel)
    const abandon = action(panel, '修改已回滚请求')
    expect(abandon).toBeDefined()
    await abandon!.trigger('click')
    expect(sessionStorage.getItem(storage)).toBeNull()
    await fillArrival(panel, arrivalId)
    expect(sent.mock.calls[1]![0].key).not.toBe(sent.mock.calls[0]![0].key)
    expect(sent.mock.calls[1]![0].body).toMatchObject({ poId: arrivalId })
    panel.unmount()
  })

  it('切换身份作废在途回包并丢弃当前身份的旧存档', async () => {
    vi.spyOn(grProviderApi, 'scope').mockResolvedValue({ tenantId: arrivalId, actorId: id })
    let reply: ((value: Awaited<ReturnType<typeof grProviderApi.submit>>) => void) | undefined
    const sent = vi.spyOn(grProviderApi, 'submit').mockImplementation(() => new Promise(resolve => { reply = resolve }))
    const panel = open()
    await fillArrival(panel)
    const original = sent.mock.calls[0]![0]
    expect(sessionStorage.getItem(storage)).toBeTruthy()
    localStorage.setItem(AUTH_EPOCH, '另一个会话')
    window.dispatchEvent(new Event(AUTH_EVENT))
    expect(sessionStorage.getItem(storage)).toBeNull()
    reply?.({ requestKey: original.key, kind: 'ARRIVAL', resourceId: arrivalId, state: 'COMMITTED', original: { id: arrivalId, poId: id } })
    await flushPromises()
    expect(panel.text()).not.toContain('已取得原请求结果')
    panel.unmount()
  })
})
