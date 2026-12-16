import { createServer } from 'vite'
import { chromium, expect } from '@playwright/test'
import { realpath, writeFile } from 'node:fs/promises'
import path from 'node:path'

const buffers = []
for await (const chunk of process.stdin) buffers.push(chunk)
const input = JSON.parse(Buffer.concat(buffers).toString('utf8'))
const port = Number(process.env.CP6_BUDGET_BROWSER_PORT)
if (!Number.isInteger(port) || port < 1024 || port > 65535) throw Error('BUDGET_BROWSER_PORT_REQUIRED')
const api = new URL(process.env.VITE_API_TARGET)
if (!['127.0.0.1', 'localhost'].includes(api.hostname)) throw Error('BUDGET_LOCAL_API_REQUIRED')
const server = await createServer({
  server: { host: '127.0.0.1', port, strictPort: true, fs: { allow: [process.cwd(), await realpath('node_modules')] } },
})
let browser
const evidence = { step: '启动', result: 'FAILED', observed: [] }
try {
  await server.listen()
  const origin = 'http://127.0.0.1:' + port
  browser = await chromium.launch({ channel: 'chrome', headless: true })
  const page = await browser.newPage({ viewport: { width: 1440, height: 1040 }, locale: 'zh-CN' })
  await page.addInitScript(() => localStorage.setItem('lang', 'zh-CN'))
  page.setDefaultTimeout(45000)
  const check = expect.configure({ timeout: 45000 })
  page.on('response', response => {
    const url = new URL(response.url())
    if (/^\/api\/(fin\/budget|oa\/|wf\/)/.test(url.pathname))
      evidence.observed.push([response.request().method(), url.pathname, response.status()])
  })
  evidence.step = '登录'
  await page.goto(origin + '/login', { waitUntil: 'domcontentloaded', timeout: 90000 })
  await page.locator('.tenant-change').click()
  await page.locator('input[autocomplete="organization"]').fill(input.tenant)
  await page.locator('input[autocomplete="username"]').fill(input.name)
  await page.locator('input[autocomplete="current-password"]').fill(input.simulated)
  await page.locator('button[type="submit"]').click()
  await page.waitForURL(url => url.pathname !== '/login')
  evidence.step = '审批工作台'
  await page.goto(origin + '/oa/inbox', { waitUntil: 'domcontentloaded' })
  await check(page.getByText(/待办|待处理|待我审批/).first()).toBeVisible()
  await page.screenshot({ path: path.join(input.outputRoot, 'oa.png') })
  evidence.step = '预算工作台'
  await page.goto(origin + '/fin/budget', { waitUntil: 'domcontentloaded' })
  const button = name => page.getByRole('button', { name, exact: true })
  await button('专业预算草稿').click()
  const panel = page.locator('.draft-panel')
  for (const [label, value] of [['账套', input.ledger], ['预算方案', input.root], ['版本', input.version]]) {
    evidence.step = label
    await panel.locator('label').filter({ hasText: label }).locator('select').first().selectOption(value)
  }
  evidence.step = '批准未生效'
  await check(panel.getByText('审批状态：已批准')).toBeVisible()
  await check(panel.getByText('应用回执：未应用')).toBeVisible()
  await page.screenshot({ path: path.join(input.outputRoot, 'before.png') })
  evidence.step = '独立激活'
  await panel.getByLabel('审批说明').fill('隔离验收：独立激活')
  await button('独立激活').click()
  await check(panel.getByText('当前生效版')).toBeVisible()
  await check(panel.getByText('应用回执：已应用')).toBeVisible()
  await page.screenshot({ path: path.join(input.outputRoot, 'active.png') })
  expect(evidence.observed.filter(([method, route]) => method === 'POST' && route.endsWith('/activate'))).toHaveLength(1)
  evidence.result = 'PASS'
} finally {
  await writeFile(path.join(input.outputRoot, 'result.json'), JSON.stringify(evidence))
  await browser?.close()
  await server.close()
}
