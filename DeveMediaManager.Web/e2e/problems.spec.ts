import { chmodSync } from 'node:fs'
import { join } from 'node:path'
import { expect, test, type Page } from '@playwright/test'
import { enterUsername, expecting, fakes, message as messageOn, numberIn, setFault, sync, useApp, waitForJobs, waitForSync, waitForSyncOf } from './helpers'

// Everything that can go wrong at home, and what someone sees then. Runs after the other two, on an app that is in use.
const app = useApp()
let page: Page
test.beforeEach(() => void (page = app.page))
test.afterEach(async () => {
  for (const service of ['plextv', 'plex', 'radarr', 'sonarr', 'tautulli', 'seerr', 'qbittorrent', 'nzbget']) await setFault(page, service)
})
test.describe.configure({ timeout: 90_000 })

const message = (text: string | RegExp) => messageOn(page, text)
const count = () => numberIn(page.locator('.summary .num').first())
const dialog = () => page.getByRole('dialog')
const card = (name: string) => page.getByRole('form', { name, exact: true })

async function open(path: string) {
  await page.goto(path)
  await expect(page.locator('.page')).toBeVisible()
  await expect(page.locator('.place-holder')).toHaveCount(0, { timeout: 20_000 })
}

/** Something that the server would only answer in a situation that takes days to come about. */
const answer = (path: string, change: (value: any) => unknown) =>
  page.route(`**/api/${path}`, async (route) => {
    if (route.request().method() !== 'GET') return route.continue()
    const response = await route.fetch()
    await route.fulfill({ response, json: change(await response.json()) })
  })

test('a wrong key is noticed when you test it, and when you save it', async () => {
  await open('/services/radarr')
  await page.getByRole('button', { name: 'Add Radarr server' }).click()
  const added = card('New Radarr server')
  // The same server under another name: the same address twice is refused.
  await added.getByLabel('Address').fill(`${fakes.replace('127.0.0.1', 'localhost')}/radarr`)
  await added.getByLabel('API key').fill('wrong')
  await expecting([/^screen: .*(key|API key)/i], async () => {
    await added.getByRole('button', { name: 'Test connection' }).click()
    await expect(added.locator('.status')).toContainText('The test failed.')
  })
  // What was said about the old key disappears as soon as you change it.
  await added.getByLabel('API key').fill('still wrong')
  await expect(added.locator('.status')).not.toContainText('The test failed.')
  await added.getByLabel('Server name').fill('Second')
  await expecting([/^screen: .*(key|API key)/i], async () => {
    await added.getByRole('button', { name: 'Save changes' }).click()
    await message('Second was saved, but it does not work yet')
    await expect(card('Second').locator('.status')).toBeVisible()
  })
  await expecting([/^screen: /], async () => {
    await open('/services/radarr')
    await card('Second').getByLabel('API key').fill('demo')
    await card('Second').getByRole('button', { name: 'Save changes' }).click()
    await message('Second is connected')
  })
  await card('Second').getByRole('button', { name: 'Delete' }).click()
  await card('Second').getByRole('button', { name: 'Are you sure?' }).click()
  await message('Second is no longer connected')
  await waitForSync(page).catch(() => {})
})

test('an address where nothing is, or something else', async () => {
  await open('/services/qbittorrent')
  const form = page.getByRole('form').first()
  const address = await form.getByLabel('Address').inputValue()
  for (const [wrong, because] of [['http://127.0.0.1:1', 'nothing is listening on that address and port'], [`${fakes}/nzbget`, "isn't qBittorrent"], [`${fakes}/nothing-here`, "isn't qBittorrent"], ['http://not a name', 'address']] as const) {
    await form.getByLabel('Address').fill(wrong)
    await expecting([new RegExp(`^screen: .*${because}`)], async () => {
      await form.getByRole('button', { name: 'Test connection' }).click()
      await expect(form.locator('.status')).toContainText(because)
    })
  }
  await form.getByLabel('Address').fill(address)
  await form.getByRole('button', { name: 'Test connection' }).click()
  await expect(form.locator('.status')).toContainText('The test succeeded.')
})

