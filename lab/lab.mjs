// Starts the real services in containers, with a small library of public domain titles, to try the app and its tests out
// on something else than our own stand-ins. Needs Docker, Node.js 26 and an internet connection (Radarr, Sonarr and
// Seerr look the titles up). Nothing needs an account, and nothing leaves this computer but those lookups.
//
//   node lab/lab.mjs up       starts everything and fills it. What is already there stays.
//   node lab/lab.mjs status   prints where the services are, as JSON: { media, services: [{ type, url, apiKey?, username?, password? }] }
//   node lab/lab.mjs down     removes the containers and all their data
//
// LAB_DIR is the folder for the data; by default one in the folder for temporary files. All services share its "media"
// folder: Plex sees it as /media and the others as /data, so hard links between downloads and library are possible.
//
//   library/movies, library/series      what Radarr, Sonarr and Plex manage
//   downloads/torrents                  what qBittorrent has, partly hard linked to the library
//   downloads/usenet/completed          what NZBGet has finished
import { execFileSync, spawnSync } from 'node:child_process'
import { createHash, pbkdf2Sync, randomBytes } from 'node:crypto'
import { appendFileSync, chmodSync, copyFileSync, existsSync, mkdirSync, readdirSync, readFileSync, rmSync, statSync, utimesSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { basename, dirname, join } from 'node:path'
import { DatabaseSync } from 'node:sqlite'
import { PART } from './files.mjs'

const dir = process.env.LAB_DIR ?? join(tmpdir(), 'devemediamanager-lab')
const media = join(dir, 'media')
const NETWORK = 'dmm-lab'
// Only for these containers, which can only be reached from this computer.
const KEYS = { radarr: '1ab00000000000000000000000000001', sonarr: '1ab00000000000000000000000000002', tautulli: '1ab00000000000000000000000000006', seerr: Buffer.from('devemediamanager-lab-seerr-key').toString('base64'), plex: 'lab' }
const LOGIN = { username: 'lab', password: 'lab-password' }
const FFMPEG = 'mwader/static-ffmpeg:7.1'
const [uid, gid] = [process.getuid?.() ?? 1000, process.getgid?.() ?? 1000]
const owner = ['-e', `PUID=${uid}`, '-e', `PGID=${gid}`, '-e', 'TZ=Etc/UTC']
const shared = ['-v', `${media}:/data`]

const services = {
  radarr: { port: 19001, inside: 7878, image: 'lscr.io/linuxserver/radarr:latest', ready: '/ping', options: [...owner, ...shared, '-e', `RADARR__AUTH__APIKEY=${KEYS.radarr}`, '-e', 'RADARR__AUTH__METHOD=External', '-v', `${dir}/radarr:/config`] },
  sonarr: { port: 19002, inside: 8989, image: 'lscr.io/linuxserver/sonarr:latest', ready: '/ping', options: [...owner, ...shared, '-e', `SONARR__AUTH__APIKEY=${KEYS.sonarr}`, '-e', 'SONARR__AUTH__METHOD=External', '-v', `${dir}/sonarr:/config`] },
  // Refuses every login when the port in the address isn't its own, so that is the same on both sides.
  qbittorrent: { port: 19003, inside: 19003, image: 'lscr.io/linuxserver/qbittorrent:latest', ready: '/', options: [...owner, ...shared, '-e', 'WEBUI_PORT=19003', '-v', `${dir}/qbittorrent:/config`] },
  nzbget: { port: 19004, inside: 6789, image: 'nzbgetcom/nzbget:latest', ready: '/', options: [...owner, ...shared, '-e', `NZBGET_USER=${LOGIN.username}`, '-e', `NZBGET_PASS=${LOGIN.password}`, '-v', `${dir}/nzbget:/config`] },
  plex: { port: 19005, inside: 32400, image: 'lscr.io/linuxserver/plex:latest', ready: '/identity', options: [...owner, '-e', 'VERSION=docker', '-v', `${dir}/plex:/config`, '-v', `${media}:/media`] },
  tautulli: { port: 19006, inside: 8181, image: 'ghcr.io/tautulli/tautulli:latest', ready: '/status', options: [...owner, '-v', `${dir}/tautulli:/config`] },
  seerr: { port: 19007, inside: 5055, image: 'ghcr.io/seerr-team/seerr:latest', ready: '/api/v1/status', options: ['-e', 'TZ=Etc/UTC', '-v', `${dir}/seerr:/app/config`] },
  // Has Node.js, so there is no other image needed for the server with the files to download.
  files: { image: 'ghcr.io/seerr-team/seerr:latest', options: ['-u', '0', '--entrypoint', 'node', '-v', `${import.meta.dirname}:/lab:ro`, '-v', `${dir}/files:/files:ro`], command: ['/lab/files.mjs', 'serve'] },
}

const docker = (...args) => execFileSync('docker', args, { encoding: 'utf8', stdio: ['ignore', 'pipe', 'pipe'] }).trim()
const container = (name) => `dmm-lab-${name}`
const urlOf = (name) => `http://127.0.0.1:${services[name].port}`
const log = (text) => console.error(text)
const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms))

