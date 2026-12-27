import { existsSync, readFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { expect, test, type Browser, type Locator, type Page, type Request } from '@playwright/test'

export const fakes = process.env.FAKES_URL!
export const user = { username: 'demo', password: 'demo-password' }
const state = join(tmpdir(), 'devemediamanager-e2e.json')

/** Changes that the page asked for and that the app hasn't answered yet. */
const changing = new Set<Request>()

/** Everything that went wrong and that no test expected. */
const problems: string[] = []

/**
 * Collects everything that goes wrong in a page: errors of the browser, requests that fail, and every error that someone
 * would see on the screen. A test that doesn't say that it expects one of these fails.
 */
export async function watchProblems(page: Page) {
  page.on('request', (request) => request.method() !== 'GET' && changing.add(request))
  page.on('requestfinished', (request) => changing.delete(request))
  page.on('requestfailed', (request) => changing.delete(request))
  page.on('pageerror', (error) => problems.push(`script: ${error}`))
  // A failed request is reported below, with what the server said about it.
  page.on('console', (message) => ['error', 'warning'].includes(message.type()) && !message.text().startsWith('Failed to load resource') && problems.push(`console: ${message.text()}`))
  page.on('response', async (response) => {
    if (response.status() < 400) return
    const request = response.request()
    const problem = `${response.status()} ${request.method()} ${new URL(response.url()).pathname}`
    // A title can be removed while its poster is on its way.
    const poster = /^404 GET \/api\/library\/items\/(\d+)\/poster$/.exec(problem)
    if (poster && !(await hasTitle(page, Number(poster[1])))) return
    problems.push(`${problem}: ${await response.text().catch(() => '')}`)
  })
  page.on('requestfailed', (request) => {
    // The browser stops what is still loading when another page opens.
    if (request.failure()?.errorText !== 'net::ERR_ABORTED') problems.push(`${request.failure()?.errorText} ${request.method()} ${new URL(request.url()).pathname}`)
  })
  await page.exposeBinding('reportProblem', (_source, text: string) => void problems.push(`screen: ${text}`))
  await page.addInitScript(() => {
    const selector = '[role="alert"], .text-error'
    const shown = new Map<Element, string>()
    new MutationObserver(() => {
      // The same error can come back after it was gone.
      for (const element of shown.keys()) if (!element.isConnected || !element.matches(selector)) shown.delete(element)
      for (const element of document.querySelectorAll<HTMLElement>(selector)) {
        // A download that failed, or what the history says about last week, isn't something that goes wrong now.
        if (element.getClientRects().length === 0 || element.closest('.download-table, .entry')) continue
        const whole = element.matches('[role="alert"]') ? element : (element.closest<HTMLElement>('.status, a, li, tr, .panel') ?? element)
        const text = whole.innerText.replace(/\s+/g, ' ').trim()
        if (!text || shown.get(element) === text) continue
        shown.set(element, text)
        void (window as unknown as { reportProblem: (text: string) => Promise<void> }).reportProblem(text)
      }
    }).observe(document, { subtree: true, childList: true, characterData: true, attributes: true, attributeFilter: ['class', 'style'] })
  })
}

async function hasTitle(page: Page, id: number) {
  for (const kind of ['Movie', 'Series']) {
    const library = await page.request.get(`/api/library/${kind}?timeZone=Etc/UTC`)
    if (!library.ok() || (await library.json()).items.some((item: { id: number }) => item.id === id)) return true
  }
  return false
}

/** Something has to go wrong here, in exactly these ways. Anything else still fails the test. */
export async function expecting(patterns: RegExp[], action: () => Promise<unknown>) {
  const earlier = problems.splice(0)
  await action()
  for (const pattern of patterns) await expect.poll(() => problems.some((problem) => pattern.test(problem)), `${pattern} has to show up. There was: ${JSON.stringify(problems)}`).toBe(true)
  const others = problems.splice(0).filter((problem) => !patterns.some((pattern) => pattern.test(problem)))
  problems.push(...earlier, ...others)
}

let logRead: number | undefined

/** What the app itself wrote down as a problem since the last time. */
function problemsInLog() {
  const log = existsSync(process.env.APP_LOG!) ? readFileSync(process.env.APP_LOG!, 'utf8') : ''
  const fresh = log.slice(logRead ?? 0)
  logRead = log.length
  return [...fresh.matchAll(/^(warn|fail|crit): .*(\n {6}.*){0,3}/gm)].map((match) => `log: ${match[0]}`)
}

/** One page for all tests of a file, logged in, that fails a test as soon as something unexpected goes wrong. */
export function useApp() {
  const app = {} as { page: Page }
  test.beforeAll(async ({ browser }) => {
    app.page = await openPage(browser)
    // After a test that fails, Playwright starts over in a new browser. The app still has the account then.
    if ((await app.page.request.get('/api/settings')).status() === 401) await app.page.request.post('/api/account/login', { data: user })
  })
  test.afterAll(async () => {
    await app.page.context().storageState({ path: state })
    await app.page.close()
  })
  test.afterEach(async () => {
    await app.page.unrouteAll({ behavior: 'ignoreErrors' })
    problems.push(...problemsInLog())
    expect(problems.splice(0), 'nothing went wrong that the test did not expect').toEqual([])
  })
  return app
}

export async function openPage(browser: Browser, options: Parameters<Browser['newContext']>[0] = {}) {
  const page = await browser.newPage({ storageState: existsSync(state) ? state : undefined, ...options })
  await watchProblems(page)
  return page
}

export const message = (page: Page, text: string | RegExp) => expect(page.locator('.v-snackbar__content').last()).toHaveText(text)
export const waitForSync = (page: Page) => expect(page.getByRole('button', { name: 'Sync now' })).toBeEnabled({ timeout: 25_000 })

/** The login page puts the cursor in this field when it opens. */
export async function enterUsername(page: Page, username: string) {
  const field = page.getByLabel('Username')
  await expect(field).toBeFocused()
  await field.fill(username)
}

/** Makes one of the services misbehave, or solves that again. */
export const setFault = async (page: Page, service: string, fault = '') => expect((await page.request.post(`${fakes}/faults/${service}/${fault}`)).ok()).toBe(true)

/** Everything that was waiting is done, and the page shows it. */
export async function waitForJobs(page: Page) {
  // Twice in a row, because what was just clicked may still be on its way to the app.
  let quiet = 0
  await expect.poll(async () => {
    const isQuiet = changing.size === 0 && (await (await page.request.get('/api/jobs')).json()).jobs.length === 0
    return (quiet = isQuiet ? quiet + 1 : 0)
  }, { timeout: 60_000, intervals: [200] }).toBeGreaterThan(1)
  await expect(page.locator('.job-status')).toHaveCount(0)
}

export const sync = (page: Page) => waitForSyncOf(page, () => page.request.post('/api/library/sync'))

/** Does something that starts a sync, on a page that doesn't show when that is done. */
export async function waitForSyncOf(page: Page, action: () => Promise<unknown>) {
  const before = (await (await page.request.get('/api/library/sync')).json()).attemptedAt
  await action()
  await expect.poll(async () => {
    const status = await (await page.request.get('/api/library/sync')).json()
    return !status.busy && status.attemptedAt !== before
  }, { timeout: 40_000 }).toBe(true)
}

/** The number in a text like "72 of 170 movies". */
export const numberIn = async (locator: Locator) => Number((await locator.innerText()).replace(/,/g, '').match(/\d+/)![0])

/** Opens a list and chooses from it. A panel that is still opening takes the focus back, and that closes the list again. */
export async function choose(field: Locator, option: string | RegExp) {
  const choice = field.page().getByRole('option', { name: option })
  await expect(async () => {
    if (!(await choice.isVisible())) await field.press('ArrowDown')
    await choice.click({ timeout: 2000 })
  }).toPass({ timeout: 20_000 })
  await expect(choice).toBeHidden()
}