test.describe('signing in with Plex', () => {
  async function start() {
    await open('/services/plex')
    const popup = page.waitForEvent('popup')
    await page.getByRole('button', { name: /^Sign in (again|with Plex)$/ }).click()
    const plex = await popup
    await expect(plex.getByRole('button', { name: 'Sign in as the demo user' })).toBeVisible()
    return plex
  }

  test('can be cancelled', async () => {
    const plex = await start()
    await expect(page.getByText('Sign in at the Plex window that just opened.')).toBeVisible()
    await plex.close()
    await page.getByRole('button', { name: 'Cancel' }).click()
    await expect(page.getByRole('button', { name: 'Sign in again' })).toBeVisible()
    // Nothing is asked anymore, and nothing comes back later.
    const asked: string[] = []
    page.on('request', (request) => request.url().includes('/plex/sign-in') && asked.push(request.url()))
    await page.waitForTimeout(2500)
    expect(asked).toEqual([])
  })

  test('says when it took too long', async () => {
    const plex = await start()
    await page.request.post(`${fakes}/plextv/expire`)
    await expecting([/^410 GET \/api\/plex\/sign-in\//, /^screen: This sign-in took too long\. Start it again\.$/], async () => {
      await expect(page.getByRole('alert')).toHaveText('This sign-in took too long. Start it again.')
    })
    if (!plex.isClosed()) await plex.close()
    await expect(page.getByRole('button', { name: 'Sign in again' })).toBeVisible()
  })

  test('goes on when plex.tv is away for a moment', async () => {
    const plex = await start()
    await expecting([/^502 GET \/api\/plex\/sign-in\//], async () => {
      await setFault(page, 'plextv', 'Down')
      await page.waitForResponse((response) => response.url().includes('/plex/sign-in/') && response.status() === 502)
      await setFault(page, 'plextv')
    })
    await expect(page.getByRole('alert')).toHaveCount(0)
    await plex.getByRole('button', { name: 'Sign in as the demo user' }).click()
    await expect(page.getByText('Only addresses that work from here')).toBeVisible()
  })

  test('says when plex.tv is not there at all', async () => {
    await open('/services/plex')
    await setFault(page, 'plextv', 'Down')
    await expecting([/^502 POST \/api\/plex\/sign-in/, /^screen: plex\.tv /], async () => {
      await page.getByRole('button', { name: 'Sign in again' }).click()
      await expect(page.getByRole('alert')).toContainText('plex.tv')
    })
  })

  test('works when the browser blocks the window', async () => {
    await open('/services/plex')
    await page.evaluate(() => void (window.open = () => null))
    await page.getByRole('button', { name: 'Sign in again' }).click()
    await expect(page.getByText('Your browser blocked the Plex window.')).toBeVisible()
    const popup = page.waitForEvent('popup')
    await page.getByRole('link', { name: 'Open Plex' }).click()
    const plex = await popup
    await plex.getByRole('button', { name: 'Sign in as the demo user' }).click()
    await expect(page.getByText('Only addresses that work from here')).toBeVisible()
    await plex.close()
  })

  test('says when the account has no server', async () => {
    const plex = await start()
    await plex.getByRole('button', { name: 'Sign in as someone without a server' }).click()
    await expecting([/^screen: This account has no Plex server of its own/], async () => {
      await expect(page.getByRole('alert')).toContainText('This account has no Plex server of its own.')
    })
    // The server that is connected already stays as it is.
    await expect(page.getByRole('button', { name: 'Save changes' }).first()).toBeVisible()
    await open('/services/plex')
    await expect(page.locator('.status')).toContainText('Demo (Plex')
  })
})