async function until(what, check, seconds = 120) {
  const end = Date.now() + seconds * 1000
  let problem
  while (Date.now() < end) {
    try {
      const result = await check()
      if (result) return result
      problem = undefined
    } catch (error) {
      problem = error
    }
    await sleep(1000)
  }
  throw new Error(`This took too long: ${what}`, { cause: problem })
}

async function call(name, method, path, { body, headers = {} } = {}) {
  const isForm = body instanceof FormData || body instanceof URLSearchParams
  const response = await fetch(urlOf(name) + path, { method, headers: { Accept: 'application/json', ...(body && !isForm ? { 'Content-Type': 'application/json' } : {}), ...headers }, body: body && !isForm ? JSON.stringify(body) : body })
  const text = await response.text()
  if (!response.ok) throw new Error(`${name} ${method} ${path}: ${response.status} ${text.slice(0, 600)}`)
  return response.headers.get('content-type')?.includes('json') && text ? JSON.parse(text) : text
}

/** Radarr and Sonarr. */
const servarr = (name) => (method, path, body) => call(name, method, `/api/v3${path}`, { body, headers: { 'X-Api-Key': KEYS[name] } })
const radarr = servarr('radarr')
const sonarr = servarr('sonarr')
const plex = (method, path, headers = {}) => call('plex', method, path, { headers: { 'X-Plex-Token': KEYS.plex, ...headers } })
const seerr = (method, path, body, user = 1) => call('seerr', method, `/api/v1${path}`, { body, headers: { 'X-Api-Key': KEYS.seerr, 'X-Api-User': String(user) } })
const nzbget = async (method, ...params) => (await call('nzbget', 'POST', '/jsonrpc', { body: { method, params, id: 1 }, headers: { Authorization: `Basic ${btoa(`${LOGIN.username}:${LOGIN.password}`)}` } })).result
let session
async function qbittorrent(method, path, form) {
  session ??= (await fetch(`${urlOf('qbittorrent')}/api/v2/auth/login`, { method: 'POST', body: new URLSearchParams(LOGIN) })).headers.get('set-cookie').split(';')[0]
  return call('qbittorrent', method, `/api/v2${path}`, { body: form instanceof FormData || !form ? form : new URLSearchParams(form), headers: { Cookie: session } })
}

const subnet = () => docker('network', 'inspect', NETWORK, '-f', '{{range .IPAM.Config}}{{.Subnet}} {{end}}').split(' ')[0]

/** Docker picks a free range of addresses, but only gives out fixed addresses when the range was asked for. */
function makeNetwork() {
  if (spawnSync('docker', ['network', 'inspect', NETWORK]).status === 0) return
  docker('network', 'create', NETWORK)
  const range = subnet()
  docker('network', 'rm', NETWORK)
  docker('network', 'create', '--subnet', range, NETWORK)
}

/** Without an account, Plex only answers to its address and not to a name, so the others need an address that stays. */
const plexAddress = () => subnet().replace(/\d+\/\d+$/, '200')

function start(name) {
  const { port, inside, image, options, command = [] } = services[name]
  const state = spawnSync('docker', ['inspect', '-f', '{{.State.Running}}', container(name)], { encoding: 'utf8' })
  if (state.status === 0) return docker('start', container(name))
  return docker('run', '-d', '--name', container(name), '--network', NETWORK, ...(name === 'plex' ? ['--ip', plexAddress()] : []), ...(port ? ['-p', `127.0.0.1:${port}:${inside}`] : []), ...options, image, ...command)
}

// Asking for a password is an answer too.
const isReady = (name) => until(`${name} answers`, async () => (await fetch(urlOf(name) + services[name].ready, { signal: AbortSignal.timeout(4000) })).status < 500, 180)

/** Changes files that belong to a service, which has to be stopped for it. */
async function whileStopped(name, change) {
  docker('stop', '-t', '60', container(name))
  docker('run', '--rm', '-u', '0', '--entrypoint', 'chmod', '-v', `${dir}/${name}:/service`, services.seerr.image, '-R', 'a+rwX', '/service')
  await change()
  docker('start', container(name))
  await isReady(name)
}

// ---------------------------------------------------------------------------------------------------------------------
// What is on the disk

const MOVIES = 'library/movies'
const SERIES = 'library/series'
const TORRENTS = 'downloads/torrents'
const PACK = 'The.Lucy.Show.S01.1080p.WEB.H264-LAB'
const UNUSED = `${TORRENTS}/D.O.A.1950.1080p.WEB.H264-LAB/D.O.A.1950.1080p.WEB.H264-LAB.mkv`

