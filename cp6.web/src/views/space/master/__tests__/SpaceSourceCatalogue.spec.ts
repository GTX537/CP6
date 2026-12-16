import { flushPromises, mount } from '@vue/test-utils'
import { createI18n } from 'vue-i18n'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import http from '@/api/http'
import { sameApproval, type Source } from '@/types/space/sourceIdentity'
import { AUTH_EPOCH, AUTH_EVENT } from '@/auth/identity'
import SpaceSiteView from '../SpaceSiteView.vue'

vi.mock('vue-router', () => ({ useRouter: () => ({ push: vi.fn() }) }))
vi.mock('@/api/http', () => ({ default: { get: vi.fn() } }))
const site = 'aa000000-1111-4444-8888-111111111111'
const second = 'bb000000-1111-4444-8888-111111111111'
const source = 'cc000000-1111-4444-8888-111111111111'
const anchor = 'dd000000-1111-4444-8888-111111111111'
const row = {
  site: { owner: 'Main.Space.PhysicalSiteIdentity.v1', id: site, version: '2', digest: 'b'.repeat(64) }, tenantId: anchor, itemDigest: 'c'.repeat(64),
  sourceLocationId: source, floorId: second, floorCode: 'F1', locationCode: 'X'.repeat(31),
  publishVersion: '42', status: 1, nativeEtag: 'AQIDBAUGBwg=', sourceLocationRevision: null,
  publicationEligible: false, mappingState: 'MAPPING_UNPROVEN', mapping: null,
}
const mapping = {
  warehouseId: second, targetId: site, sourceLocationId: source.toUpperCase(), binId: source,
  operationalLocationId: anchor, mode: 'REUSE_EXISTING',
  decision: { owner: 'Main.Wms.SpaceTargetMapping.v1', id: second, version: '1', digest: 'a'.repeat(64) },
}
const pinned = { ...row, sourceLocationRevision: '9223372036854775807', mappingState: 'RECORDED', mapping }
function directory(item: object, siteId = site) {
  return { code: 0, data: {
    siteId, siteCode: 'S1', legacyWarehouseCode: 'S1', warehouseOrigin: 'SITE_CODE_FALLBACK',
    warehouseCd: null, page: 1, hasMore: false, items: [item],
  } }
}
async function render() {
  vi.mocked(http.get).mockResolvedValueOnce({ code: 0, data: [
    { id: site.toUpperCase(), siteCode: 'S1', siteName: '旧站点', enable: true },
    { id: second, siteCode: 'S2', siteName: '新站点', enable: true },
  ] })
  const i18n = createI18n({ legacy: false, locale: 'zh-CN', missingWarn: false, fallbackWarn: false, messages: {} })
  const view = mount(SpaceSiteView, { global: { plugins: [i18n], directives: { permission: () => {} } } })
  await flushPromises()
  return view
}

beforeEach(() => {
  vi.mocked(http.get).mockReset()
  localStorage.clear()
})

