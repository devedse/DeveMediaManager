import { expect, test, type Page } from '@playwright/test'
import { choose, enterUsername, expecting, fakes, message as messageOn, openPage, useApp, user, waitForSync as waitForSyncOn, watchProblems, waitForJobs } from './helpers'

const app = useApp()
let page: Page
test.beforeEach(() => void (page = app.page))

const message = (text: string | RegExp) => messageOn(page, text)
const card = (name: string) => page.getByRole('form', { name, exact: true })
const waitForSync = () => waitForSyncOn(page)

test('the first visitor makes an account', async () => {
  await page.goto('/')
  await expect(page.getByRole('heading', { name: 'Welcome to DeveMediaManager' })).toBeVisible()
  await enterUsername(page, user.username)
  await page.getByLabel('Password', { exact: true }).fill(user.password)
  await page.getByLabel('Confirm password').fill('something else')
  await expecting([/^screen: The passwords don't match\.$/], async () => {
    await page.getByRole('button', { name: 'Create account' }).click()
    await expect(page.getByRole('alert')).toHaveText("The passwords don't match.")
  })
  await page.getByLabel('Confirm password').fill(user.password)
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
  await expecting([/^400 POST \/api\/import\/maintainerr\/address/, /^screen: .*Maintainerr/], async () => {
    await dialog.getByRole('button', { name: 'Read settings' }).click()
    await expect(dialog.getByRole('alert')).toBeVisible()
  })
  await dialog.getByLabel('Address of Maintainerr').fill(`${fakes}/maintainerr`)
  await dialog.getByRole('button', { name: 'Read settings' }).click()
  // One of them is an old server that isn't there anymore.
  await expecting([/^screen: .*Radarr 4K.*connection refused/], async () => {
    await dialog.getByRole('button', { name: 'Import 6 services' }).click()
    await expect(dialog.getByRole('heading', { name: 'Import finished' })).toBeVisible()
  })
  await expect(dialog.getByRole('listitem').filter({ hasText: 'Sonarr' })).toContainText('Sonarr 4')
  await dialog.getByRole('button', { name: 'Done' }).click()
  await waitForSync()
})

// Radarr 4K came along with the import, and doesn't work until it is deleted.
const brokenRadarr = [/^screen: 1 of 2 servers not working$/]

test('Plex is connected by signing in', async () => {
  await expecting(brokenRadarr, async () => {
    await page.goto('/services')
    await page.getByRole('link', { name: /^Plex/ }).click()
  })
  await page.getByRole('button', { name: 'Add Plex server' }).click()
  const popup = page.waitForEvent('popup')
  await page.getByRole('button', { name: 'Sign in with Plex' }).click()
  const plex = await popup
  await plex.getByRole('button', { name: 'Sign in as the demo user' }).click()
  await expect(page.getByText('Only addresses that DeveMediaManager can reach')).toBeVisible()

  // The account also has an old installation with the same name. The one that answers is chosen, and an error about the other doesn't stay.
  const problem = page.getByText('Unable to connect to Demo at any of its addresses')
  await expect(problem).toBeHidden()
  await expecting([/^screen: Unable to connect to Demo at any of its addresses/], async () => {
    await choose(page.getByRole('combobox', { name: 'Server', exact: true }), /unavailable, last seen 6 months ago/)
    await expect(problem).toBeVisible()
  })
  await choose(page.getByRole('combobox', { name: 'Server', exact: true }), /1\.43\.0\.10162, available/)
  await expect(problem).toBeHidden()

  await page.getByRole('button', { name: 'Save changes' }).click()
  await message('Plex is connected')
  await expect(card('Plex').getByRole('button', { name: 'Choose another server or address' })).toBeVisible()
})

