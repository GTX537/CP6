import { flushPromises, mount } from '@vue/test-utils'
import { createI18n } from 'vue-i18n'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { webcrypto } from 'node:crypto'
import { AUTH_EVENT } from '@/auth/identity'
import ReservationPanel from './ReservationPanel.vue'
import { matchesReference, sameIdentifier } from './reservationDesk'

const api = vi.hoisted(() => ({ send: vi.fn(), get: vi.fn() }))
vi.mock('@/api/wms/reservations', () => ({ reservationApi: api }))
const proof = { owner: 'SALES', id: 'H17', version: '1', digest: 'a'.repeat(64) }
const requestId = 'aa000000-0000-4000-8000-000000000009'
const source = { producer: 'SALES', reservationRequestId: 'R-01', mode: 'BACKED_ONLY', requestedBaseQuantity: '30' }
const original = { requestId, source, sourceRef: proof, state: 'REGISTERED', reservationId: null }
let view: ReturnType<typeof mount>
function render() {
  view = mount(ReservationPanel, { attachTo:document.body, global: { plugins: [createI18n({ legacy: false, locale: 'zh-CN' })] } })
}
async function loadSource() {
  for (const [key, value] of Object.entries(proof)) await view.get('[data-field="'+key+'"]').setValue(value)
  api.send.mockResolvedValueOnce({ reference: proof, request: source, canRegister: true })
  await view.get('[data-op="source"]').trigger('click')
  await flushPromises()
}
beforeEach(() => { vi.stubGlobal('crypto',webcrypto); sessionStorage.clear(); vi.resetAllMocks(); render() })
afterEach(() => { view.unmount(); sessionStorage.clear(); vi.unstubAllGlobals() })

describe('预留工作区', () => {
  it('登记在途重挂载后只查原键，身份切换丢弃恢复记录', async () => {
    await loadSource()
    let complete!: (r: unknown) => void
    api.send.mockReturnValueOnce(new Promise(resolve => { complete = resolve }))
    await view.get('[data-op="register"]').trigger('click')
    await flushPromises()
    await vi.waitFor(()=>expect(api.send.mock.calls.at(-1)?.[0]).toBe('requests'))
    view.unmount()
    render()
    expect(view.find('[data-op="register"]').exists()).toBe(false)
    api.send.mockResolvedValueOnce(original)
    await view.get('[data-op="recover"]').trigger('click')
    await flushPromises()
    expect(api.send.mock.calls.at(-1)?.[0]).toBe('requests/lookup')
    complete({ ...original, requestId: crypto.randomUUID() })
    await flushPromises()
    expect(view.text()).toContain(requestId)
    localStorage.setItem('userName', 'changed')
    window.dispatchEvent(new Event(AUTH_EVENT))
    expect(sessionStorage.getItem('cp6.rsv.unknown.v1')).toBeNull()
    await flushPromises()
    expect(view.text()).not.toContain(requestId)
  })
  it('明确技术回滚允许同键同体重试，编辑来源废弃旧键', async () => {
    await loadSource()
    api.send.mockRejectedValueOnce({response:{status:503,data:{code:'TECHNICAL_RETRY',commitKnowledge:'NO_NEW_EFFECT'}}})
    await view.get('[data-op="register"]').trigger('click')
    await flushPromises()
    await vi.waitFor(()=>expect(view.find('[data-op="retry"]').exists()).toBe(true))
    const first = api.send.mock.calls.at(-1)
    api.send.mockResolvedValueOnce(original)
    await view.get('[data-op="retry"]').trigger('click')
    await flushPromises()
    await vi.waitFor(()=>expect(view.text()).toContain(requestId))
    expect(api.send.mock.calls.at(-1)).toEqual(first)
    await view.get('[data-op="reset"]').trigger('click')
    await loadSource()
    api.send.mockResolvedValueOnce(original)
    await view.get('[data-op="register"]').trigger('click')
    await flushPromises()
    await vi.waitFor(()=>expect(view.text()).toContain(requestId))
    expect(api.send.mock.calls.at(-1)?.[2]).not.toBe(first?.[2])
  })
  it('忽略已切来源的迟到结果', async () => {
    let finish!: (r: unknown) => void
    api.send.mockReturnValueOnce(new Promise(resolve => { finish=resolve }))
    await loadSource()
    await view.get('[data-field="id"]').setValue('H18')
    finish({reference:proof,request:source,canRegister:true})
    await flushPromises()
    expect(view.find('[data-op="register"]').exists()).toBe(false)
  })
  it('引用字段两侧同缺、单侧缺、错 Owner 和非有限数均拒绝，UUID 按值比较', () => {
    for (const name of Object.keys(proof)) {
      const incomplete: Record<string,unknown> = {...proof}
      delete incomplete[name]
      expect(matchesReference(incomplete,incomplete)).toBe(false)
      expect(matchesReference(proof,incomplete)).toBe(false)
      expect(matchesReference(incomplete,proof)).toBe(false)
      for (const bad of [null, '', undefined, Infinity]) expect(matchesReference({...proof,[name]:bad},{...proof,[name]:bad})).toBe(false)
    }
    expect(matchesReference(proof,{...proof,owner:'OTHER'})).toBe(false)
    expect(sameIdentifier(requestId,requestId.toUpperCase())).toBe(true)
    expect(sameIdentifier(undefined,undefined)).toBe(false)
  })
})