for (const [service, fault] of [['radarr', 'Down'], ['radarr', 'Dropped'], ['sonarr', 'Odd'], ['radarr', 'Empty'], ['plex', 'Dropped'], ['tautulli', 'Dropped'], ['seerr', 'Dropped']] as const) {
  test(`nothing disappears when ${service} is ${fault.toLowerCase()} during a sync`, async () => {
    const path = service === 'sonarr' ? '/series' : '/movies'
    await open(path)
    const before = await page.locator('.summary').innerText()
    await setFault(page, service, fault)
    await sync(page)
    await open(path)
    await expect(page.locator('.summary')).toHaveText(before, { useInnerText: true })
    await expect(page.getByText('could not be read')).toBeVisible()
    // The activity says what was wrong.
    await page.goto('/activity?kind=Sync')
    await page.getByRole('button', { name: /Sync library/ }).first().click()
    await expect(page.locator('ol li').first()).toBeVisible()
    await setFault(page, service)
    await sync(page)
    await open(path)
    await expect(page.getByText('could not be read')).toHaveCount(0)
    await expect(page.locator('.summary')).toHaveText(before, { useInnerText: true })
  })
}

test('a title stays when it could not be removed', async () => {
  await open('/movies')
  const before = await count()
  const title = await page.locator('.library-table .name').first().innerText()
  await page.getByRole('checkbox', { name: `Select ${title}`, exact: true }).click()
  await page.getByRole('toolbar').getByRole('button', { name: 'Remove' }).click()
  await setFault(page, 'radarr', 'Down')
  await expecting([new RegExp(`^screen: Remove ${title}.* didn't work\\. Movies isn't available right now`)], async () => {
    await dialog().getByRole('button', { name: /^Remove 1 movie/ }).click()
    await message(new RegExp(`^Remove ${title}.* didn't work`))
  })
  await setFault(page, 'radarr')
  await waitForJobs(page)
  expect(await count()).toBe(before)
  await expect(page.getByText('Waiting to go')).toHaveCount(0)
})

test('an automatic rule that stopped by itself says why', async () => {
  await open('/movies')
  await answer('title-rules/Movie', () => [{ id: 1, name: 'Old movies', kind: 'Movie', filters: { ranges: { idle: [365, null] } }, mode: 'Auto', pausedBecause: 'It found 80 titles, and the last time 3.', lastRunAt: null, lastResult: null }])
  await open('/movies?rule=1')
  await expect(page.getByRole('navigation', { name: 'Rules' }).getByRole('link', { name: /^Old movies/ })).toContainText('Paused')
  const bar = page.getByRole('region', { name: 'The rule Old movies' })
  await expect(bar).toContainText('Paused. It found 80 titles, and the last time 3.')
  await expect(bar.getByRole('button', { name: 'Look at the list' })).toBeVisible()
})

test('leftovers that stopped by themselves say why', async () => {
  await answer('features', (features) => features.map((feature: { key: string }) => (feature.key === 'leftovers' ? { ...feature, mode: 'Auto', pausedBecause: 'There are suddenly 60 leftovers.' } : feature)))
  await open('/leftovers')
  await expect(page.locator('.page').getByRole('status')).toContainText('Paused. There are suddenly 60 leftovers.')
  await expect(page.getByRole('link', { name: /^Leftovers/ }).locator('.v-icon')).toHaveCount(2)
  await page.getByRole('button', { name: 'Look at the list' }).click()
  await expect(dialog()).toContainText('Let leftovers go by themselves?')
})

test('what is something else by now is not removed, and the page shows what it is', async () => {
  let isOld = true
  const old = <T extends { seen: string }>(items: T[]) => items.map((item) => (isOld ? { ...item, seen: 'something else' } : item))
  await answer('library/Movie?*', (library) => ({ ...library, items: old(library.items) }))
  await open('/movies')
  const title = await page.locator('.library-table .name').first().innerText()
  await page.getByRole('checkbox', { name: `Select ${title}`, exact: true }).click()
  await page.getByRole('toolbar').getByRole('button', { name: 'Remove' }).click()
  isOld = false
  await expecting([/^400 POST \/api\/library\/remove/, /^screen: What is known about .* changed since you looked at it\. Look at the list again\.$/], async () => {
    await dialog().getByRole('button', { name: /^Remove 1 movie/ }).click()
    await message(/changed since you looked at it/)
    await expect(dialog()).toHaveCount(0)
  })
  await expect(page.locator('.library-table .name').first()).toHaveText(title)

  isOld = true
  await answer('torrents', (torrents) => ({ ...torrents, torrents: old(torrents.torrents) }))
  await open('/torrents')
  await page.locator('.torrent-table').getByRole('checkbox', { name: /^Select (?!all)/ }).first().click()
  await page.getByRole('toolbar').getByRole('button', { name: 'Remove' }).click()
  await expecting([/^400 POST \/api\/torrents\/remove/, /^screen: What is known about .* changed since you looked at it/], async () => {
    await dialog().getByRole('button', { name: 'Remove 1 torrent' }).click()
    await message(/changed since you looked at it/)
    await expect(dialog()).toHaveCount(0)
  })
})