/** Long enough not to be taken for a sample, and still small: there are only a few, empty pictures in it. */
const videos = [
  [`${MOVIES}/Night of the Living Dead (1968)/Night of the Living Dead (1968) Bluray-1080p.mkv`, '1920x1080', 96],
  [`${MOVIES}/Nosferatu (1922)/Nosferatu (1922) Bluray-2160p.mkv`, '3840x2160', 94],
  [`${TORRENTS}/radarr/Charade.1963.1080p.WEB.H264-LAB/Charade.1963.1080p.WEB.H264-LAB.mkv`, '1920x1080', 113],
  [`${TORRENTS}/radarr/The.General.1926.720p.WEB.H264-LAB.mkv`, '1280x720', 78],
  [UNUSED, '1920x1080', 83],
  [`${TORRENTS}/Nosferatu.1922.720p.WEB.H264-LAB.mkv`, '1280x720', 94],
  // All of the season, otherwise Sonarr keeps waiting for the rest and never calls it imported.
  ...Array.from({ length: 30 }, (_, i) => [`${TORRENTS}/sonarr/${PACK}/The.Lucy.Show.S01E${String(i + 1).padStart(2, '0')}.1080p.WEB.H264-LAB.mkv`, '1920x1080', 6]),
  [`${SERIES}/The Lucy Show (1962)/Season 02/The Lucy Show (1962) - S02E01 WEBDL-720p.mkv`, '1280x720', 25],
  ...['S01E01', 'S01E02', 'S01E03-E04'].map((episode) => [`${SERIES}/The Beverly Hillbillies (1962)/Season 01/The Beverly Hillbillies (1962) - ${episode} WEBDL-720p.mkv`, '1280x720', 25]),
  ...['S02E01', 'S02E02'].map((episode) => [`${SERIES}/The Beverly Hillbillies (1962)/Season 02/The Beverly Hillbillies (1962) - ${episode} WEBDL-1080p.mkv`, '1920x1080', 25]),
]

function makeVideos() {
  const missing = videos.filter(([path]) => !existsSync(join(media, path)))
  for (const [path] of videos) mkdirSync(join(media, dirname(path)), { recursive: true })
  if (missing.length === 0) return
  // The title makes every file different, as real ones are.
  const inputs = (size, minutes) => ['-v', 'error', '-y', '-f', 'lavfi', '-i', `color=c=navy:s=${size}:r=1/10:d=${minutes * 60}`, '-f', 'lavfi', '-i', `anullsrc=r=8000:cl=mono:d=${minutes * 60}`]
  const output = (path) => ['-c:v', 'libx264', '-preset', 'ultrafast', '-pix_fmt', 'yuv420p', '-c:a', 'aac', '-b:a', '8k', '-metadata', `title=${basename(path)}`, '-metadata:s:a:0', 'language=eng', `/data/${path}`]
  for (const [path, size, minutes] of missing) {
    docker('run', '--rm', '-u', `${uid}:${gid}`, '-v', `${media}:/data`, FFMPEG, ...inputs(size, minutes), ...output(path))
    // The app only looks for duplicates of at least a few MB. Players and Radarr don't mind what comes after the video.
    if (path === UNUSED) appendFileSync(join(media, path), randomBytes(3 << 20))
  }
}

const bencode = (value) =>
  typeof value === 'number' ? Buffer.from(`i${value}e`)
  : typeof value === 'string' ? bencode(Buffer.from(value))
  : Buffer.isBuffer(value) ? Buffer.concat([Buffer.from(`${value.length}:`), value])
  : Array.isArray(value) ? Buffer.concat([Buffer.from('l'), ...value.map(bencode), Buffer.from('e')])
  : Buffer.concat([Buffer.from('d'), ...Object.keys(value).sort().flatMap((key) => [bencode(key), bencode(value[key])]), Buffer.from('e')])

/** Makes the .torrent of a file or folder, and returns its hash. */
function makeTorrent(path, tracker, isPrivate) {
  const full = join(media, path)
  const isFolder = statSync(full).isDirectory()
  const files = isFolder ? readdirSync(full).sort().map((name) => join(full, name)) : [full]
  const data = Buffer.concat(files.map((file) => readFileSync(file)))
  const piece = 65_536
  const pieces = Buffer.concat(Array.from({ length: Math.ceil(data.length / piece) }, (_, i) => createHash('sha1').update(data.subarray(i * piece, (i + 1) * piece)).digest()))
  const info = { name: basename(path), 'piece length': piece, pieces, ...(isPrivate ? { private: 1 } : {}), ...(isFolder ? { files: files.map((file) => ({ length: statSync(file).size, path: [basename(file)] })) } : { length: data.length }) }
  writeFileSync(join(dir, 'files', `${basename(path)}.torrent`), bencode({ announce: `https://${tracker}/personal-key/announce`, info }))
  return createHash('sha1').update(bencode(info)).digest('hex')
}

/** @param {string[]} files Paths below the "files" folder. When one doesn't exist there, its articles are missing. */
function makeNzb(name, files) {
  const file = (path) => {
    const size = existsSync(join(dir, 'files', path)) ? statSync(join(dir, 'files', path)).size : 1_000_000
    const count = Math.ceil(size / PART)
    const segments = Array.from({ length: count }, (_, i) => `<segment bytes="${Math.round(PART * 1.03)}" number="${i + 1}">${i + 1}.${Buffer.from(path).toString('base64url')}@lab</segment>`).join('')
    return `<file poster="lab" date="1700000000" subject="&quot;${basename(path)}&quot; yEnc (1/${count})"><groups><group>lab</group></groups><segments>${segments}</segments></file>`
  }
  writeFileSync(join(dir, 'files', `${name}.nzb`), `<?xml version="1.0" encoding="UTF-8"?>\n<nzb xmlns="http://www.newzbin.com/DTD/2003/nzb">${files.map(file).join('')}</nzb>`)
}

