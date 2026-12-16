import { createServer } from 'vite'
import { chromium, expect } from '@playwright/test'
import { mkdir, realpath, writeFile } from 'node:fs/promises'
import { appendFileSync } from 'node:fs'
import path from 'node:path'

const output = process.env.CP6_OA_BROWSER_RESULTS, mode = process.env.CP6_OA_BROWSER_MODE
if (!output || !['application', 'withdrawal', 'history', 'route'].includes(mode)) throw new Error('ITERATION_BROWSER_ENVIRONMENT_REQUIRED')
const port = mode === 'route' ? Number(process.env.CP6_OA_ROUTE_BROWSER_PORT) : 0
if (mode === 'route' && (!Number.isInteger(port) || port < 1024 || port > 65535)) throw new Error('OWNED_BROWSER_PORT_REQUIRED')
await mkdir(output, { recursive: true })
let server, browser, page
const steps = [], errors = [], failures = []
function step(value) { steps.push(value); appendFileSync(path.join(output, 'progress.jsonl'), JSON.stringify({ at: new Date().toISOString(), step: value }) + '\n') }
function currentPage(value) {
  page = value
  page.setDefaultTimeout(45000)
  function record(request, outcome) {
    const pathname = new URL(request.url()).pathname
    if (pathname.startsWith('/api/engineering-iterations/'))
      appendFileSync(path.join(output, 'requests.jsonl'), JSON.stringify({ at: new Date().toISOString(),
        path: pathname, method: request.method(), ...outcome }) + '\n')
  }
  page.on('pageerror', error => errors.push(error.message))
  page.on('requestfailed', request => record(request, { error: request.failure()?.errorText }))
  page.on('response', response => {
    if (response.status() >= 400) failures.push({ path: new URL(response.url()).pathname, status: response.status() })
    record(response.request(), { status: response.status() })
  })
}
try {
  server = await createServer({ root: process.cwd(), server: { host: '127.0.0.1', port, strictPort: true, fs: { allow: [process.cwd(), await realpath('node_modules')] } }, logLevel: 'error' })
  await server.listen(); const origin = `http://127.0.0.1:${server.httpServer.address().port}`
  browser = await chromium.launch({ channel: 'chrome', headless: true })
  async function login(name) {
    currentPage(await browser.newPage({ viewport: { width: 1440, height: 1050 }, locale: 'zh-CN' }))
    await page.goto(origin + '/login'); await page.waitForLoadState('networkidle')
    await page.locator('.lang-button').click(); await page.getByRole('button', { name: '简体中文', exact: true }).click(); await page.waitForLoadState('networkidle')
    await page.locator('.tenant-change').click(); await page.locator('input[autocomplete="organization"]').fill(process.env.CP6_OA_BROWSER_TENANT)
    await page.locator('input[autocomplete="username"]').fill(name); await page.locator('input[autocomplete="current-password"]').fill('Price1!Password')
    await page.locator('.login-button').click(); await page.waitForURL(url => !url.pathname.startsWith('/login'))
  }
  async function review() {
    await page.goto(origin + '/plm/engineering-iteration')
    await page.getByRole('row').filter({ hasText: process.env.CP6_OA_BROWSER_PROJECT_NUMBER }).getByRole('button', { name: '打开项目', exact: true }).click()
    await page.getByRole('row').filter({ hasText: process.env.CP6_OA_BROWSER_ITERATION_NUMBER }).getByRole('button', { name: '打开迭代', exact: true }).click()
    await page.getByRole('button', { name: '查看迭代送审', exact: true }).click()
    if (mode === 'history') return
    await page.getByRole('button', { name: '查看冻结评审包', exact: true }).click()
    const panel = page.locator('.review-actions')
    await expect(panel.getByRole('heading', { name: '本轮评审处理', exact: true })).toBeVisible({ timeout: 30000 })
    await panel.locator('summary').filter({ hasText: '本轮业务委派' }).click()
    return panel
  }
  async function history() {
    await login('price-owner')
    if (mode === 'route') {
      await page.goto(origin + '/oa/flow-admin')
      await page.getByRole('tab', { name: '审批业务绑定', exact: true }).click()
      await page.getByRole('button', { name: '读取绑定', exact: true }).click()
      const row = page.locator('.binding li').filter({ hasText: 'PLM_ITER_REVIEW' })
      const [response] = await Promise.all([
        page.waitForResponse(value => new URL(value.url()).pathname.endsWith('/owner-route')),
        row.getByRole('button', { name: '路由诊断', exact: true }).click(),
      ])
      expect(response.status()).toBe(200)
      const route = await response.json()
      const panel = row.getByRole('region', { name: '审批路由诊断' })
      await expect(panel).toContainText('已暂停')
      await expect(panel).toContainText('写入路径：已停写')
      await expect(panel).toContainText(route.timelineRevisionId)
      await expect(panel).toContainText('原版本固定的提交：1')
      await panel.scrollIntoViewIfNeeded()
      const diagnostic = await panel.evaluate(element => {
        const copy = element.cloneNode(true)
        for (const name of ['overflow-wrap', 'background-color', 'color', 'padding', 'font-family', 'border-inline-start'])
          copy.style.setProperty(name, getComputedStyle(element).getPropertyValue(name))
        return copy.outerHTML
      })
      await writeFile(path.join(output, 'diagnostic.html'), '<!doctype html><html lang="zh-CN"><meta charset="utf-8"><title>审批路由诊断</title>' + diagnostic + '</html>')
      step('读取真实迭代绑定，核对暂停状态、时间线和存量提交')
      return route
    }
    await review()
    const seen = []
    for (const round of JSON.parse(process.env.CP6_OA_BROWSER_ROUNDS)) {
      const entry = page.locator('article').filter({ hasText: round.roundId })
        .getByRole('button', { name: '查看冻结评审包', exact: true })
      await entry.click()
      const detail = page.locator('article').filter({ has: page.getByRole('heading', { name: '冻结评审包', exact: true }) })
      await expect(detail.locator('dd').first()).toHaveText(round.digest, { timeout: 45000 })
      const actions = page.locator('.review-actions')
      await expect(actions).toContainText(round.decision, { timeout: 45000 })
      seen.push(round.digest)
    }
    step('通过项目目录依次回读当前轮、旧轮及当前轮的冻结原件和各自决定')
    return seen
  }
  async function reauthorize() {
    await login('price-owner'); let panel = await review()
    await panel.getByLabel('业务受托人').selectOption(process.env.CP6_OA_BROWSER_DELEGATE)
    await panel.getByLabel('业务委派生效时间').fill(new Date(Date.now() - 60000).toISOString().slice(0, 16))
    await panel.getByLabel('业务委派结束时间').fill(new Date(Date.now() + 3600000).toISOString().slice(0, 16))
    await panel.getByLabel('允许撤回', { exact: true }).setChecked(mode === 'withdrawal')
    await panel.getByLabel('允许应用审批决定', { exact: true }).setChecked(mode === 'application')
    await panel.getByLabel('业务委派原因').fill('Principal explicitly grants this exact business round')
    const [granted] = await Promise.all([
      page.waitForResponse(r => new URL(r.url()).pathname.endsWith('/review-business-grants') && r.request().method() === 'POST'),
      panel.getByRole('button', { name: '保存业务授权', exact: true }).click(),
    ])
    expect(granted.status()).toBe(200)
    await expect(panel.getByRole('status')).toContainText('业务授权已保存', { timeout: 30000 })
    step('principal opens actual frozen iteration package and creates exact-round business grant')
    await login('iteration-business-delegate'); panel = await review()
    await panel.getByRole('button', { name: '读取本轮业务委派', exact: true }).click()
    await panel.getByLabel('业务委托人').selectOption(process.env.CP6_OA_BROWSER_ACTOR)
    let accepted
    if (mode === 'application') {
      await expect(panel).toContainText('回执版本 1')
      await panel.getByLabel('迭代批准应用原因').fill('Explicit new actor authorization after original BLOCKED receipt')
      await page.evaluate(() => {
        window.iterationRefreshErrors = []
        const observer = new MutationObserver(() => {
          for (const element of document.querySelectorAll('.review-actions [role="alert"]'))
            if (element.textContent.includes('当前身份或评审轮次已变化')) window.iterationRefreshErrors.push(element.textContent)
        })
        observer.observe(document.body, { childList: true, subtree: true, characterData: true })
      })
      const [response, refreshed] = await Promise.all([
        page.waitForResponse(r => new URL(r.url()).pathname.endsWith('/review-application/reauthorize') && r.request().method() === 'POST', { timeout: 90000 }),
        page.waitForResponse(r => new URL(r.url()).pathname === '/api/engineering-iterations/owner-v1/' + process.env.CP6_OA_BROWSER_ITERATION && r.request().method() === 'GET', { timeout: 120000 }),
        panel.getByRole('button', { name: '以当前身份明确重新授权应用', exact: true }).click(),
      ])
      expect(response.status()).toBe(200); accepted = (await response.json()).data
      expect(accepted.receipt.previousReceiptId).toBe(process.env.CP6_OA_BROWSER_PREVIOUS)
      expect(accepted.receipt.application).toBe('APPLIED')
      expect(refreshed.status()).toBe(200)
      await expect(page.locator('main.iterations')).toHaveAttribute('aria-busy', 'false', { timeout: 30000 })
      // 应用提升迭代版本，父视图刷新后重新打开同一送审原件。
      await page.getByRole('button', { name: '查看冻结评审包', exact: true }).click()
      panel = page.locator('.review-actions')
      await expect(panel).toContainText('回执版本 2', { timeout: 30000 })
      await expect(panel).toContainText('评审批准', { timeout: 30000 })
      expect(await page.evaluate(() => window.iterationRefreshErrors)).toEqual([])
      step('delegate explicitly reauthorizes actual blocked application and observes continuous applied receipt')
    } else {
      await panel.getByLabel('撤回重新授权原因').fill('Explicit new business authorization after blocked withdrawal')
      const [response] = await Promise.all([
        page.waitForResponse(r => /\/withdrawals\/[^/]+\/reauthorize$/.test(new URL(r.url()).pathname) && r.request().method() === 'POST', { timeout: 90000 }),
        panel.getByRole('button', { name: '以当前身份明确重新授权撤回', exact: true }).click(),
      ])
      expect(response.status()).toBe(200); accepted = (await response.json()).data
      expect(accepted.previousCommandId).toBe(process.env.CP6_OA_BROWSER_PREVIOUS)
      await expect(panel).toContainText('接续 ' + process.env.CP6_OA_BROWSER_PREVIOUS)
      step('delegate explicitly creates the next withdrawal authorization while the old blocked fact remains')
    }
    return accepted
  }
  const accepted = mode === 'history' || mode === 'route' ? await history() : await reauthorize()
  expect(errors).toEqual([])
  await page.screenshot({ path: path.join(output, mode === 'route' ? 'owner-route.png' : 'reauthorized.png'), fullPage: true })
  await writeFile(path.join(output, 'result.json'), JSON.stringify({ result: 'PASS', mode, steps, accepted, pageErrors: errors, responseFailures: failures, internalApiMocked: false }, null, 2))
  process.stdout.write('PASS actual iteration browser ' + mode + '\n')
} catch (error) {
  await writeFile(path.join(output, 'failure.json'), JSON.stringify({ error: String(error), steps, pageErrors: errors, responseFailures: failures }, null, 2))
  if (page) { await page.screenshot({ path: path.join(output, 'failure.png'), fullPage: true }); await writeFile(path.join(output, 'failure.txt'), await page.locator('body').innerText()) }
  throw error
} finally { await browser?.close(); await server?.close() }