test('Auto waits until the list was found with the settings of now', async () => {
  let isCurrent = false
  for (const path of ['leftovers', 'duplicates']) await answer(path, (list) => ({ ...list, isCurrent }))
  for (const [path, check] of [['/leftovers', 'Check now'], ['/duplicates', 'Look now']] as const) {
    isCurrent = false
    await open(path)
    await page.getByRole('button', { name: 'Auto', exact: true }).click()
    await expect(dialog()).toContainText('A setting or a service changed since the last check, so this list can be different now.')
    await expect(dialog().getByRole('button', { name: /^Turn on/ })).toBeDisabled()
    isCurrent = true
    await dialog().getByRole('button', { name: check }).click()
    await expect(dialog()).not.toContainText('A setting or a service changed')
    const number = dialog().getByLabel(/^Type/) // Only for a long list.
    if (await number.isVisible()) await number.fill(String(await numberIn(dialog().getByRole('button', { name: /^Turn on/ }))))
    await expect(dialog().getByRole('button', { name: /^Turn on/ })).toBeEnabled()
    await dialog().getByRole('button', { name: 'Cancel' }).click()
    await waitForJobs(page)
  }
})

test('a server that does not know who watched something is named', async () => {
  await answer('library/Movie?*', (library) => ({ ...library, withoutHistory: ['Cabin'] }))
  await open('/movies')
  await page.getByRole('button', { name: 'Last year' }).click()
  await expect(page.locator('.viewing')).toContainText("Cabin has no watch history, so it isn't known what was watched there.")
  await page.getByRole('button', { name: 'Titles', exact: true }).click()
  await open('/')
  await expect(page.locator('.page')).toContainText(/\d+ titles?, as far as is known/)
})

test('without the media folder the pages say what to do', async () => {
  await answer('folders', (folders) => ({ ...folders, isThere: false, canWrite: false }))
  await answer('torrents', (torrents) => ({ ...torrents, hasMedia: false }))
  await answer('leftovers', () => ({ hasMedia: false, isCurrent: true, items: [] }))
  await answer('duplicates', () => ({ hasMedia: false, isCurrent: true, checkedAt: null, sets: [] }))
  await answer('space', (space) => ({ ...space, hasMedia: false }))
  for (const path of ['/torrents', '/leftovers', '/duplicates', '/settings/folders']) {
    await open(path)
    await expect(page.getByRole('heading', { name: "Your media folder isn't connected" })).toBeVisible()
    await expect(page.locator('pre')).toContainText('/path/to/your/data:/media')
  }
  await open('/')
  await page.getByRole('link', { name: 'Show me how' }).click()
  await expect(page).toHaveURL('/settings/folders')
})

test('a media folder that is suddenly gone is not the same as none', async () => {
  let wasThere = true
  await answer('folders', (folders) => ({ ...folders, isThere: false, wasThere, canWrite: false }))
  await open('/settings/folders')
  const warning = page.getByRole('region', { name: 'Media folder' })
  await expect(warning).toContainText('Your media folder was here before, and now it is gone or empty')
  await expect(warning).toContainText('Automatic rules for movies and series wait until it is back.')
  // The app that is tested does have its folder, and says so.
  await expecting([/^400 DELETE \/api\/folders/, /^screen: The media folder is there/], async () => {
    await warning.getByRole('button', { name: 'I took it away' }).click()
    await warning.getByRole('button', { name: 'Are you sure?' }).click()
    await message('The media folder is there, so the app uses it.')
  })
  await page.route('**/api/folders', async (route) => {
    if (route.request().method() !== 'DELETE') return route.fallback()
    wasThere = false
    await route.fulfill({ status: 204 })
  })
  await warning.getByRole('button', { name: 'I took it away' }).click()
  await warning.getByRole('button', { name: 'Are you sure?' }).click()
  await message('Rules no longer wait for the media folder')
  await expect(warning).toHaveCount(0)
  await expect(page.getByRole('heading', { name: "Your media folder isn't connected" })).toBeVisible()
})