test('one service can have several servers', async () => {
  await page.goto('/services/plex')
  await expecting([/^screen: Unable to connect to Radarr 4K: connection refused/], async () => {
    await page.getByRole('navigation', { name: 'Services' }).getByRole('link', { name: 'Radarr' }).click()
    await expect(page.getByRole('form')).toHaveCount(2)
    await expect(card('Radarr 4K')).toContainText('connection refused')
  })

  await page.getByRole('button', { name: 'Add Radarr server' }).click()
  const added = card('New Radarr server')
  await added.getByLabel('Address').fill(`${fakes}/sonarr`)
  await added.getByLabel('API key').fill('demo')
  await expecting([/^screen: This is the address of Sonarr, not of Radarr/], async () => {
    await added.getByRole('button', { name: 'Test connection' }).click()
    await expect(added).toContainText('This is the address of Sonarr')
  })
  await added.getByRole('button', { name: 'Cancel' }).click()

  await card('Radarr 4K').getByRole('button', { name: 'Delete' }).click()
  await card('Radarr 4K').getByRole('button', { name: 'Are you sure?' }).click()
  await message('Radarr 4K was disconnected')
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
  await page.getByRole('button', { name: 'Apply' }).click()
  await expect(page.getByRole('button', { name: 'Apply' })).toHaveCount(0)
  await expect(page.getByRole('button', { name: /^Size/ })).toContainText('33 GB or more')
  await page.getByRole('button', { name: /^Last watched/ }).click()
  await page.getByLabel('At least').fill('8')
  await page.getByRole('button', { name: 'Apply' }).click()
  await expect(page.getByRole('button', { name: 'Apply' })).toHaveCount(0)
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
  await expect(page.getByRole('button', { name: 'Show entire year' })).toBeVisible()
  await page.getByRole('button', { name: 'Titles' }).click()
})

test('downloads can be seen per tracker', async () => {
  await page.goto('/downloads')
  await expect(page.locator('.download-table').getByRole('row').nth(2)).toBeVisible()
  await page.locator('.bar-list button').first().click()
  await page.getByLabel('Search downloads').fill('nothing is called this')
  await expect(page.getByText('No downloads match these filters.')).toBeVisible()
  await page.getByLabel('Search downloads').fill('')
})