describe('站点页的位置来源与正式映射', () => {
  it('保留旧回退和长码，未知映射只读且不查全仓', async () => {
    const view = await render()
    vi.mocked(http.get).mockResolvedValueOnce(directory(row))
    await view.get('.el-table__row [data-source-catalogue]').trigger('click')
    await flushPromises()
    expect(http.get).toHaveBeenCalledTimes(2)
    expect(http.get).toHaveBeenLastCalledWith(`/space/site/${site}/source-identities-v1`, { params: { page: 1 } })
    expect(view.text()).toContain('旧规则回退')
    expect(view.text()).toContain(row.locationCode)
    expect(view.text()).toContain('映射未证')
    expect(view.text()).toContain('需 WMS 批准')
    view.unmount()
  })

  it('UUID 按值匹配，最大修订不经过浮点数，缺字段和错站点拒绝展示', async () => {
    const view = await render()
    const open = view.get('.el-table__row [data-source-catalogue]')
    vi.mocked(http.get).mockResolvedValueOnce(directory(pinned))
    await open.trigger('click')
    await flushPromises()
    expect(view.text()).toContain(anchor)
    expect(view.text()).toContain('9223372036854775807')
    for (const broken of [
      directory(pinned, second),
      directory({ ...pinned, sourceLocationId: undefined, mapping: { ...mapping, sourceLocationId: undefined } }),
      directory({ ...pinned, mapping: { ...mapping, binId: undefined } }),
      directory({ ...pinned, mapping: { ...mapping, decision: { ...mapping.decision, digest: '' } } }),
      directory({ ...pinned, sourceLocationRevision: '9223372036854775808' }),
      directory({ ...pinned, mapping: { ...mapping, sourceLocationId: second } }),
    ]) {
      vi.mocked(http.get).mockResolvedValueOnce(broken)
      await open.trigger('click')
      await flushPromises()
      expect(view.text()).not.toContain(anchor)
      expect(view.text()).toContain('无法读取')
    }
    view.unmount()
  })

  it('切站点丢弃迟到失败，切身份后不再展示迟到成功', async () => {
    const view = await render()
    const buttons = view.findAll('.el-table__row [data-source-catalogue]')
    expect(buttons).toHaveLength(2)
    let fail!: () => void
    vi.mocked(http.get).mockImplementationOnce(() => new Promise((_, reject) => { fail = () => reject(new Error()) }))
    await buttons[0]!.trigger('click')
    vi.mocked(http.get).mockResolvedValueOnce(directory({ ...row, site: { ...row.site, id: second } }, second))
    await buttons[1]!.trigger('click')
    await flushPromises()
    fail()
    await flushPromises()
    expect(view.text()).toContain(row.locationCode)
    expect(view.text()).not.toContain('无法读取')
    let release!: () => void
    vi.mocked(http.get).mockImplementationOnce(() => new Promise(resolve => { release = () => resolve(directory(pinned)) }))
    await buttons[0]!.trigger('click')
    localStorage.setItem(AUTH_EPOCH, 'changed')
    window.dispatchEvent(new Event(AUTH_EVENT))
    release()
    await flushPromises()
    expect(view.text()).not.toContain(anchor)
    expect(view.text()).not.toContain(row.locationCode)
    view.unmount()
  })

  it.each(['owner', 'id', 'version', 'digest'] as const)('Site 引用 %s 必须为双方自有且有效的字段', field => {
    const original = pinned as Source
    const missing: Partial<Source['site']> = { ...row.site }
    delete missing[field]
    const inherited = Object.assign(Object.create({ [field]: row.site[field] }), missing)
    const wrong = { owner: mapping.decision.owner, id: second, version: '3', digest: 'd'.repeat(64) }
    for (const siteRef of [missing, inherited, ...['', null, undefined].map(value => ({ ...row.site, [field]: value }))]) {
      const broken = { ...original, site: siteRef } as Source
      expect(sameApproval(broken, original, site)).toBe(false)
      expect(sameApproval(original, broken, site)).toBe(false)
      expect(sameApproval(broken, broken, site)).toBe(false)
    }
    const different = { ...original, site: { ...row.site, [field]: wrong[field] } }
    expect(sameApproval(original, different, site)).toBe(false)
    expect(sameApproval(different, original, site)).toBe(false)
    if (field === 'owner') expect(sameApproval(different, different, site)).toBe(false)
  })

  it('目录和复核都拒绝缺失、空值及错误的物理站点 Owner，清除旧决定', async () => {
    const view = await render()
    const open = view.get('.el-table__row [data-source-catalogue]')
    const { id, version, digest } = row.site
    const missing = { id, version, digest }
    for (const siteRef of [missing, ...['', null, mapping.decision.owner].map(owner => ({ ...missing, owner }))]) {
      const broken = { ...pinned, site: siteRef }
      vi.mocked(http.get).mockResolvedValueOnce(directory(broken))
      await open.trigger('click')
      await flushPromises()
      expect(view.text()).toContain('无法读取')
      expect(view.text()).not.toContain(anchor)
      expect(view.find('article el-button').exists()).toBe(false)
      vi.mocked(http.get).mockResolvedValueOnce(directory(pinned))
      await open.trigger('click')
      await flushPromises()
      vi.mocked(http.get).mockResolvedValueOnce({ code: 0, data: broken })
      await view.get('article el-button').trigger('click')
      await flushPromises()
      expect(view.text()).toContain('无法读取原修订')
      expect(view.text()).not.toContain('当前决定与原件一致')
      expect(view.text()).not.toContain(anchor)
    }
    view.unmount()
  })

  it('切站点后，迟到的复核成功或拒绝均不覆盖新目录', async () => {
    const view = await render()
    const buttons = view.findAll('.el-table__row [data-source-catalogue]')
    for (const success of [true, false]) {
      vi.mocked(http.get).mockResolvedValueOnce(directory(pinned))
      await buttons[0]!.trigger('click')
      await flushPromises()
      let finish!: () => void
      vi.mocked(http.get).mockImplementationOnce(() => new Promise((resolve, reject) => {
        finish = () => success ? resolve({ code: 0, data: pinned }) : reject(new Error())
      }))
      await view.get('article el-button').trigger('click')
      vi.mocked(http.get).mockResolvedValueOnce(directory({ ...row, site: { ...row.site, id: second } }, second))
      await buttons[1]!.trigger('click')
      await flushPromises()
      finish()
      await flushPromises()
      expect(view.text()).toContain('映射未证')
      expect(view.text()).not.toContain('无法读取原修订')
      expect(view.text()).not.toContain('当前决定与原件一致')
      expect(view.text()).not.toContain(anchor)
    }
    view.unmount()
  })

  it('复核只接受同租户、同修订和同一批准决定，过期时不标为当前', async () => {
    const view = await render()
    const open = view.get('.el-table__row [data-source-catalogue]')
    async function verify(result: object) {
      vi.mocked(http.get).mockResolvedValueOnce(directory(pinned))
      await open.trigger('click')
      await flushPromises()
      vi.mocked(http.get).mockResolvedValueOnce({ code: 0, data: result })
      await view.get('article el-button').trigger('click')
      await flushPromises()
      expect(http.get).toHaveBeenLastCalledWith(`/space/site/${site}/source-identities-v1/${source}/revisions/9223372036854775807`)
    }
    await verify({ ...pinned, mappingState: 'STALE' })
    expect(view.text()).toContain('原件已过期')
    expect(view.text()).not.toContain('当前决定与原件一致')
    await verify(pinned)
    expect(view.text()).toContain('当前决定与原件一致')
    for (const mismatch of [
      { ...pinned, tenantId: second }, { ...pinned, sourceLocationRevision: '7' },
      { ...pinned, mapping: { ...mapping, operationalLocationId: second } },
      { ...pinned, mapping: { ...mapping, decision: { ...mapping.decision, version: '2' } } },
    ]) {
      await verify(mismatch)
      expect(view.text()).toContain('无法读取原修订')
      expect(view.text()).not.toContain(anchor)
    }
    view.unmount()
  })
})