test('titles that may have been watched only go by hand, and the page says why', async () => {
  const names: string[] = []
  await answer('library/Movie?*', (library) => {
    const old = library.items.filter((item: { lastWatchedAt: string | null; addedAt: string }) => !item.lastWatchedAt && Date.now() - Date.parse(item.addedAt) > 400 * 86_400_000)
    names.splice(0, 9, ...old.slice(0, 2).map((item: { title: string }) => item.title))
    return { ...library, items: library.items.map((item: { title: string }) => (item.title === names[0] ? { ...item, doubt: 'NotInServer' } : item.title === names[1] ? { ...item, doubt: 'LostByManager', watchers: [] } : { ...item, doubt: null })) }
  })
  await answer('title-rules/Movie', () => [{ id: 1, name: 'Old movies', kind: 'Movie', filters: { ranges: { idle: [365, null] } }, mode: 'Manual', pausedBecause: null, lastRunAt: null, lastResult: null }])
  await open('/movies?rule=1')
  const bar = page.getByRole('region', { name: 'The rule Old movies' })
  await expect(bar).toContainText("1 movie can't be found in Plex, so it isn't known whether someone watched it.")
  await expect(bar).toContainText("1 movie is in Plex, but Radarr can't find the files and may download it again.")
  await expect(bar).toContainText('You can remove those by hand, but it never happens by itself.')

  await page.getByPlaceholder('Search titles').fill(names[0]!)
  await page.locator('.library-table .title-button').first().click()
  const details = page.locator('.drawer')
  await expect(details).toContainText("This movie can't be found in Plex")
  await expect(details).not.toContainText('Nobody has watched this.')
  await details.getByRole('button', { name: 'Remove', exact: true }).click()
  await expect(dialog()).toContainText("This movie can't be found in Plex, so it isn't known whether someone watched it.")
  await dialog().getByRole('button', { name: 'Cancel' }).click()
})

test('a library that the app may not look in can be left out', async () => {
  const { root } = await (await page.request.get('/api/folders')).json()
  const closed = join(root, 'library', 'home-videos')
  const notice = page.getByRole('status').filter({ hasText: new RegExp(`This app may not look in\\s*${closed}\\s*, and Plex has `) })
  const hidden = page.getByRole('region', { name: "Folders that can't be seen" })
  const libraries = page.getByRole('form', { name: 'Libraries of Plex' })
  const recordings = libraries.getByRole('checkbox', { name: 'Home videos' })
  const save = libraries.getByRole('button', { name: 'Save libraries' })
  await open('/movies')
  const before = await count()
  chmodSync(closed, 0)
  try {
    await sync(page)
    for (const path of ['/leftovers', '/torrents']) {
      await open(path)
      await expect(notice).toBeVisible()
    }
    await notice.getByRole('link', { name: 'Look at the folders' }).click()
    await expect(hidden).toContainText(closed)
    await expect(hidden).toContainText(/\d titles of Plex, in Home videos/)
    await expect(hidden).toContainText('These are in Home videos.')
    await hidden.getByRole('link', { name: 'Choose libraries' }).click()
    await expect(page).toHaveURL('/services/plex#libraries')
    await expect(libraries).toBeInViewport({ ratio: 0.9 })

    // Plex being away doesn't look like having no libraries, and nothing is changed then.
    await expect(save).toBeDisabled()
    await recordings.uncheck()
    await setFault(page, 'plex', 'Down')
    await expecting([/^502 PUT \/api\/services\/\d+\/libraries/, /^screen: /], async () => {
      await save.click()
      await expect(libraries.getByRole('alert')).toBeVisible()
    })
    await setFault(page, 'plex')
    await waitForSyncOf(page, async () => {
      await save.click()
      await message('The libraries are saved. The app looks at everything again now')
      await expect(libraries.getByRole('alert')).toHaveCount(0)
    })
    await waitForJobs(page)
    await expect(save).toBeDisabled()
    await expect(recordings).not.toBeChecked()

    for (const path of ['/leftovers', '/torrents', '/settings/folders']) {
      await open(path)
      await expect(notice.or(hidden)).toHaveCount(0)
    }
    await open('/movies')
    const group = page.getByRole('group', { name: 'Plex library' })
    await expect(group.getByRole('button')).toHaveText([/^All libraries$/, /^Kids \d+$/, /^Movies \d+$/])
    expect(await count()).toBeLessThan(before)
    await group.getByRole('link', { name: 'Choose which libraries this app looks at' }).click()
  } finally {
    chmodSync(closed, 0o755)
  }
  await recordings.check()
  await waitForSyncOf(page, () => save.click())
  await waitForJobs(page)
  await open('/movies')
  await expect.poll(count).toBe(before)
})