test('a page can be turned off and on', async () => {
  await page.goto('/series')
  await page.getByRole('button', { name: 'Series settings' }).click()
  await page.getByLabel('Enable Series').click()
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

test('new activity pops in at the top, and what someone reads further down stays where it is', async () => {
  const size = page.viewportSize()!
  await page.setViewportSize({ width: 390, height: 500 })
  await page.goto('/activity')
  const rows = page.locator('.row')
  const synced = () => expect.poll(async () => (await (await page.request.get('/api/library/sync')).json()).busy, { timeout: 40_000 }).toBe(false)
  const comingIn = page.locator('.row.pop-enter-active')
  await expect(rows.nth(8)).toBeVisible()
  await synced()
  await expect(comingIn, 'what is there when the page opens').toHaveCount(0)

  await rows.first().getByRole('button').click()
  let count = await rows.count()
  await page.request.post('/api/library/sync')
  await expect(comingIn.first()).toBeVisible({ timeout: 15_000 })
  expect(await rows.count()).toBeGreaterThan(count)
  await expect(rows.first()).toContainText('Sync library')
  await expect(rows.first().getByRole('button')).toHaveAttribute('aria-expanded', 'false')
  await expect(rows.locator('[aria-expanded="true"]'), 'what was open stays open').toHaveCount(1)
  await synced()
  await expect(comingIn).toHaveCount(0)

  const reading = await rows.nth(6).elementHandle()
  const top = () => reading!.evaluate((row) => row.getBoundingClientRect().top)
  await reading!.evaluate((row) => window.scrollBy({ top: row.getBoundingClientRect().top - 120, behavior: 'instant' }))
  const before = await top()
  count = await rows.count()
  await page.request.post('/api/library/sync')
  await expect.poll(() => rows.count(), { timeout: 15_000 }).toBeGreaterThan(count)
  expect(Math.abs((await top()) - before)).toBeLessThan(1)
  await expect(comingIn).toHaveCount(0)
  await synced()
  await page.setViewportSize(size)
})

test('activity that is done leaves the list of what is running', async () => {
  const { items } = await (await page.request.get('/api/activity')).json()
  let running = [{ ...items[0], status: 'Running', summary: null, finishedAt: null }]
  await page.route(/\/api\/activity\?.*status=Running/, (route) => route.fulfill({ json: { items: running, hasMore: false } }))
  await page.goto('/activity')
  await choose(page.getByLabel('Status'), 'Running')
  await expect(page.locator('.row')).toHaveCount(1)
  running = []
  await expect(page.getByText('No activity matches these filters.')).toBeVisible()
  await expect(page.locator('.row')).toHaveCount(0)
})

test('settings are saved, and there can be more accounts', async ({ browser }) => {
  await page.goto('/settings')
  await choose(page.getByLabel('Sync interval'), 'Every 12 hours')
  await page.getByRole('button', { name: 'Save changes' }).click()
  await message('Settings saved')

  await page.getByRole('link', { name: 'Accounts' }).click()
  await page.getByLabel('Username').fill('second')
  await page.getByLabel('Password', { exact: true }).fill('second-password')
  await page.getByRole('button', { name: 'Add account' }).click()
  await expect(page.getByText('second', { exact: true })).toBeVisible()

  const other = await browser.newPage()
  await other.goto('/settings/about')
  await enterUsername(other, 'second')
  await other.getByLabel('Password').fill('wrong password')
  await other.getByRole('button', { name: 'Log in' }).click()
  await expect(other.getByRole('alert')).toContainText('Incorrect username or password.')
  await other.getByLabel('Password').fill('second-password')
  await other.getByRole('button', { name: 'Log in' }).click()
  await expect(other).toHaveURL('/settings/about')
  await other.close()

  await page.getByRole('button', { name: 'Remove' }).click()
  await page.getByRole('button', { name: 'Are you sure?' }).click()
  await message('Account second removed')
})

test('a message stays as long as it should when there was one just before it', async () => {
  await page.goto('/settings')
  const save = async (interval: string) => {
    await choose(page.getByLabel('Sync interval'), interval)
    await page.getByRole('button', { name: 'Save changes' }).click()
    await message('Settings saved')
  }
  await save('Every 6 hours')
  await page.waitForTimeout(2000)
  await save('Every 12 hours')
  await page.waitForTimeout(2200)
  await expect(page.locator('.v-snackbar__content')).toHaveText('Settings saved', { timeout: 1 })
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

const pages = ['/', '/movies', '/movies?tab=excluded', '/series', '/downloads', '/torrents', '/leftovers', '/duplicates', '/activity', '/services', '/services/plex', '/services/radarr', '/services/qbittorrent', '/settings', '/settings/folders', '/settings/accounts', '/settings/about']
const sizes = { desktop: { width: 1500, height: 950 }, foldable: { width: 751, height: 780 }, phone: { width: 390, height: 844 } }

for (const [name, viewport] of Object.entries(sizes)) {
  test(`nothing moves or gets squeezed while a page loads on a ${name}`, async ({ browser }) => {
    test.setTimeout(150_000)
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
    // A sync that ends, "a minute ago" and the free space can change while a page loads. That is no page that moves.
    await waitForJobs(page)
    await expect.poll(async () => (await (await page.request.get('/api/library/sync')).json()).busy, { timeout: 40_000 }).toBe(false)
    await loading.clock.setFixedTime(new Date())
    const space = await (await page.request.get('/api/space')).json()
    // Answers come one by one and slowly, so everything that waits for one is visible for a while.
    let request = 0
    await loading.route('**/api/**', async (route) => {
      const isImage = route.request().url().includes('/poster')
      await new Promise((resolve) => setTimeout(resolve, isImage ? 30 : 80 + (request++ % 4) * 80))
      await (route.request().url().endsWith('/api/space') ? route.fulfill({ json: space }) : route.continue()).catch(() => {})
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
      // The buttons at the top are together, and not half outside of the page.
      const outside = await loading.evaluate(() => {
        const page = document.querySelector('.page')!
        const style = getComputedStyle(page)
        const [left, right] = [page.getBoundingClientRect().left + parseFloat(style.paddingLeft), page.getBoundingClientRect().right - parseFloat(style.paddingRight)]
        return [...document.querySelectorAll<HTMLElement>('.page > header .v-btn')].filter((button) => button.getBoundingClientRect().left < left - 1 || button.getBoundingClientRect().right > right + 1).map((button) => button.getAttribute('aria-label') ?? button.innerText)
      })
      moved.push(...outside.map((text) => `${path}: the button "${text}" is outside of the page`))
    }
    await context.close()
    expect(moved).toEqual([])
  })
}

test('a list fits on every screen, and shows that there is more', async () => {
  const before = page.viewportSize()!
  const table = page.locator('.download-table')
  const bar = page.locator('.list-panel .scroll-bars .y')
  for (const [name, viewport] of Object.entries(sizes)) {
    await page.setViewportSize(viewport)
    await page.goto('/downloads')
    await expect(table.getByRole('row').nth(2)).toBeVisible()
    await expect(bar.locator('.thumb')).toBeVisible()
    const cutOff = await table.locator('.v-table__wrapper').evaluate((element) => element.scrollWidth - element.clientWidth)
    expect(cutOff, `the columns on a ${name}`).toBeLessThanOrEqual(0)
  }

  // On the phone only the size is left. What the other columns say is below the name, and the list can still be sorted by them.
  await expect(table.getByRole('columnheader')).toHaveText(['Name', 'Size'])
  await expect(table.locator('.below').first()).toContainText(/Finished|Failed|Seeding|Downloading/)
  await page.getByRole('button', { name: 'Sorted by Size' }).click()
  await page.getByRole('listbox', { name: 'Sort by' }).or(page.getByRole('list', { name: 'Sort by' })).getByText('Name', { exact: true }).click()
  await page.keyboard.press('Escape')
  await expect(page.getByRole('button', { name: 'Sorted by Name' })).toBeVisible()
  const names = await table.locator('.cell-name').allInnerTexts()
  expect(names).toEqual(names.toSorted((a, b) => a.localeCompare(b)))
  // What is next to the list on a large screen is above it here, and folded.
  await expect(page.locator('.bar-list')).toHaveCount(0)
  await page.getByRole('button', { name: /^Sources/ }).click()
  await expect(page.locator('.bar-list')).toBeVisible()

  // The bar can be dragged.
  await page.setViewportSize(sizes.desktop)
  await page.goto('/downloads')
  const thumb = (await bar.locator('.thumb').boundingBox())!
  const first = await table.locator('.cell-name').first().innerText()
  await page.mouse.move(thumb.x + thumb.width / 2, thumb.y + thumb.height / 2)
  await page.mouse.down()
  await page.mouse.move(thumb.x + thumb.width / 2, thumb.y + thumb.height / 2 + 200, { steps: 4 })
  await page.mouse.up()
  await expect(table.getByText(first, { exact: true })).toHaveCount(0)
  await page.setViewportSize(before)
})

test('after logging out you come back to the page you were on', async () => {
  await page.goto('/')
  await page.getByRole('button', { name: 'Log out' }).click()
  await page.goto('/series')
  await expect(page).toHaveURL('/login?to=/series')
  await enterUsername(page, user.username)
  await page.getByLabel('Password').fill(user.password)
  await page.getByRole('button', { name: 'Log in' }).click()
  await expect(page).toHaveURL('/series')
})
