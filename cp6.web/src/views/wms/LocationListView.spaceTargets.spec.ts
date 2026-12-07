import { flushPromises, mount } from '@vue/test-utils'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { AUTH_EPOCH, AUTH_EVENT } from '@/auth/identity'
import http from '@/api/http'
import SpaceTargetCatalogue from './SpaceTargetCatalogue.vue'

vi.mock('@/api/http', () => ({ default: { get: vi.fn() } }))

const warehouseId = 'aaa11111-1111-4111-8111-111111111111'
const siteId = 'aaa22222-2222-4222-8222-222222222222'
const targetId = 'aaa33333-3333-4333-8333-333333333333'
const sourceId = 'aaa44444-4444-4444-8444-444444444444'
const anchorId = 'aaa55555-5555-4555-8555-555555555555'
const definition = {
  warehouseId,
  siteId,
  targetId,
  definition: { owner: 'Main.Wms.SpaceTargetDefinition.v1', id: targetId, version: '2', digest: 'a'.repeat(64) },
  memberIds: [sourceId],
  mappings: [{ sourceLocationId: sourceId.toUpperCase(), binId: sourceId, operationalLocationId: anchorId, mode: 'REUSE_EXISTING' }],
  sourceContract: 'SPACE.LOCATION',
  admissionGrant: false,
}

function render() {
  return mount(SpaceTargetCatalogue, {
    props: { warehouseId },
    global: { stubs: {
      ElButton: { template: '<button><slot /></button>' },
      ElAlert: { props: ['title'], template: '<p role="alert">{{ title }}</p>' },
    } },
  })
}

beforeEach(() => {
  vi.mocked(http.get).mockReset()
  localStorage.clear()
})

describe('库位目录的 SPACE 正式目标', () => {
  it('按值配对源标识，映射歧义时保留整个成员而不选择任一锚', async () => {
    const view = render()
    vi.mocked(http.get).mockResolvedValueOnce({ code: 0, data: [definition] })
    await view.find('button').trigger('click')
    await flushPromises()
    expect(view.text()).toContain(anchorId)
    expect(view.text()).toContain('复用原锚')
    expect(http.get).toHaveBeenCalledWith(`/wms/warehouse/${warehouseId}/space-targets-v1`, { params: { page: 1 } })

    vi.mocked(http.get).mockResolvedValueOnce({ code: 0, data: [{ ...definition, mappings: [...definition.mappings, ...definition.mappings] }] })
    await view.find('button').trigger('click')
    await flushPromises()
    expect(view.text()).toContain(sourceId)
    expect(view.text()).toContain('映射待核实')
    expect(view.text()).not.toContain(anchorId)
    view.unmount()
  })

  it('拒绝缺少定义身份的响应，切换身份后丢弃迟到的原响应', async () => {
    const view = render()
    vi.mocked(http.get).mockResolvedValueOnce({ code: 0, data: [{ ...definition, definition: { version: '2' } }] })
    await view.find('button').trigger('click')
    await flushPromises()
    expect(view.get('[role=alert]').text()).toContain('无法读取')

    let release!: (value: unknown) => void
    vi.mocked(http.get).mockReturnValueOnce(new Promise(resolve => { release = resolve }))
    await view.find('button').trigger('click')
    localStorage.setItem(AUTH_EPOCH, 'changed')
    window.dispatchEvent(new Event(AUTH_EVENT))
    release({ code: 0, data: [definition] })
    await flushPromises()
    expect(view.text()).not.toContain(targetId)
    view.unmount()
  })
})