// ---------------------------------------------------------------------------------------------------------------------
// The services

function writeSettings() {
  for (const name of ['files', 'radarr', 'sonarr', 'nzbget', 'seerr', 'tautulli', 'qbittorrent/qBittorrent', 'plex/Library/Application Support/Plex Media Server']) mkdirSync(join(dir, name), { recursive: true })
  mkdirSync(join(media, 'downloads/usenet/completed'), { recursive: true })
  chmodSync(join(dir, 'seerr'), 0o777) // It always runs as its own user.

  const once = (path, text) => !existsSync(join(dir, path)) && writeFileSync(join(dir, path), text)
  const salt = randomBytes(16)
  once('qbittorrent/qBittorrent/qBittorrent.conf', `[LegalNotice]
Accepted=true

[BitTorrent]
Session\\DefaultSavePath=/data/${TORRENTS}
Session\\TempPath=/data/${TORRENTS}/incomplete
Session\\DisableAutoTMMByDefault=false
Session\\QueueingSystemEnabled=false
Session\\DHTEnabled=false
Session\\PeXEnabled=false
Session\\LSDEnabled=false

[Preferences]
WebUI\\Port=19003
WebUI\\Username=${LOGIN.username}
WebUI\\Password_PBKDF2="@ByteArray(${salt.toString('base64')}:${pbkdf2Sync(LOGIN.password, salt, 100_000, 64, 'sha512').toString('base64')})"
`)
  // Without an account, Plex lets the networks in that are named here.
  once('plex/Library/Application Support/Plex Media Server/Preferences.xml', `<?xml version="1.0" encoding="utf-8"?>
<Preferences AcceptedEULA="1" FriendlyName="Lab" allowedNetworks="172.16.0.0/255.240.0.0,192.168.0.0/255.255.0.0,127.0.0.1/255.255.255.255" PublishServerOnPlexOnlineKey="0" sendCrashReports="0" ButlerTaskDeepMediaAnalysis="0" GenerateBIFBehavior="never" GenerateIntroMarkerBehavior="never" GenerateCreditsMarkerBehavior="never" LoudnessAnalysisBehavior="never" FSEventLibraryUpdatesEnabled="0" ScheduledLibraryUpdatesEnabled="0"/>
`)
}

async function setUpNzbGet() {
  const file = join(dir, 'nzbget/nzbget.conf')
  await until('NZBGet writes its settings', () => existsSync(file))
  const settings = { MainDir: '/data/downloads/usenet', DestDir: '${MainDir}/completed', InterDir: '${MainDir}/intermediate', 'Category1.Name': 'movies', 'Category2.Name': 'tv', 'Server1.Host': container('files'), 'Server1.Port': '119', 'Server1.Encryption': 'no', 'Server1.Connections': '4', 'Server1.Active': 'yes' }
  await whileStopped('nzbget', () => {
    let text = readFileSync(file, 'utf8')
    for (const [name, value] of Object.entries(settings)) text = text.replace(new RegExp(`^${name.replace('.', '\\.')}=.*$`, 'm'), () => `${name}=${value}`)
    writeFileSync(file, text)
  })
}

async function addDownloadClients(api, categoryField, [torrentCategory, usenetCategory]) {
  const schemas = await api('GET', '/downloadclient/schema')
  const add = (implementation, name, values) => {
    const schema = schemas.find((item) => item.implementation === implementation)
    const fields = schema.fields.map((field) => ({ ...field, value: values[field.name] ?? field.value }))
    return api('POST', '/downloadclient?forceSave=true', { ...schema, name, enable: true, removeCompletedDownloads: false, removeFailedDownloads: false, fields })
  }
  await add('QBittorrent', 'qBittorrent', { host: container('qbittorrent'), port: services.qbittorrent.inside, ...LOGIN, [categoryField]: torrentCategory })
  await add('Nzbget', 'NZBGet', { host: container('nzbget'), port: services.nzbget.inside, ...LOGIN, [categoryField]: usenetCategory })
}

/** Runs a command of Radarr or Sonarr and waits until it is done. */
async function run(api, name, options = {}) {
  const { id } = await api('POST', '/command', { name, ...options })
  await until(`${name} is done`, async () => {
    const { status, message } = await api('GET', `/command/${id}`)
    if (status === 'failed') throw new Error(`${name}: ${message}`)
    return status === 'completed'
  })
}

/** Lets Radarr or Sonarr "find" a release, so it sends it to the download client and knows where it came from. */
async function grab(api, title, file, protocol) {
  const [result] = await api('POST', '/release/push', { title, downloadUrl: `http://${container('files')}/${encodeURIComponent(file)}`, protocol, publishDate: new Date(Date.now() - 86_400_000).toISOString(), indexer: 'Lab' })
  if (!result?.approved) throw new Error(`${title} was not accepted: ${JSON.stringify(result?.rejections)}`)
}