test('a list that is not known yet is not the same as an empty one', async () => {
  let problem: string | null = null
  await answer('leftovers', (leftovers) => ({ ...leftovers, isCurrent: false, problem, items: [] }))
  await open('/leftovers')
  await expect(page.getByRole('heading', { name: 'Not known yet' })).toBeVisible()
  problem = "Plex can't be reached."
  await open('/leftovers')
  await expect(page.getByRole('status').filter({ hasText: problem })).toBeVisible()
  await expect(page.getByRole('heading', { name: 'Not known yet' })).toBeVisible()
  await expect(page.getByRole('heading', { name: 'Nothing stayed behind' })).toHaveCount(0)
})

test('a problem of the app itself is shown, and goes away', async () => {
  for (const [path, request] of [['/movies', 'library/Movie?*'], ['/torrents', 'torrents'], ['/leftovers', 'leftovers'], ['/duplicates', 'duplicates'], ['/activity', 'activity?*'], ['/settings/folders', 'folders'], ['/settings', 'settings']] as const) {
    await page.route(`**/api/${request}`, (route) => route.fulfill({ status: 500, body: '' }))
    await expecting([/^500 GET /, /^screen: Something went wrong \(500\)\. The log of the app says more\.$/], async () => {
      await page.goto(path)
      await message('Something went wrong (500). The log of the app says more.')
      // A page can ask for the same thing twice when it opens, and the second answer is as wrong as the first.
      await page.waitForLoadState('networkidle')
      await page.unroute(`**/api/${request}`)
    })
    await open(path)
  }
})

test('the app being away is not the same as having nothing', async () => {
  await open('/movies')
  const before = await count()
  const title = await page.locator('.library-table .name').first().innerText()
  await page.getByRole('checkbox', { name: `Select ${title}`, exact: true }).click()
  await page.route('**/api/**', (route) => route.abort('connectionrefused'))
  await expecting([/^net::ERR_CONNECTION_REFUSED POST /, /^net::ERR_CONNECTION_REFUSED /, /^screen: The app can't be reached\. Is it still running\?$/], async () => {
    await page.getByRole('toolbar').getByRole('button', { name: 'Exclude' }).click()
    await message("The app can't be reached. Is it still running?")
    await page.unroute('**/api/**')
  })
  expect(await count()).toBe(before)
})

test('someone who is logged out elsewhere logs in and goes on', async () => {
  await open('/torrents')
  await page.context().clearCookies()
  await expecting([/^401 GET /, /^screen: Log in again\.$/], async () => {
    await page.getByRole('link', { name: 'Leftovers' }).click()
    await expect(page).toHaveURL('/login?to=/leftovers')
  })
  await enterUsername(page, 'demo')
  await page.getByLabel('Password').fill('demo-password')
  await page.getByRole('button', { name: 'Log in' }).click()
  await expect(page).toHaveURL('/leftovers')
})
