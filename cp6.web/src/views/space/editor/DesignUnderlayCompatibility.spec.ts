// @vitest-environment jsdom
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { enableAutoUnmount, flushPromises, shallowMount } from '@vue/test-utils'
import { reactive, ref } from 'vue'
import { AUTH_EVENT } from '@/auth/identity'
import DesignUnderlayView from './DesignUnderlayView.vue'

const { api, lease, scene, rendered, prompt } = vi.hoisted(() => ({
  api: { getVersionCompatibility: vi.fn(), getWarehouseTemplates: vi.fn(), createVersion: vi.fn(), createFloor: vi.fn() },
  lease: { acquire: vi.fn(), release: vi.fn(), takeover: vi.fn(), get: vi.fn(), renew: vi.fn() },
  scene: vi.fn(), rendered: vi.fn(), prompt: vi.fn(),
}))
const version = 'ae000000-0000-0000-0000-000000000001'
const floor = 'be000000-0000-0000-0000-000000000002'
const site = 'ce000000-0000-0000-0000-000000000003'
const route = reactive({ params: { versionId: version, floorLogicalId: floor }, query: {} })
const view = (versionId = version) => ({
  versionId, activeDraftVersionId: versionId, siteId: site, modelId: 'de000000-0000-0000-0000-000000000004',
  creationSource: 'Blank', status: 'Draft', contentRevision: 2, compatibilityCode: 'EDITABLE', freezeState: 'Unfrozen',
})
const owned = (modelVersionId: string, floorLogicalId: string, clientInstanceId: string) => ({
  modelVersionId, floorLogicalId, clientInstanceId, leaseId: crypto.randomUUID(), isOwnedByCurrentActor: true,
  isAvailable: false, expiresAtUtc: new Date(Date.now() + 120000).toISOString(),
})

vi.mock('vue-router', () => ({ useRoute: () => route, useRouter: () => ({}), onBeforeRouteUpdate: vi.fn() }))
vi.mock('vue-i18n', () => ({ useI18n: () => ({ t: (text: string) => text }) }))
vi.mock('element-plus', () => ({ ElMessage: { error: vi.fn(), info: vi.fn() }, ElMessageBox: { prompt } }))
vi.mock('@/api/http', () => ({ default: {} }))
vi.mock('@/space-editor/underlay/decodeUnderlay', () => ({ decodeUnderlay: vi.fn(), releaseDecodedUnderlay: vi.fn() }))
vi.mock('@/api/space/designUnderlay', () => ({ designUnderlayApi: { getScene: scene } }))
vi.mock('@/api/space/designLease', () => ({ designLeaseApi: lease }))
vi.mock('@/api/space/designProject', async original => ({
  ...await original<typeof import('@/api/space/designProject')>(), designProjectApi: api,
}))
vi.mock('@/modules/space-design/coding/masterCommand', () => ({
  useMasterCommand: () => ({
    scope: () => ({ version: route.params.versionId.toLowerCase(), floor: route.params.floorLogicalId.toLowerCase() }),
    ready: ref(true), pending: ref(null), comparison: ref(null), reason: ref(''), notice: ref(''),
    stale: ref(false), synchronized: ref(0),
  }),
}))
vi.mock('@/space-editor/underlay/UnderlayStage', () => ({
  UnderlayStage: class { stage = { on: vi.fn() }; setLayerState = vi.fn(); setViewport = vi.fn(); setContent = vi.fn(); destroy = vi.fn() },
}))
vi.mock('@/modules/space-design/canvas2d/ElementCanvasLayer', () => ({
  ElementCanvasLayer: class { setScene = rendered; setSelected = vi.fn(); setEnabled = vi.fn(); setViewport = vi.fn(); destroy = vi.fn() },
}))
vi.mock('@/modules/space-design/cad-review/CadIssueOverlayLayer', () => ({
  CadIssueOverlayLayer: class { setViewport = vi.fn(); clear = vi.fn(); destroy = vi.fn() },
}))
vi.mock('@/modules/space-design/canvas2d/ElementRedrawOverlayLayer', () => ({
  ElementRedrawOverlayLayer: class { setViewport = vi.fn(); clear = vi.fn(); destroy = vi.fn() },
}))