async function setUpRadarr() {
  await radarr('POST', '/rootfolder', { path: `/data/${MOVIES}` })
  const keep = await radarr('POST', '/tag', { label: 'keep' })
  await addDownloadClients(radarr, 'movieCategory', ['radarr', 'movies'])
  const movies = [
    { tmdbId: 10331, name: 'Night of the Living Dead (1968)', tags: [keep.id] },
    { tmdbId: 653, name: 'Nosferatu (1922)' },
    { tmdbId: 4808, name: 'Charade (1963)' },
    { tmdbId: 961, name: 'The General (1926)' },
    { tmdbId: 3085, name: 'His Girl Friday (1940)' },
  ]
  for (const { tmdbId, name, tags = [] } of movies) {
    const found = await until(`Radarr finds ${name}`, () => radarr('GET', `/movie/lookup/tmdb?tmdbId=${tmdbId}`))
    await radarr('POST', '/movie', { ...found, path: `/data/${MOVIES}/${name}`, qualityProfileId: 1, monitored: true, minimumAvailability: 'released', tags, addOptions: { searchForMovie: false } })
  }
  await until('Radarr sees the movies on disk', async () => (await radarr('GET', '/movie')).filter((movie) => movie.hasFile).length === 2)
}

async function setUpSonarr() {
  await sonarr('POST', '/rootfolder', { path: `/data/${SERIES}` })
  await addDownloadClients(sonarr, 'tvCategory', ['sonarr', 'tv'])
  for (const { tvdbId, name } of [{ tvdbId: 71471, name: 'The Beverly Hillbillies (1962)' }, { tvdbId: 70695, name: 'The Lucy Show (1962)' }]) {
    const [found] = await until(`Sonarr finds ${name}`, () => sonarr('GET', `/series/lookup?term=tvdb:${tvdbId}`))
    await sonarr('POST', '/series', { ...found, path: `/data/${SERIES}/${name}`, qualityProfileId: 1, monitored: true, seasonFolder: true, addOptions: { searchForMissingEpisodes: false, monitor: 'all' } })
  }
  await until('Sonarr sees the episodes on disk', async () => (await episodesOnDisk()) === 7)
}

/** Counts episodes, not files: one of the files has two. */
const episodesOnDisk = async () => (await sonarr('GET', '/series')).reduce((sum, show) => sum + (show.statistics?.episodeFileCount ?? 0), 0)

