// Runs the whole app against the real services of lab.mjs, and looks on the disk and in every service whether what the
// app says is true. Build the solution first. The app removes a lot here, so start with a new lab every time:
//
//   node lab/lab.mjs down && node lab/lab.mjs up && node --test lab/test.mjs
//
// .github/workflows/real-services.yml does this every week, because the images of the services change.
import assert from 'node:assert/strict'
import { execFileSync, spawn } from 'node:child_process'
import { existsSync, mkdtempSync, readdirSync, renameSync, rmSync, statSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { basename, join } from 'node:path'
import { after, before, test } from 'node:test'

const root = join(import.meta.dirname, '..')
const lab = JSON.parse(execFileSync(process.execPath, [join(import.meta.dirname, 'lab.mjs'), 'status'], { encoding: 'utf8' }))
const app = 'http://127.0.0.1:19010'
const config = mkdtempSync(join(tmpdir(), 'devemediamanager-lab-app-'))
const onDisk = (...path) => join(lab.media, ...path)
const inode = (path) => statSync(path).ino
let cookie = ''
let server
/** What the last test may see as failed. */
const expected = []

async function api(method, path, body) {
  const response = await fetch(`${app}/api${path}`, { method, headers: { cookie, ...(body !== undefined && { 'Content-Type': 'application/json' }) }, body: body === undefined ? undefined : JSON.stringify(body) })
  const text = await response.text()
  if (!response.ok) throw new Error(`${method} ${path} answered ${response.status}: ${text}`)
  if (response.headers.has('set-cookie')) cookie = response.headers.getSetCookie().map((value) => value.split(';')[0]).join('; ')
  return text ? JSON.parse(text) : null
}

/** Asks a service itself, past the app. */
async function ask(type, path, { headers = {}, ...options } = {}) {
  const service = lab.services.find((item) => item.type === type)
  const key = type === 'plex' ? { 'X-Plex-Token': service.apiKey, Accept: 'application/json' } : service.apiKey ? { 'X-Api-Key': service.apiKey } : {}
  const response = await fetch(service.url + path, { headers: { ...key, ...headers }, ...options })
  if (!response.ok) throw new Error(`${type} ${path} answered ${response.status}`)
  return response.json()
}

async function logInToClient() {
  const { url, username, password } = lab.services.find((item) => item.type === 'qbittorrent')
  const login = await fetch(`${url}/api/v2/auth/login`, { method: 'POST', body: new URLSearchParams({ username, password }) })
  return { url, headers: { cookie: login.headers.getSetCookie().map((value) => value.split(';')[0]).join('; ') } }
}

const torrentsInClient = async () => ask('qbittorrent', '/api/v2/torrents/info', { headers: (await logInToClient()).headers })

async function nzbgetHistory() {
  const { username, password } = lab.services.find((item) => item.type === 'nzbget')
  return (await ask('nzbget', '/jsonrpc', { method: 'POST', headers: { Authorization: `Basic ${btoa(`${username}:${password}`)}` }, body: JSON.stringify({ method: 'history', params: [false], id: 1 }) })).result
}

async function until(what, check, seconds = 90) {
  for (const end = Date.now() + seconds * 1000; Date.now() < end; await new Promise((resolve) => setTimeout(resolve, 500))) {
    const value = await check()
    if (value) return value
  }
  throw new Error(`Waited ${seconds} seconds until ${what}`)
}

const idle = () => until('everything is done', async () => (await api('GET', '/jobs')).jobs.length === 0 && !(await api('GET', '/library/sync')).busy)
const newest = async (title) => {
  const activity = (await api('GET', '/activity')).items.find((item) => item.title.includes(title))
  assert.ok(activity, `there is no activity about ${title}`)
  return { ...activity, steps: await api('GET', `/activity/${activity.id}/steps`) }
}
const describe = (activity) => `${activity.title}: ${activity.summary}\n${activity.steps.map((step) => `  [${step.level}] ${step.message} ${step.path ?? ''}`).join('\n')}`
const succeeded = (activity) => assert.equal(activity.status, 'Succeeded', describe(activity))

async function titles(kind) {
  return (await api('GET', `/library/${kind}`)).items
}
const title = async (kind, name) => (await titles(kind)).find((item) => item.title === name)

async function sync() {
  const before = (await api('GET', '/library/sync')).syncedAt
  await api('POST', '/library/sync')
  await until('the sync is done', async () => {
    const now = await api('GET', '/library/sync')
    return !now.busy && now.syncedAt !== before
  })
  await idle()
}

before(async () => {
  assert.equal(lab.services.length, 7, 'start the lab first: node lab/lab.mjs up')
  const output = join(root, 'DeveMediaManager/bin', process.env.CONFIGURATION ?? 'Debug', 'net11.0/DeveMediaManager.dll')
  server = spawn('dotnet', [output], { cwd: join(root, 'DeveMediaManager'), env: { ...process.env, ASPNETCORE_URLS: app, ConfigDirectory: config, MediaDirectory: lab.media, Logging__LogLevel__Default: 'Warning' }, stdio: 'inherit' })
  await until('the app runs', () => fetch(`${app}/health`).then((response) => response.ok, () => false))
  await api('POST', '/account/setup', { username: 'demo', password: 'demo-password' })
})

after(() => {
  server?.kill()
  rmSync(config, { recursive: true, force: true })
})

test('every service is connected', async () => {
  for (const { type, url, apiKey, username, password } of lab.services) {
    if (apiKey) {
      const wrong = await api('POST', '/services/test', { type, url, apiKey: 'wrong' })
      if (type !== 'plex') assert.equal(wrong.problem, 'Refused', `${type} with a wrong key: ${JSON.stringify(wrong)}`)
    } else {
      const wrong = await api('POST', '/services/test', { type, url, username, password: 'wrong' })
      assert.equal(wrong.problem, 'Refused', `${type} with a wrong password: ${JSON.stringify(wrong)}`)
    }
    const { succeeded, message } = await api('POST', '/services/test', { type, url, apiKey, username, password })
    assert.ok(succeeded, `${type}: ${message}`)
    await api('POST', '/services', { type, url, apiKey, username, password })
  }
  await idle()
  await sync()
  succeeded(await newest('Sync library'))
})

test('the library is complete', async () => {
  const [movies, series] = [await titles('Movie'), await titles('Series')]
  assert.deepEqual(movies.filter((item) => item.sizeBytes > 0).map((item) => item.title).sort(), ['Charade', 'Night of the Living Dead', 'Nosferatu', 'The General'])
  assert.deepEqual(series.map((item) => item.title).sort(), ['The Beverly Hillbillies', 'The Lucy Show'])
  for (const item of [...movies.filter((movie) => movie.sizeBytes > 0), ...series]) assert.equal(item.library, item.seasons.length > 0 ? 'TV Shows' : 'Movies', `the Plex library of ${item.title}`)
  assert.deepEqual(series.find((item) => item.title === 'The Lucy Show').seasons.filter((season) => season.episodeFileCount > 0).map((season) => [season.number, season.episodeFileCount]), [[1, 15], [2, 1]])
  for (const item of series) assert.ok(item.newestEpisodeAt, `when the newest episode of ${item.title} came in`)
  assert.deepEqual([...movies, ...series].filter((item) => item.doubt).map((item) => `${item.title}: ${item.doubt}`), [], 'everything of Radarr and Sonarr is found in Plex')
  // What was watched, by whom, and who asked for it.
  assert.ok(movies.find((item) => item.title === 'Charade').watchers.length >= 1)
  assert.ok(series.find((item) => item.title === 'The Beverly Hillbillies').watchers.length >= 1)
  assert.equal(movies.find((item) => item.title === 'Night of the Living Dead').watchers.length, 0)
  assert.equal(movies.find((item) => item.title === 'Charade').requests.length, 1)
  assert.deepEqual(series.find((item) => item.title === 'The Beverly Hillbillies').requests.flatMap((request) => request.seasons).sort(), [1, 2])
})

test('the folders are found', async () => {
  const folders = await api('GET', '/folders')
  assert.ok(folders.isThere && folders.canWrite)
  const found = Object.fromEntries(folders.services.map((service) => [service.type, service.folders.map((folder) => [folder.service, folder.here, folder.isCertain])]))
  for (const type of ['radarr', 'sonarr', 'qbittorrent', 'nzbget']) {
    assert.ok(found[type].length > 0, `no folder of ${type}`)
    for (const [service, here, isCertain] of found[type]) {
      assert.ok(isCertain, `${type}: ${service}`)
      assert.equal(here, service.replace(/^\/data/, lab.media))
    }
  }
})

test('Radarr and Sonarr count the same as their list of files', async () => {
  // Before it removes something, the app compares the two. If they could differ by themselves, nothing would ever go.
  for (const movie of (await ask('radarr', '/api/v3/movie')).filter((item) => item.hasFile)) {
    const files = await ask('radarr', `/api/v3/moviefile?movieId=${movie.id}`)
    assert.equal(files.reduce((sum, file) => sum + file.size, 0), movie.sizeOnDisk, movie.title)
  }
  for (const series of await ask('sonarr', '/api/v3/series')) {
    const files = await ask('sonarr', `/api/v3/episodefile?seriesId=${series.id}`)
    for (const season of series.seasons) assert.equal(files.filter((file) => file.seasonNumber === season.seasonNumber).reduce((sum, file) => sum + file.size, 0), season.statistics.sizeOnDisk, `${series.title}, season ${season.seasonNumber}`)
  }
})

const torrent = async (name) => (await api('GET', '/torrents')).torrents.find((item) => item.name.startsWith(name))

test('every torrent is judged right', async () => {
  await api('POST', '/torrents/check')
  await idle()
  const { torrents } = await api('GET', '/torrents')
  const uses = Object.fromEntries(torrents.map((item) => [item.name, item.use]))
  assert.deepEqual(uses, {
    'Charade.1963.1080p.WEB.H264-LAB': 'InUse',
    'The.General.1926.720p.WEB.H264-LAB.mkv': 'InUse',
    'The.Lucy.Show.S01.1080p.WEB.H264-LAB': 'PartlyInUse',
    // Radarr never had these, but they are not even a day old.
    'D.O.A.1950.1080p.WEB.H264-LAB': 'WaitingForImport',
    'Nosferatu.1922.720p.WEB.H264-LAB.mkv': 'WaitingForImport',
  }, torrents.map((item) => `${item.name}: ${item.explanation}`).join('\n'))
  assert.equal((await torrent('Charade')).tracker, 'tracker.alpha.example')
  assert.ok(torrents.every((item) => !item.canGo), 'nothing may go without a rule')
})

test('a movie goes everywhere', async () => {
  const movie = await title('Movie', 'Charade')
  const folder = onDisk('library/movies/Charade (1963)')
  assert.ok(existsSync(folder))
  await assert.rejects(api('POST', '/library/remove', { items: [{ id: movie.id, seen: 'something else' }] }), /has changed since the list was loaded/)
  // Radarr removes the whole folder, so the app has to say what else was in it.
  writeFileSync(join(folder, 'notes.txt'), 'Someone put this here.')
  await api('POST', '/library/remove', { items: [{ id: movie.id, seen: movie.seen }] })
  await idle()
  const activity = await newest('Remove Charade')
  succeeded(activity)
  assert.equal(activity.bytesFreed, 22, 'the torrent still has the movie')
  assert.ok(activity.steps.some((step) => step.path === join(folder, 'notes.txt') && step.message.startsWith('Also deleting this file')), describe(activity))
  assert.match(activity.summary, /still in use by a download/)

  assert.ok(!existsSync(folder), 'the folder is still there')
  assert.ok(existsSync(onDisk('downloads/torrents/radarr/Charade.1963.1080p.WEB.H264-LAB/Charade.1963.1080p.WEB.H264-LAB.mkv')), 'the torrent lost its file')
  assert.ok(!(await ask('radarr', '/api/v3/movie')).some((item) => item.tmdbId === movie.tmdbId || item.title === 'Charade'), 'Radarr still has it')
  assert.ok((await ask('radarr', '/api/v3/exclusions')).some((item) => item.movieTitle === 'Charade'), 'a list can add it again')
  assert.ok(!(await ask('seerr', '/api/v1/request?take=50&filter=all')).results.some((request) => request.media.tmdbId === 4808), 'Seerr still has the request')
  await until('Plex forgets it', async () => !(await ask('plex', '/library/sections/1/all')).MediaContainer.Metadata.some((item) => item.title === 'Charade'))
  assert.equal(await title('Movie', 'Charade'), undefined)
  await sync()
  assert.equal(await title('Movie', 'Charade'), undefined, 'it came back after a sync')
})

test('its torrent goes when the tracker has a rule', async () => {
  await api('POST', '/torrents/check')
  await idle()
  assert.equal((await torrent('Charade')).use, 'NoLongerNeeded')
  await api('PUT', '/torrents/rules', { tracker: 'tracker.alpha.example', mode: 'Manual', minimumDays: 1000, minimumRatio: null })
  await idle()
  const waiting = await torrent('Charade')
  assert.ok(!waiting.canGo && waiting.canGoAt, waiting.explanation)

  await api('PUT', '/torrents/rules', { tracker: 'tracker.alpha.example', mode: 'Manual', minimumDays: 0, minimumRatio: null })
  await idle()
  const { torrents } = await api('GET', '/torrents')
  // The season pack frees less than the 5 GB of the setting, so that one stays.
  assert.deepEqual(torrents.filter((item) => item.canGo).map((item) => item.name), ['Charade.1963.1080p.WEB.H264-LAB'])
  const going = await torrent('Charade')
  await api('POST', '/torrents/remove', [{ clientId: going.clientId, hash: going.hash, seen: going.seen }])
  await idle()
  const activity = await newest('Remove the torrent Charade')
  succeeded(activity)
  assert.ok(activity.bytesFreed > 0, describe(activity))
  assert.ok(!existsSync(onDisk('downloads/torrents/radarr/Charade.1963.1080p.WEB.H264-LAB')), 'the files are still there')
  assert.ok(!(await torrentsInClient()).some((item) => item.name.startsWith('Charade')), 'qBittorrent still has it')
})

test('a torrent that is partly used goes when it frees enough, and the library keeps its files', async () => {
  await api('PUT', '/features/torrents', { enabled: true, options: { partlyUsedGigabytes: 0 } })
  await idle()
  const pack = await torrent('The.Lucy.Show')
  assert.ok(pack.canGo, pack.explanation)
  const season = onDisk('library/series/The Lucy Show (1962)/Season 1') // Sonarr's own name for it.
  const before = readdirSync(season).length
  await api('POST', '/torrents/remove', [{ clientId: pack.clientId, hash: pack.hash, seen: pack.seen }])
  await idle()
  const activity = await newest('Remove the torrent The.Lucy.Show')
  assert.ok(activity.steps.some((step) => /^\S+ deleted all \d+ files$/.test(step.message)), describe(activity))
  succeeded(activity)
  assert.equal(activity.bytesFreed, pack.freesBytes, describe(activity))
  assert.ok(!existsSync(onDisk('downloads/torrents/sonarr/The.Lucy.Show.S01.1080p.WEB.H264-LAB')))
  assert.equal(readdirSync(season).length, before)
})

test('one season goes', async () => {
  const series = await title('Series', 'The Beverly Hillbillies')
  const queue = async () => (await ask('sonarr', '/api/v3/queue?page=1&pageSize=50')).records.filter((row) => row.seriesId && row.seasonNumber === 1)
  await until('Sonarr is stuck on an episode', async () => (await queue()).length > 0)
  await api('POST', '/library/remove', { items: [{ id: series.id, seasons: [1], seen: series.seen }] })
  await idle()
  const activity = await newest('The Beverly Hillbillies')
  succeeded(activity)
  assert.ok(activity.bytesFreed > 0, describe(activity))
  const folder = onDisk('library/series/The Beverly Hillbillies (1962)')
  assert.ok(!existsSync(join(folder, 'Season 01')) || !readdirSync(join(folder, 'Season 01')).some((file) => file.endsWith('.mkv')))
  assert.equal(readdirSync(join(folder, 'Season 02')).filter((file) => file.endsWith('.mkv')).length, 2)
  const inSonarr = (await ask('sonarr', '/api/v3/series')).find((item) => item.title === 'The Beverly Hillbillies')
  assert.equal(inSonarr.seasons.find((season) => season.seasonNumber === 1).monitored, false, 'Sonarr would download it again')
  assert.equal(inSonarr.seasons.find((season) => season.seasonNumber === 2).monitored, true)
  assert.deepEqual(await queue(), [], 'a download would bring it back')
  assert.match(describe(activity), /Removed "The\.Beverly\.Hillbillies\.S01E05.*from the queue/)
  await sync()
  assert.deepEqual((await title('Series', 'The Beverly Hillbillies')).seasons.filter((season) => season.episodeFileCount > 0).map((season) => season.number), [2])
})

test('a whole series goes by a rule, and not when it is excluded', async () => {
  const filters = { ranges: { size: [null, 100], age: [30, null] } }
  const all = await titles('Series')
  const rule = await api('POST', '/title-rules/Series', { name: 'Small series', filters, mode: 'Manual' })
  const kept = await title('Series', 'The Beverly Hillbillies')
  await api('POST', '/kept', { itemIds: [kept.id], ruleId: rule.id })
  const preview = await api('POST', '/title-rules/Series/preview', { filters, ruleId: rule.id })
  const found = all.filter((item) => item.id !== kept.id)
  assert.deepEqual(preview.ids, found.map((item) => item.id), JSON.stringify(preview))
  assert.equal(preview.mistake, null)
  await api('PUT', `/title-rules/${rule.id}`, { name: 'Small series', filters, mode: 'Auto', confirmed: found.map((item) => item.seen) })
  await idle()
  const activity = await newest('Remove The Lucy Show')
  succeeded(activity)
  assert.match(activity.reason, /Matches the rule "Small series"/)
  assert.ok(!existsSync(onDisk('library/series/The Lucy Show (1962)')))
  assert.deepEqual((await ask('sonarr', '/api/v3/series')).map((item) => item.title), ['The Beverly Hillbillies'])
  assert.ok((await ask('sonarr', '/api/v3/importlistexclusion')).some((item) => item.title === 'The Lucy Show'))
  await api('PUT', `/title-rules/${rule.id}`, { name: 'Small series', filters, mode: 'Manual' })
})

test('leftovers are recognized and removed', async () => {
  await api('PUT', '/features/leftovers', { enabled: true, mode: 'Manual', options: { minimumDays: 1, reasons: ['Suspicious', 'Failed', 'Imported'] } })
  await api('POST', '/leftovers/check')
  await idle()
  const { items } = await api('GET', '/leftovers')
  const reasonOf = (name) => items.find((item) => item.name.startsWith(name))?.reason
  assert.equal(reasonOf('The.Beverly.Hillbillies.S02E03'), 'Suspicious', JSON.stringify(items, null, 1))
  assert.ok(items.find((item) => item.name.startsWith('Detour')) && !['Suspicious', 'Failed', 'Imported'].includes(reasonOf('Detour')))
  assert.ok(items.find((item) => item.name.startsWith('One.Step.Beyond')))
  assert.ok(!items.some((item) => item.path.endsWith('/tv') || item.path.endsWith('/movies')), 'a folder of a category is not a leftover')

  for (const item of items.filter(({ reason }) => ['WithoutTorrent', 'Unknown'].includes(reason))) assert.match(item.explanation, /library|folder is empty/, `${item.name}: ${item.explanation}`)

  const fake = items.find((item) => item.reason === 'Suspicious')
  await api('POST', '/leftovers/remove', [{ path: fake.path, seen: fake.seen }])
  await idle()
  const activity = await newest(basename(fake.path))
  succeeded(activity)
  assert.ok(!existsSync(fake.path))
  assert.ok(existsSync(onDisk('downloads/usenet/completed/tv')), 'the folder of the category has to stay')
  assert.ok(!(await nzbgetHistory()).some((item) => item.Name.startsWith('The.Beverly.Hillbillies.S02E03')), 'NZBGet still has it in its history')
})

test('nothing goes while the disk of Radarr is not there', async () => {
  const [movies, away] = [onDisk('library/movies'), onDisk('library/movies-away')]
  const movie = await title('Movie', 'The General')
  renameSync(movies, away)
  try {
    await api('POST', '/library/remove', { items: [{ id: movie.id, seen: movie.seen }] })
    await idle()
    const activity = await newest('Remove The General')
    assert.equal(activity.status, 'Failed', describe(activity))
    assert.match(activity.summary, /root folder .* is missing/)
  } finally {
    renameSync(away, movies)
  }
  assert.ok((await ask('radarr', '/api/v3/movie')).some((item) => item.title === 'The General'), 'Radarr forgot it')
  expected.push(/^Remove The General/)
})

test('what qBittorrent moves to a recycle bin gives no space back', async () => {
  const { url, headers } = await logInToClient()
  const choose = (option) => fetch(`${url}/api/v2/app/setPreferences`, { method: 'POST', headers, body: new URLSearchParams({ json: JSON.stringify({ torrent_content_remove_option: option }) }) })
  const chosen = async () => (await ask('qbittorrent', '/api/v2/app/preferences', { headers })).torrent_content_remove_option
  assert.equal(await chosen(), 'Delete')
  assert.ok((await choose('MoveToTrash')).ok)
  assert.equal(await chosen(), 'MoveToTrash')
  try {
    const going = await torrent('Nosferatu')
    await api('POST', '/torrents/remove', [{ clientId: going.clientId, hash: going.hash, seen: going.seen }])
    await idle()
    const activity = await newest('Remove the torrent Nosferatu')
    succeeded(activity)
    assert.equal(activity.bytesFreed, 0, describe(activity))
    assert.match(activity.summary, /moved the files to the recycling bin/)
    assert.ok(!existsSync(onDisk('downloads/torrents/Nosferatu.1922.720p.WEB.H264-LAB.mkv')))
  } finally {
    await choose('Delete')
  }
})

test('duplicates become one file', async () => {
  const copies = ['downloads/torrents/D.O.A.1950.1080p.WEB.H264-LAB/D.O.A.1950.1080p.WEB.H264-LAB.mkv', 'downloads/usenet/completed/tv/One.Step.Beyond.S01E01.720p.WEB.H264-LAB/One.Step.Beyond.S01E01.720p.WEB.H264-LAB.mkv'].map((path) => onDisk(path))
  assert.notEqual(inode(copies[0]), inode(copies[1]))
  await api('PUT', '/features/duplicates', { enabled: true, mode: 'Manual', options: { hour: 4, everyDays: 7, minimumMegabytes: 1 } })
  await api('POST', '/duplicates/check')
  await idle()
  const { sets } = await api('GET', '/duplicates')
  const set = sets.find((item) => item.files.some((file) => file.path === copies[0]))
  assert.ok(set, JSON.stringify(await newest('Look for duplicates'), null, 1))
  await api('POST', '/duplicates/link', [set.id])
  await idle()
  const activity = await newest('Hardlink the copies')
  succeeded(activity)
  assert.equal(activity.bytesFreed, set.freesBytes)
  assert.equal(inode(copies[0]), inode(copies[1]))
  // The torrent still is what it was.
  const doa = (await torrentsInClient()).find((item) => item.name.startsWith('D.O.A.'))
  assert.equal(doa.progress, 1)
  assert.ok(!/missing|error/i.test(doa.state), doa.state)
})

test('nothing went wrong in the end', async () => {
  await sync()
  const { items } = await api('GET', '/activity')
  assert.deepEqual(items.filter((item) => item.status !== 'Succeeded' && !expected.some((pattern) => pattern.test(item.title))).map((item) => `${item.title}: ${item.summary}`), [])
})