function resize(width: number) {
  Object.defineProperty(window, 'innerWidth', { configurable: true, value: width })
  window.dispatchEvent(new Event('resize'))
}
function openEditor() {
  return shallowMount(DesignUnderlayView, { global: {
    directives: { permission: () => {}, loading: () => {} },
    stubs: { ElButton: true, ElInputNumber: true, SpaceMasterReview: { template: '<div />', methods: { close: vi.fn() } } },
  } })
}
enableAutoUnmount(afterEach)
afterEach(() => { vi.unstubAllGlobals(); vi.useRealTimers() })
describe('直达设计工作台的版本兼容保护', () => {
  beforeEach(() => {
    vi.resetAllMocks()
    vi.stubGlobal('ResizeObserver', class { observe() {} disconnect() {} })
    resize(1440)
    route.params = { versionId: version.toUpperCase(), floorLogicalId: floor }
    scene.mockImplementation(async (id: string, logicalId: string) => ({
      modelVersionId: id.toLowerCase(), siteId: site, versionStatus: 'Draft', contentRevision: 2,
      floor: { revisionNumber: 1, revision: { logicalId }, name: '可见楼层' },
    }))
    api.getWarehouseTemplates.mockResolvedValue([])
    api.getVersionCompatibility.mockImplementation(async (id: string) => view(id.toLowerCase()))
    lease.acquire.mockImplementation(async (...args: Parameters<typeof owned>) => owned(...args))
    lease.release.mockResolvedValue({})
    prompt.mockResolvedValue({ value: '模拟接管' })
  })

  it.each(['FrozenSourceVersion', 'SourceStopSuccessor', '未知', ''])('来源 %s 保留场景且不取租约', async source => {
    api.getVersionCompatibility.mockResolvedValue({ ...view(), creationSource: source })
    const wrapper = openEditor()
    await flushPromises()
    expect(rendered).toHaveBeenCalledWith(expect.objectContaining({ modelVersionId: version }))
    expect(wrapper.text()).toContain('只读')
    expect(wrapper.get('button.publish').attributes('disabled')).toBeDefined()
    expect(lease.acquire).not.toHaveBeenCalled()
    expect(lease.takeover).not.toHaveBeenCalled()
    expect(api.createVersion).not.toHaveBeenCalled()
    expect(api.createFloor).not.toHaveBeenCalled()
  })

  it.each([true, false])('换版后忽略迟到的兼容回包，成功为 %s', async success => {
    let settle!: () => void
    api.getVersionCompatibility.mockReturnValueOnce(new Promise((resolve, reject) => {
      settle = () => success ? resolve(view()) : reject(new Error('旧请求'))
    }))
    const wrapper = openEditor()
    await flushPromises()
    expect(lease.acquire).not.toHaveBeenCalled()
    route.params.versionId = crypto.randomUUID()
    await flushPromises()
    expect(lease.acquire).toHaveBeenCalledTimes(1)
    settle()
    await flushPromises()
    expect(lease.acquire).toHaveBeenCalledTimes(1)
    expect(wrapper.get('button.publish').attributes('disabled')).toBeUndefined()
  })

  it('恢复宽屏重查冻结，失败时保持只读，手动刷新不沿用旧结论', async () => {
    const wrapper = openEditor()
    await flushPromises()
    expect(lease.acquire).toHaveBeenCalledTimes(1)
    resize(900)
    await flushPromises()
    api.getVersionCompatibility.mockRejectedValueOnce(new Error('模拟失效'))
    resize(1440)
    await flushPromises()
    expect(wrapper.text()).toContain('只读')
    expect(lease.acquire).toHaveBeenCalledTimes(1)
    api.getVersionCompatibility.mockResolvedValue({ ...view(), freezeState: 'Frozen', compatibilityCode: 'SOURCE_VERSION_FROZEN' })
    await wrapper.get('[data-testid="retry-compatibility"]').trigger('click')
    await flushPromises()
    expect(wrapper.text()).toContain('冻结')
    expect(lease.acquire).toHaveBeenCalledTimes(1)
  })

  it('切换身份时撤销在途租约，迟到成功不能恢复编辑', async () => {
    let settle!: () => void
    lease.acquire.mockImplementationOnce((...args: Parameters<typeof owned>) => new Promise(resolve => {
      settle = () => resolve(owned(...args))
    }))
    const wrapper = openEditor()
    await flushPromises()
    api.getVersionCompatibility.mockResolvedValue({ ...view(), freezeState: 'Unknown' })
    window.dispatchEvent(new Event(AUTH_EVENT))
    await flushPromises()
    settle()
    await flushPromises()
    expect(wrapper.get('button.publish').attributes('disabled')).toBeDefined()
    expect(wrapper.text()).toContain('只读')
    expect(lease.acquire).toHaveBeenCalledTimes(1)
  })

  it.each(['刷新并等待', '申请接管'])('点击%s必须重新核对版本再取租约', async label => {
    lease.acquire.mockRejectedValueOnce({ isAxiosError: true, response: { data: { code: 'SPACE_EDIT_LEASE_HELD' } } })
    lease.get.mockResolvedValue({ modelVersionId: version, floorLogicalId: floor })
    const wrapper = openEditor()
    await flushPromises()
    api.getVersionCompatibility.mockResolvedValue({ ...view(), contentRevision: 3 })
    await wrapper.findAll('button').find(button => button.text() === label)!.trigger('click')
    await flushPromises()
    expect(lease.acquire).toHaveBeenCalledTimes(1)
    expect(lease.takeover).not.toHaveBeenCalled()
    expect(wrapper.text()).toContain('只读')
  })

  it('续租前发现冻结，停止续租和编辑并保留场景', async () => {
    vi.useFakeTimers({ toFake: ['setInterval', 'clearInterval', 'setTimeout', 'clearTimeout', 'Date'] })
    const wrapper = openEditor()
    await flushPromises()
    expect(wrapper.get('button.publish').attributes('disabled')).toBeUndefined()
    api.getVersionCompatibility.mockResolvedValue({ ...view(), freezeState: 'Frozen', compatibilityCode: 'SOURCE_VERSION_FROZEN' })
    await vi.advanceTimersByTimeAsync(30000)
    await flushPromises()
    expect(wrapper.text()).toContain('冻结')
    expect(wrapper.get('button.publish').attributes('disabled')).toBeDefined()
    expect(lease.renew).not.toHaveBeenCalled()
    expect(lease.release).toHaveBeenCalledTimes(1)
    expect(rendered).toHaveBeenLastCalledWith(expect.objectContaining({ modelVersionId: version }))
  })

  it.each(['expired', 'wrong-floor', 'wrong-client', 'missing'])('租约失效或不匹配时拒绝解锁，场景为 %s', async mode => {
    lease.acquire.mockImplementationOnce(async (...args: Parameters<typeof owned>) => {
      const result = owned(...args)
      if (mode === 'expired') result.expiresAtUtc = new Date(0).toISOString()
      if (mode === 'wrong-floor') result.floorLogicalId = crypto.randomUUID()
      if (mode === 'wrong-client') result.clientInstanceId = crypto.randomUUID()
      if (mode === 'missing') Reflect.deleteProperty(result, 'leaseId')
      return result
    })
    const wrapper = openEditor()
    await flushPromises()
    expect(wrapper.get('button.publish').attributes('disabled')).toBeDefined()
    expect(wrapper.text()).toContain('只读')
    await wrapper.get('[data-testid="retry-compatibility"]').trigger('click')
    await flushPromises()
    expect(api.getVersionCompatibility).toHaveBeenCalledTimes(2)
    expect(wrapper.get('button.publish').attributes('disabled')).toBeUndefined()
  })

  it('切换楼层后旧租约失败不能撤下新租约', async () => {
    let reject!: (error: Error) => void
    lease.acquire.mockReturnValueOnce(new Promise((_, fail) => { reject = fail }))
    const wrapper = openEditor()
    await flushPromises()
    route.params.floorLogicalId = crypto.randomUUID()
    await flushPromises()
    reject(new Error('旧楼层失败'))
    await flushPromises()
    expect(lease.acquire).toHaveBeenCalledTimes(2)
    expect(wrapper.get('button.publish').attributes('disabled')).toBeUndefined()
  })

  it('租约同时声称可用和本人持有时仍保持只读', async () => {
    lease.acquire.mockImplementationOnce(async (...args: Parameters<typeof owned>) => ({ ...owned(...args), isAvailable: true }))
    const wrapper = openEditor()
    await flushPromises()
    expect(wrapper.get('button.publish').attributes('disabled')).toBeDefined()
    expect(wrapper.text()).toContain('只读')
  })
})