async function download() {
  const torrents = {
    charade: makeTorrent(`${TORRENTS}/radarr/Charade.1963.1080p.WEB.H264-LAB`, 'tracker.alpha.example', true),
    general: makeTorrent(`${TORRENTS}/radarr/The.General.1926.720p.WEB.H264-LAB.mkv`, 'announce.beta.example', false),
    pack: makeTorrent(`${TORRENTS}/sonarr/${PACK}`, 'tracker.alpha.example', true),
    unused: makeTorrent(`${TORRENTS}/D.O.A.1950.1080p.WEB.H264-LAB`, 'announce.beta.example', false),
    stopped: makeTorrent(`${TORRENTS}/Nosferatu.1922.720p.WEB.H264-LAB.mkv`, 'tracker.gamma.example', false),
  }

  log('Downloading torrents through Radarr and Sonarr')
  await grab(radarr, 'Charade.1963.1080p.WEB.H264-LAB', 'Charade.1963.1080p.WEB.H264-LAB.torrent', 'torrent')
  await grab(radarr, 'The.General.1926.720p.WEB.H264-LAB', 'The.General.1926.720p.WEB.H264-LAB.mkv.torrent', 'torrent')
  await grab(sonarr, PACK, `${PACK}.torrent`, 'torrent')
  for (const [path, stopped] of [['D.O.A.1950.1080p.WEB.H264-LAB', false], ['Nosferatu.1922.720p.WEB.H264-LAB.mkv', true]]) {
    const form = new FormData()
    form.set('torrents', new Blob([readFileSync(join(dir, 'files', `${path}.torrent`))]), `${path}.torrent`)
    form.set('savepath', `/data/${TORRENTS}`)
    form.set('category', 'manual')
    form.set('stopped', 'false')
    await qbittorrent('POST', '/torrents/add', form)
    if (stopped) torrents.toStop = torrents.stopped
  }
  await until('every torrent is complete', async () => (await qbittorrent('GET', '/torrents/info')).filter((torrent) => torrent.progress === 1 && !torrent.state.startsWith('checking')).length === 5)
  await qbittorrent('POST', '/torrents/stop', { hashes: torrents.toStop })

  await imported(radarr, async () => (await radarr('GET', '/movie')).filter((movie) => movie.hasFile).length === 4)
  await imported(sonarr, async () => (await episodesOnDisk()) === 37)

  // Half of the pack goes from the library again, so of that torrent only a part is still in use.
  const show = (await sonarr('GET', '/series')).find((item) => item.title === 'The Lucy Show')
  const episodes = (await sonarr('GET', `/episode?seriesId=${show.id}`)).filter((episode) => episode.seasonNumber === 1 && episode.episodeNumber > 15)
  await sonarr('PUT', '/episode/monitor', { episodeIds: episodes.map((episode) => episode.id), monitored: false })
  await sonarr('DELETE', '/episodefile/bulk', { episodeFileIds: episodes.map((episode) => episode.episodeFileId) })

  log('Downloading from Usenet')
  const [fake, real] = ['The.Beverly.Hillbillies.S02E03.1080p.WEB.H264-LAB', 'Detour.1945.1080p.WEB.H264-LAB']
  mkdirSync(join(dir, 'files/usenet'), { recursive: true })
  writeFileSync(join(dir, `files/usenet/${fake}.exe`), Buffer.concat([Buffer.from('This is not a program, but it looks like one.\n'), randomBytes(200_000)]))
  copyFileSync(join(media, UNUSED), join(dir, `files/usenet/${real}.mkv`))
  makeNzb(fake, [`usenet/${fake}.exe`])
  makeNzb(real, [`usenet/${real}.mkv`])
  makeNzb('Forgotten.Parade.2011.1080p.WEB', ['usenet/gone.mkv'])
  await grab(sonarr, fake, `${fake}.nzb`, 'usenet')
  // Not a video at all, so Sonarr keeps waiting to import it.
  const broken = 'The.Beverly.Hillbillies.S01E05.1080p.WEB.H264-LAB'
  writeFileSync(join(dir, `files/usenet/${broken}.mkv`), randomBytes(500_000))
  makeNzb(broken, [`usenet/${broken}.mkv`])
  await grab(sonarr, broken, `${broken}.nzb`, 'usenet')
  // Of a movie that Radarr doesn't have, so nobody picks it up; and one that nobody has all the parts of.
  for (const [name, category] of [[real, 'movies'], ['Forgotten.Parade.2011.1080p.WEB', 'movies']])
    await nzbget('append', `${name}.nzb`, readFileSync(join(dir, 'files', `${name}.nzb`)).toString('base64'), category, 0, false, false, '', 0, 'SCORE', [])
  await until('NZBGet is done', async () => (await nzbget('history', false)).length === 4)
  // Something that no program knows about anymore.
  const forgotten = join(media, 'downloads/usenet/completed/tv/One.Step.Beyond.S01E01.720p.WEB.H264-LAB')
  mkdirSync(forgotten, { recursive: true })
  copyFileSync(join(media, UNUSED), join(forgotten, 'One.Step.Beyond.S01E01.720p.WEB.H264-LAB.mkv'))
  writeFileSync(join(media, 'downloads/usenet/completed/tv/readme.nfo'), 'Made for the lab.\n')
}

/** Everything came in just now, and the app leaves alone what is still changing or what nobody had time to watch. */
async function letTimePass() {
  const then = new Date(Date.now() - 500 * 86_400_000)
  for (const path of ['', ...readdirSync(media, { recursive: true })]) utimesSync(join(media, path), then, then)
  for (const [name, tables] of [['radarr', { MovieFiles: 'DateAdded', Movies: 'Added' }], ['sonarr', { EpisodeFiles: 'DateAdded', Series: 'Added' }]])
    await whileStopped(name, () => {
      const db = new DatabaseSync(join(dir, `${name}/${name}.db`))
      for (const [table, column] of Object.entries(tables)) db.prepare(`update ${table} set ${column} = ?`).run(`${then.toISOString().slice(0, 19).replace('T', ' ')}Z`)
      db.close()
    })
  for (const [section, type] of [[1, 1], [2, 2]])
    for (const { ratingKey } of await itemsOf(`/library/sections/${section}/all`))
      await plex('PUT', `/library/sections/${section}/all?${new URLSearchParams({ type, id: ratingKey, 'addedAt.value': Math.round(then / 1000), 'addedAt.locked': 1 })}`)
}

const imported = (api, check) =>
  until('the downloads are imported', async () => {
    await run(api, 'RefreshMonitoredDownloads')
    await run(api, 'ProcessMonitoredDownloads')
    return check()
  })

async function setUpPlex() {
  for (const [name, type, agent, scanner, folder] of [['Movies', 'movie', 'tv.plex.agents.movie', 'Plex Movie', MOVIES], ['TV Shows', 'show', 'tv.plex.agents.series', 'Plex TV Series', SERIES]])
    await until(`Plex takes the library ${name}`, () => plex('POST', `/library/sections?${new URLSearchParams({ name, type, agent, scanner, language: 'en-US', location: `/media/${folder}` })}`))
  await until('Plex knows the library', async () => {
    const [movies, episodes] = await Promise.all([plex('GET', '/library/sections/1/all?includeGuids=1'), plex('GET', '/library/sections/2/all?type=4')])
    return movies.MediaContainer.size === 4 && movies.MediaContainer.Metadata.every((movie) => movie.Guid?.length > 0) && episodes.MediaContainer.size >= 8
  }, 240)
}

