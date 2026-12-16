import { chromium, expect as checks } from '@playwright/test'
import { createServer } from 'vite'
import { realpath, writeFile } from 'node:fs/promises'
import path from 'node:path'

// 由隔离 PG 夹具启动真实 Main。只记录路由、状态、断言和测试截图。
const output = process.env.CP6_OA_BROWSER_RESULTS
const tenant = process.env.CP6_OA_BROWSER_TENANT
const target = new URL(process.env.CP6_OA_BROWSER_API)
const port = Number(process.env.CP6_ASSET_BROWSER_PORT ?? process.env.CP6_TEST_OWNED_HTTP_PORTS?.split('-').at(-1) ?? 0)
const machine = process.env.CP6_ASSET_MACHINE
const center = process.env.CP6_ASSET_CENTER
const denied = process.env.CP6_ASSET_CASE === 'denied'
if (!output || !tenant || !machine || !center || !Number.isInteger(port) || target.hostname !== '127.0.0.1')
  throw new Error('需要本机隔离夹具及专用端口。')
const expect = checks.configure({ timeout: 30000 })
const endpoint = '/api/fin/asset-draft/v1/card/precheck'
const requests = []
const steps = []
let phase = '启动'
let browser
let server
let page
try {
  server = await createServer({
    root: process.cwd(), envDir: false, cacheDir: path.join(output, 'cache'), logLevel: 'silent',
    server: { host: '127.0.0.1', port, strictPort: true, fs: { allow: [process.cwd(), await realpath('node_modules')] } },
  })
  await server.listen()
  const webPort = server.httpServer.address().port
  const origin = 'http://127.0.0.1:' + webPort
  browser = await chromium.launch({ channel: 'chrome', headless: true })
  const profile = await browser.newContext({ locale: 'zh-CN', viewport: { width: 1540, height: 1080 } })
  await profile.addInitScript(() => { localStorage.setItem('lang', 'zh-CN') })
  page = await profile.newPage()
  page.setDefaultTimeout(45000)
  page.on('response', response => {
    const url = new URL(response.url())
    if ([endpoint, '/api/fin/center/owner-v1/options', '/api/fin/asset-category'].includes(url.pathname))
      requests.push({ path: url.pathname, status: response.status() })
  })
  phase = '隔离用户登录'
  await page.goto(origin + '/login', { waitUntil: 'domcontentloaded', timeout: 90000 })
  await page.locator('.tenant-change').click()
  await page.locator('input[autocomplete=organization]').fill(tenant)
  await page.locator('input[autocomplete=username]').fill(process.env.CP6_ASSET_USER)
  await page.locator('.auth-form input[type=password]').fill(process.env.CP6_ASSET_ONCE)
  await page.locator('.auth-form button[type=submit]').click()
  await page.waitForURL(url => url.pathname !== '/login', { timeout: 90000 })
  // 首次导航也会广播授权变更，面板按合同作废在途观察。先等真实导航准备就绪。
  phase = '等待首轮工作区授权'
  await page.addInitScript(() => {
    window.addEventListener('cp6-workspace-authority-changed', () => { window.assetNavigationReady = true }, { once: true })
  })
  await page.goto(origin + '/fin/asset-card', { waitUntil: 'domcontentloaded' })
  await page.waitForFunction(() => window.assetNavigationReady === true)
  phase = '打开卡片台账'
  const panel = page.locator('.asset-card .draft')
  await panel.locator('[data-asset=open]').click()
  const book = panel.locator('[name=book]')
  const status = panel.getByRole('status')
  const submit = panel.locator('[data-asset=check]')
  const screen = name => page.screenshot({ path: path.join(output, name + '.png'), fullPage: true })
  phase = '选择账套'
  await book.selectOption({ label: 'SIM-LEGAL / SIM-BOOK' })
  phase = '选择类别'
  await panel.locator('[name=category]').selectOption({ label: 'SIM-FA · 模拟设备' })
  phase = '填写卡片参数'
  await panel.locator('[name=originalValue]').fill('100.00000001')
  await panel.getByLabel('币种').fill('CNY')
  await panel.getByLabel('取得日期').fill('2026-01-31')
  await panel.locator('[name=method]').selectOption('INHERIT')
  await panel.getByLabel('寿命来源').selectOption('INHERIT')
  await panel.locator('[name=salvageMode]').selectOption('RATE')
  await panel.locator('[name=salvage]').fill('0')
  await panel.getByLabel('机器 ID').fill(machine)
  const date = panel.getByLabel('映射有效日')
  await date.fill(process.env.CP6_ASSET_SINGLE_DAY)
  const run = async code => {
    const reply = page.waitForResponse(r => new URL(r.url()).pathname === endpoint && r.status() === code)
    await submit.click()
    const response = await reply
    await expect(submit).toBeEnabled()
    return response.json()
  }
  if (denied) {
    phase = '撤权后不展示推导中心'
    const body = await run(404)
    expect(body.message).toBe('RESOURCE_NOT_FOUND')
    expect(Object.hasOwn(body, 'observedCenterId')).toBe(false)
    await expect(status).toContainText('对象不存在或不可见')
    await expect(panel).not.toContainText(center)
    await expect(panel).not.toContainText('当日观察到的成本中心')
    await screen('denied')
    steps.push(phase)
  } else {
    phase = '唯一映射与显式零'
    const explicit = await run(422)
    expect(explicit.observedCenterId).toBe(center)
    expect(explicit.salvageRate).toBe('0')
    expect(explicit.isExecutionPermit).toBe(false)
    await expect(status).toContainText(center)
    await expect(status.getByText('候选残值率 0', { exact: true })).toBeVisible()
    await screen('zero')
    steps.push(phase)
    phase = '明确继承非零默认值'
    await panel.locator('[name=salvageMode]').selectOption('INHERIT')
    expect((await run(422)).salvageRate).toBe('0.1')
    await expect(status).toContainText('候选残值率 0.1')
    await screen('inherited')
    steps.push(phase)
    phase = '多映射阻断'
    await date.fill(process.env.CP6_ASSET_OVERLAP_DAY)
    expect((await run(422)).issues).toContain('MACHINE_INTERVAL_CONFLICT')
    await expect(status).toContainText('同一机器对应多个有效成本中心')
    await expect(status).not.toContainText(center)
    await screen('conflict')
    steps.push(phase)

    phase = '切账套后丢弃真实迟到响应'
    await date.fill(process.env.CP6_ASSET_SINGLE_DAY)
    // 暂存真实二次检查响应，切账套后原样放行。首读与二次检查都由 Main 返回。
    let release
    const gate = new Promise(resolve => { release = resolve })
    let arrived
    const started = new Promise(resolve => { arrived = resolve })
    await page.route('**' + endpoint, async route => {
      const response = await route.fetch()
      if (response.status() === 422) {
        arrived((await response.json()).observedCenterId)
        await gate
      }
      await route.fulfill({ response })
    })
    const finished = page.waitForResponse(r => new URL(r.url()).pathname === endpoint && r.status() === 422)
    await submit.click()
    try {
      expect(await Promise.race([started, finished.then(() => null)])).toBe(center)
      await book.selectOption({ label: 'SIM-OTHER / OTHER-BOOK' })
      await expect(submit).toBeDisabled()
    } finally { release() }
    await (await finished).finished()
    await page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve))))
    await expect(status).toBeEmpty()
    await expect(panel).not.toContainText(center)
    await screen('switched')
    steps.push(phase)
  }
  await writeFile(path.join(output, 'result.json'), JSON.stringify({
    result: 'PASS', chrome: browser.version(), mainPort: target.port, webPort, steps, requests,
  }, null, 2))
} catch (error) {
  // 不输出输入参数、认证信息、完整网页或原始响应。
  const detail = { phase, type: error.name, page: page && new URL(page.url()).pathname, requests }
  detail.line = error.stack?.match(/asset-draft-browser\.mjs:(\d+)/)?.[1]
  if (detail.page === '/fin/asset-card' && await page.locator('.asset-card .draft').isVisible())
    await page.locator('.asset-card .draft').screenshot({ path: path.join(output, 'panel.png') })
  await writeFile(path.join(output, 'failure.json'), JSON.stringify(detail, null, 2))
  console.error(JSON.stringify(detail))
  process.exitCode = 1
} finally {
  await browser?.close()
  await server?.close()
}
