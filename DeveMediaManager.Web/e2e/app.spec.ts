import { existsSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { expect, test, type Page } from '@playwright/test'

const fakes = process.env.FAKES_URL!
const user = { username: 'demo', password: 'demo-password' }
const state = join(tmpdir(), 'devemediamanager-e2e.json')
const problems: string[] = []

function watchProblems(page: Page) {
  page.on('pageerror', (error) => problems.push(String(error)))
  page.on('console', (message) => ['error', 'warning'].includes(message.type()) && !message.text().includes('status of 400') && problems.push(message.text()))
}

let page: Page
test.beforeAll(async ({ browser }) => {
  page = await browser.newPage({ storageState: existsSync(state) ? state : undefined })
  watchProblems(page)
  // After a test that fails, Playwright starts over in a new browser. The app still has the account then.
  if ((await page.request.get('/api/settings')).status() === 401) await page.request.post('/api/account/login', { data: user })
})
test.afterAll(() => page.context().storageState({ path: state }))
test.afterEach(() => {
  expect(problems.splice(0), 'nothing went wrong in the browser').toEqual([])
})

const message = (text: string | RegExp) => expect(page.locator('.v-snackbar__content').last()).toHaveText(text)
const card = (name: string) => page.getByRole('form', { name, exact: true })
const waitForSync = () => expect(page.getByRole('button', { name: 'Sync now' })).toBeEnabled({ timeout: 25_000 })

test('the first visitor makes an account', async () => {
  await page.goto('/')
  await expect(page.getByRole('heading', { name: 'Welcome to DeveMediaManager' })).toBeVisible()
  await page.getByLabel('Username').fill(user.username)
  await page.getByLabel('Password', { exact: true }).fill(user.password)
  await page.getByLabel('Password again').fill('something else')
  await page.getByRole('button', { name: 'Create account' }).click()
  await expect(page.getByRole('alert')).toHaveText('The passwords are not the same.')
  await page.getByLabel('Password again').fill(user.password)
  await page.getByRole('button', { name: 'Create account' }).click()
  await expect(page).toHaveURL('/services')
  await page.goto('/')
  await expect(page.getByRole('heading', { name: 'Connect your services' })).toBeVisible()
})

test('services come over from Maintainerr', async () => {
  await page.goto('/')
  await page.getByRole('button', { name: 'Import from Maintainerr' }).click()
  const dialog = page.getByRole('dialog')
  await dialog.getByLabel('Address of Maintainerr').fill(`${fakes}/nothing-here`)
  await dialog.getByRole('button', { name: 'Read settings' }).click()
  await expect(dialog.getByRole('alert')).toBeVisible()
  await dialog.getByLabel('Address of Maintainerr').fill(`${fakes}/maintainerr`)
  await dialog.getByRole('button', { name: 'Read settings' }).click()
  await dialog.getByRole('button', { name: 'Import 6 services' }).click()
  await expect(dialog.getByRole('heading', { name: 'Import finished' })).toBeVisible()
  await expect(dialog.getByRole('listitem').filter({ hasText: 'Sonarr' })).toContainText('Sonarr 4')
  await dialog.getByRole('button', { name: 'Done' }).click()
  await waitForSync()
})

test('Plex is connected by signing in', async () => {
  await page.goto('/services')
  await page.getByRole('link', { name: /^Plex/ }).click()
  await page.getByRole('button', { name: 'Add Plex server' }).click()
  const popup = page.waitForEvent('popup')
  await page.getByRole('button', { name: 'Sign in with Plex' }).click()
  const plex = await popup
  await plex.getByRole('button').click()
  await expect(page.getByText('Only addresses that work from here')).toBeVisible()

  // The account also has an old installation with the same name. The one that answers is chosen, and an error about the other doesn't stay.
  const problem = page.getByText("Demo doesn't answer at any address")
  await expect(problem).toBeHidden()
  await page.getByRole('combobox', { name: 'Server', exact: true }).press('ArrowDown')
  await page.getByRole('option', { name: /doesn't answer, last seen 6 months ago/ }).click()
  await expect(problem).toBeVisible()
  await page.getByRole('combobox', { name: 'Server', exact: true }).press('ArrowDown')
  await page.getByRole('option', { name: /1\.43\.0\.10162, answers/ }).click()
  await expect(problem).toBeHidden()

  await page.getByRole('button', { name: 'Save changes' }).click()
  await message('Plex is connected')
  await expect(card('Plex').getByRole('button', { name: 'Choose another server or address' })).toBeVisible()
})

test('one service can have several servers', async () => {
  await page.goto('/services/plex')
  await page.getByRole('navigation', { name: 'Services' }).getByRole('link', { name: 'Radarr' }).click()
  await expect(page.getByRole('form')).toHaveCount(2)
  await expect(card('Radarr 4K')).toContainText('nothing is listening')

  await page.getByRole('button', { name: 'Add Radarr server' }).click()
  const added = card('New Radarr server')
  await added.getByLabel('Address').fill(`${fakes}/sonarr`)
  await added.getByLabel('API key').fill('demo')
  await added.getByRole('button', { name: 'Test connection' }).click()
  await expect(added).toContainText('This is the address of Sonarr')
  await added.getByRole('button', { name: 'Cancel' }).click()

  await card('Radarr 4K').getByRole('button', { name: 'Delete' }).click()
  await card('Radarr 4K').getByRole('button', { name: 'Are you sure?' }).click()
  await message('Radarr 4K is no longer connected')
  await expect(page.getByRole('form')).toHaveCount(1)

  await expect(card('Radarr').getByRole('button', { name: 'Save changes' })).toBeDisabled()
  await card('Radarr').getByLabel('Server name').fill('Movies')
  await card('Radarr').getByRole('button', { name: 'Save changes' }).click()
  await message('Movies is connected')
})

test('NZBGet is connected with a username and password', async () => {
  await page.goto('/services/nzbget')
  await page.getByRole('button', { name: 'Add NZBGet server' }).click()
  await page.getByLabel('Address').fill(`${fakes}/nzbget`)
  await page.getByLabel('Username').fill('demo')
  await page.getByLabel('Password').fill('demo')
  await page.getByRole('button', { name: 'Save changes' }).click()
  await message('NZBGet is connected')
})

test('filters use exact values and stay', async () => {
  await page.goto('/movies')
  await waitForSync()
  const summary = page.locator('.summary')
  await expect(summary).toContainText('movies')
  const before = await summary.innerText()

  await page.getByRole('button', { name: /^Size/ }).click()
  await page.getByLabel('From', { exact: true }).fill('33')
  await page.getByRole('button', { name: 'Use this' }).click()
  await expect(page.getByRole('button', { name: 'Use this' })).toHaveCount(0)
  await expect(page.getByRole('button', { name: /^Size/ })).toContainText('33 GB or more')
  await page.getByRole('button', { name: /^Last watched/ }).click()
  await page.getByLabel('At least').fill('8')
  await page.getByRole('button', { name: 'Use this' }).click()
  await expect(page.getByRole('button', { name: 'Use this' })).toHaveCount(0)
  await expect(page.getByRole('button', { name: /^Last watched/ })).toContainText('Not for 8 months')
  const filtered = await summary.innerText()
  expect(filtered).not.toBe(before)

  await page.getByRole('link', { name: 'Series' }).click()
  await expect(page.getByRole('heading', { name: 'Series' })).toBeVisible()
  await page.getByRole('link', { name: 'Movies' }).click()
  await expect(summary).toHaveText(filtered, { useInnerText: true })

  // Also a change after coming back to the page, and when the page is opened again before that was saved.
  await page.route('**/api/preferences/*', async (route) => {
    await new Promise((resolve) => setTimeout(resolve, 1000))
    await route.continue().catch(() => {})
  })
  await page.getByPlaceholder('Search titles').fill('o')
  await expect(summary).not.toHaveText(filtered, { useInnerText: true })
  const searched = await summary.innerText()
  await page.reload()
  await expect(summary).toHaveText(searched, { useInnerText: true })
  await page.unroute('**/api/preferences/*')

  await page.getByRole('button', { name: 'More filters' }).click()
  await page.getByLabel('Genre').click()
  await page.getByRole('option').first().click()
  await page.keyboard.press('Escape')
  await page.getByRole('button', { name: 'Clear 4' }).click()
  await expect(summary).toHaveText(before, { useInnerText: true })
})

test('a slider moves by keyboard in small steps', async () => {
  await page.request.put('/api/preferences/filters.movies', { data: {} })
  await page.goto('/movies')
  const thumb = page.getByRole('slider', { name: 'Size, from' })
  await thumb.focus()
  for (let i = 0; i < 3; i++) await page.keyboard.press('ArrowRight')
  await expect(page.getByRole('button', { name: /^Size/ })).toContainText('0.3 GB or more')
  await page.getByRole('button', { name: 'Clear 1' }).click()
})

test('columns can be chosen and a title opened', async () => {
  await page.goto('/movies')
  await page.getByRole('button', { name: 'Columns' }).click()
  await page.getByRole('checkbox', { name: 'Genres' }).check()
  await page.keyboard.press('Escape')
  await expect(page.getByRole('columnheader', { name: 'Genres' })).toBeVisible()

  await page.getByRole('link', { name: 'Series' }).click()
  await page.getByRole('row').nth(2).click()
  const drawer = page.locator('.drawer')
  await expect(drawer.getByRole('heading', { name: 'Seasons' })).toBeVisible()
  await drawer.getByRole('button', { name: 'Close' }).click()

  await page.getByRole('button', { name: 'Last year' }).click()
  await page.getByRole('gridcell', { name: /: [\d.]+ (h|min)$/ }).last().click()
  await expect(page.getByRole('button', { name: 'Show the whole year' })).toBeVisible()
  await page.getByRole('button', { name: 'Titles' }).click()
})

test('downloads can be seen per tracker', async () => {
  await page.goto('/downloads')
  await expect(page.locator('.download-table').getByRole('row').nth(2)).toBeVisible()
  await page.locator('.bar-list button').first().click()
  await page.getByLabel('Search downloads').fill('nothing is called this')
  await expect(page.getByText('Nothing matches.')).toBeVisible()
  await page.getByLabel('Search downloads').fill('')
})

test('a page can be turned off and on', async () => {
  await page.goto('/series')
  await page.getByRole('button', { name: 'Series settings' }).click()
  await page.getByLabel('Use Series').click()
  await expect(page.getByRole('heading', { name: 'Series is turned off' })).toBeVisible()
  await page.getByRole('button', { name: 'Turn on Series' }).click()
  await expect(page.locator('.library-table')).toBeVisible()
  await waitForSync()
})

test('activity says what happened and why', async () => {
  await page.goto('/activity')
  await page.getByRole('button', { name: /Turn off Series/ }).click()
  await expect(page.getByText('Changed on the Series page')).toBeVisible()
  await page.getByRole('button', { name: /Sync library/ }).first().click()
  await expect(page.locator('ol li').first()).toBeVisible()
})

test('settings are saved, and there can be more accounts', async ({ browser }) => {
  await page.goto('/settings')
  await page.getByLabel('Sync with your services').press('ArrowDown')
  await page.getByRole('option', { name: 'Every 12 hours' }).click()
  await page.getByRole('button', { name: 'Save changes' }).click()
  await message('Settings saved')

  await page.getByRole('link', { name: 'Accounts' }).click()
  await page.getByLabel('Username').fill('second')
  await page.getByLabel('Password', { exact: true }).fill('second-password')
  await page.getByRole('button', { name: 'Add account' }).click()
  await expect(page.getByText('second', { exact: true })).toBeVisible()

  const other = await browser.newPage()
  await other.goto('/settings/about')
  await other.getByLabel('Username').fill('second')
  await other.getByLabel('Password').fill('wrong password')
  await other.getByRole('button', { name: 'Log in' }).click()
  await expect(other.getByRole('alert')).toContainText("don't match")
  await other.getByLabel('Password').fill('second-password')
  await other.getByRole('button', { name: 'Log in' }).click()
  await expect(other).toHaveURL('/settings/about')
  await other.close()

  await page.getByRole('button', { name: 'Remove' }).click()
  await page.getByRole('button', { name: 'Are you sure?' }).click()
  await message('The account second was removed')
})

test('the colors can be light or dark', async () => {
  await page.goto('/settings')
  const background = () => page.evaluate(() => getComputedStyle(document.querySelector('.panel') ?? document.body).backgroundColor)
  await page.getByRole('button', { name: 'Light' }).click()
  await expect.poll(background).toBe('rgb(255, 255, 255)')
  await page.reload()
  await expect.poll(background).toBe('rgb(255, 255, 255)')
  await page.getByRole('button', { name: 'Dark' }).click()
  await expect.poll(background).toBe('rgb(38, 38, 42)')
})

const pages = ['/', '/movies', '/series', '/downloads', '/activity', '/services', '/services/plex', '/services/radarr', '/services/qbittorrent', '/settings', '/settings/accounts', '/settings/about']
const sizes = { desktop: { width: 1500, height: 950 }, phone: { width: 390, height: 844 } }

for (const [name, viewport] of Object.entries(sizes)) {
  test(`nothing moves or gets squeezed while a page loads on a ${name}`, async ({ browser }) => {
    test.setTimeout(90_000)
    // Without anything that was remembered: this is the first visit in this browser.
    const { cookies } = await page.context().storageState()
    const context = await browser.newContext({ viewport, storageState: { cookies, origins: [] } })
    const moved: string[] = []
    const loading = await context.newPage()
    watchProblems(loading)
    await loading.addInitScript(() => {
      const list: string[] = []
      Object.assign(window, { shifts: list })
      new PerformanceObserver((entries) => {
        for (const entry of entries.getEntries() as (PerformanceEntry & { value: number; sources: { node: Node | null }[] })[]) {
          list.push(`${entry.value.toFixed(4)} ${entry.sources.map(({ node }) => (node instanceof Element ? `${node.tagName.toLowerCase()}.${node.className}` : (node?.textContent ?? '?')).slice(0, 60)).join(', ')}`)
        }
      }).observe({ type: 'layout-shift', buffered: true })
    })
    // Answers come one by one and slowly, so everything that waits for one is visible for a while.
    let request = 0
    await loading.route('**/api/**', async (route) => {
      const isImage = route.request().url().includes('/poster')
      await new Promise((resolve) => setTimeout(resolve, isImage ? 30 : 80 + (request++ % 4) * 80))
      await route.continue().catch(() => {})
    })
    for (const path of pages) {
      await loading.goto(path)
      await expect(loading.locator('.page')).toBeVisible()
      await loading.waitForLoadState('networkidle')
      await expect(loading.locator('.place-holder')).toHaveCount(0)
      await loading.waitForTimeout(150)
      const shifts = await loading.evaluate(() => (window as unknown as { shifts: string[] }).shifts)
      moved.push(...shifts.map((shift) => `${path}: ${shift}`))
      const overflow = await loading.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)
      if (overflow > 0) moved.push(`${path}: ${overflow}px too wide`)
      const squeezed = await loading.evaluate(() => [...document.querySelectorAll<HTMLElement>('.v-btn:not(.v-btn--icon)')].filter((button) => button.offsetParent && parseFloat(getComputedStyle(button).paddingLeft) < 8).map((button) => button.innerText))
      moved.push(...squeezed.map((text) => `${path}: the button "${text}" is squeezed`))
    }
    await context.close()
    expect(moved).toEqual([])
  })
}

test('after logging out you come back to the page you were on', async () => {
  await page.goto('/')
  await page.getByRole('button', { name: 'Log out' }).click()
  await page.goto('/series')
  await expect(page).toHaveURL('/login?to=/series')
  await page.getByLabel('Username').fill(user.username)
  await page.getByLabel('Password').fill(user.password)
  await page.getByRole('button', { name: 'Log in' }).click()
  await expect(page).toHaveURL('/series')
})