const itemsOf = async (path) => (await plex('GET', path)).MediaContainer.Metadata

async function watch(item, device, until) {
  const at = (state, part) => plex('GET', `/:/timeline?${new URLSearchParams({ ratingKey: item.ratingKey, key: `/library/metadata/${item.ratingKey}`, state, time: Math.round(item.duration * part), duration: item.duration, identifier: 'com.plexapp.plugins.library' })}`, {
    'X-Plex-Client-Identifier': device, 'X-Plex-Product': 'Plex Web', 'X-Plex-Device-Name': device, 'X-Plex-Platform': 'Chrome', 'X-Plex-Version': '4.0', 'X-Plex-Session-Identifier': `${device}${item.ratingKey}`,
  })
  for (const part of [0, until / 2, until]) {
    await at('playing', part)
    await sleep(3000)
  }
  await at('stopped', until)
}

async function setUpTautulli() {
  const { machineIdentifier } = (await plex('GET', '/identity')).MediaContainer
  writeFileSync(join(dir, 'tautulli/config.ini'), `[General]
first_run_complete = 1
api_enabled = 1
api_key = ${KEYS.tautulli}
launch_browser = 0
check_github = 0
refresh_users_on_startup = 0
http_username = ""
http_password = ""
[PMS]
pms_ip = ${plexAddress()}
pms_port = 32400
pms_url = http://${plexAddress()}:32400
pms_url_manual = 1
pms_token = ${KEYS.plex}
pms_identifier = ${machineIdentifier}
pms_name = Lab
pms_is_remote = 0
pms_ssl = 0
[Monitoring]
logging_ignore_interval = 0
`)
  start('tautulli')
  await isReady('tautulli')
  const history = () => call('tautulli', 'GET', `/api/v2?apikey=${KEYS.tautulli}&cmd=get_history&length=100`)
  await until('Tautulli listens to Plex', () => docker('logs', container('tautulli')).includes('WebSocket :: Ready'))
  log('Watching a few titles')
  const [movies, episodes] = [await itemsOf('/library/sections/1/all'), await itemsOf('/library/sections/2/all?type=4')]
  const movie = (title) => movies.find((item) => item.title.startsWith(title))
  const episode = (season, number) => episodes.find((item) => item.grandparentTitle === 'The Beverly Hillbillies' && item.parentIndex === season && item.index === number)
  await Promise.all([watch(movie('Charade'), 'living-room', 0.97), watch(movie('Nosferatu'), 'phone', 0.2), watch(episode(1, 1), 'bedroom', 0.98), watch(episode(1, 2), 'kitchen', 0.98)])
  await until('Tautulli writes down what was watched', async () => (await history()).response.data.recordsTotal >= 4, 60)

  // Other people need an account at plex.tv, so theirs are written into the databases, as copies of the real ones.
  const people = [[1002, 'charlie_plex', 'Charlie'], [1003, 'kim_plex', 'Kim']]
  const DAY = 86_400
  await whileStopped('tautulli', () => {
    const db = new DatabaseSync(join(dir, 'tautulli/tautulli.db'))
    for (const [id, account, name] of people) db.prepare('insert into users (user_id, username, friendly_name, email, is_active) values (?, ?, ?, ?, 1)').run(id, account, name, `${account}@example.org`)
    const first = db.prepare('select id, reference_id, started, stopped from session_history order by id').all()
    for (const [i, row] of first.entries()) {
      const [user, account] = people[i % people.length]
      for (const table of ['session_history', 'session_history_metadata', 'session_history_media_info']) {
        const copy = { ...db.prepare(`select * from ${table} where id = ?`).get(row.id), id: row.id + 100 }
        if (table === 'session_history') Object.assign(copy, { reference_id: copy.id, user_id: user, user: account, started: row.started - (400 + i) * DAY, stopped: row.stopped - (400 + i) * DAY })
        db.prepare(`insert into ${table} (${Object.keys(copy).map((column) => `"${column}"`)}) values (${Object.keys(copy).map(() => '?')})`).run(...Object.values(copy))
      }
    }
    db.close()
  })
}

async function setUpSeerr() {
  await until('Seerr writes its settings', () => existsSync(join(dir, 'seerr/settings.json')) && existsSync(join(dir, 'seerr/db/db.sqlite3')))
  await whileStopped('seerr', () => {
    const file = join(dir, 'seerr/settings.json')
    const settings = JSON.parse(readFileSync(file, 'utf8'))
    Object.assign(settings.main, { apiKey: KEYS.seerr, mediaServerType: 1, applicationUrl: urlOf('seerr') })
    settings.public.initialized = true
    Object.assign(settings.plex, { name: 'Lab', ip: plexAddress(), port: 32400, useSsl: false, libraries: [{ id: '1', name: 'Movies', enabled: true, type: 'movie' }, { id: '2', name: 'TV Shows', enabled: true, type: 'show' }] })
    const common = { id: 0, useSsl: false, baseUrl: '', activeProfileId: 1, activeProfileName: 'Any', is4k: false, isDefault: true, externalUrl: '', syncEnabled: true, preventSearch: true, tags: [], tagRequests: false }
    settings.radarr = [{ ...common, name: 'Radarr', hostname: container('radarr'), port: 7878, apiKey: KEYS.radarr, activeDirectory: `/data/${MOVIES}`, minimumAvailability: 'released' }]
    settings.sonarr = [{ ...common, name: 'Sonarr', hostname: container('sonarr'), port: 8989, apiKey: KEYS.sonarr, activeDirectory: `/data/${SERIES}`, seriesType: 'standard', animeSeriesType: 'standard', enableSeasonFolders: true, activeLanguageProfileId: 1, monitorNewItems: 'all' }]
    writeFileSync(file, JSON.stringify(settings, null, 1))

    const db = new DatabaseSync(join(dir, 'seerr/db/db.sqlite3'))
    const add = db.prepare("insert or ignore into user (id, email, username, plexId, plexUsername, permissions, avatar, userType) values (?, ?, ?, ?, ?, ?, '/avatar.png', ?)")
    add.run(1, 'owner@example.org', null, 1001, 'alex_plex', 2, 1)
    add.run(2, 'charlie@example.org', 'Charlie S.', 1002, 'charlie_plex', 32, 1)
    add.run(3, 'local@example.org', 'Robin', null, null, 32, 2)
    db.close()
  })
  const ask = (user, body) => seerr('POST', '/request', body, user)
  const requests = [
    await ask(2, { mediaType: 'movie', mediaId: 4808 }),
    await ask(3, { mediaType: 'movie', mediaId: 653 }),
    await ask(2, { mediaType: 'tv', mediaId: 1930, tvdbId: 71471, seasons: [1] }),
    await ask(3, { mediaType: 'tv', mediaId: 1930, tvdbId: 71471, seasons: [2] }),
    await ask(3, { mediaType: 'movie', mediaId: 961 }),
  ]
  for (const request of requests.slice(0, 4)) if (request.status === 1) await seerr('POST', `/request/${request.id}/approve`)
  await seerr('POST', `/request/${requests[4].id}/decline`)
  for (const job of ['radarr-scan', 'sonarr-scan']) await seerr('POST', `/settings/jobs/${job}/run`)
  await until('Seerr sees that the movies are there', async () => (await seerr('GET', '/request?take=20&filter=all')).results.some((request) => request.media.status === 5))
}

// ---------------------------------------------------------------------------------------------------------------------

/** Every step is done once, so "up" goes on where it stopped. */
async function step(name, work) {
  const file = join(dir, 'done.json')
  const done = existsSync(file) ? JSON.parse(readFileSync(file, 'utf8')) : []
  if (done.includes(name)) return
  log(name)
  await work()
  writeFileSync(file, JSON.stringify([...done, name]))
}

async function up() {
  mkdirSync(dir, { recursive: true })
  makeNetwork()
  await step('Making the settings and videos', () => {
    writeSettings()
    makeVideos()
  })
  // Tautulli gets its settings from Plex, so it can only start after that.
  const now = Object.keys(services).filter((name) => name !== 'tautulli' || existsSync(join(dir, 'tautulli/config.ini')))
  for (const name of now) start(name)
  await Promise.all(now.filter((name) => services[name].port).map(isReady))
  await step('Setting up NZBGet', setUpNzbGet)
  await step('Setting up Radarr', setUpRadarr)
  await step('Setting up Sonarr', setUpSonarr)
  await step('Downloading', download)
  await step('Setting up Plex', setUpPlex)
  await step('Letting time pass', letTimePass)
  await step('Setting up Tautulli', setUpTautulli)
  await step('Setting up Seerr', setUpSeerr)
  status()
}

function status() {
  const running = new Set(docker('ps', '--filter', 'name=^dmm-lab-', '--format', '{{.Names}}').split('\n'))
  const login = (type) => (type === 'qbittorrent' || type === 'nzbget' ? LOGIN : { apiKey: KEYS[type] })
  const list = Object.keys(services).filter((type) => services[type].port && running.has(container(type))).map((type) => ({ type, url: urlOf(type), ...login(type) }))
  console.log(JSON.stringify({ media, services: list }, null, 2))
}

function down() {
  const names = docker('ps', '-a', '--filter', 'name=^dmm-lab-', '--format', '{{.Names}}').split('\n').filter((name) => Object.keys(services).some((service) => container(service) === name))
  if (names.length > 0) docker('rm', '-f', '-v', ...names)
  spawnSync('docker', ['network', 'rm', NETWORK])
  if (!existsSync(dir)) return
  // Some of the files belong to the user of a service.
  docker('run', '--rm', '-u', '0', '--entrypoint', 'chmod', '-v', `${dir}:/lab`, services.seerr.image, '-R', 'a+rwX', '/lab')
  rmSync(dir, { recursive: true, force: true })
}

const commands = { up, down, status }
if (!commands[process.argv[2]]) {
  log('Use: node lab/lab.mjs up | status | down')
  process.exit(1)
}
await commands[process.argv[2]]()
