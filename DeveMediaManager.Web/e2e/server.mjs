// Starts the fake services and the app with an empty config folder, for the browser tests.
import { spawn } from 'node:child_process'
import { appendFileSync, mkdtempSync, rmSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join } from 'node:path'

const root = join(import.meta.dirname, '..', '..')
const output = join('bin', process.env.CONFIGURATION ?? 'Debug', 'net11.0')
const [app, fakes] = [process.env.APP_URL, process.env.FAKES_URL]
const config = mkdtempSync(join(tmpdir(), 'devemediamanager-'))
const media = mkdtempSync(join(tmpdir(), 'devemediamanager-media-'))

// The tests look in here whether the app reported a problem.
if (process.env.APP_LOG) writeFileSync(process.env.APP_LOG, '')

function start(project, env) {
  const child = spawn('dotnet', [join(root, project, output, `${project}.dll`)], { cwd: join(root, project), env: { ...process.env, Logging__LogLevel__Default: 'Warning', ...env }, stdio: ['ignore', 'pipe', 'inherit'] })
  child.stdout.on('data', (data) => {
    process.stdout.write(data)
    if (project === 'DeveMediaManager' && process.env.APP_LOG) appendFileSync(process.env.APP_LOG, data)
  })
  child.on('exit', () => stop())
  return child
}

const children = [start('DeveMediaManager.FakeServices', { ASPNETCORE_URLS: fakes, MediaRoot: media })]

function stop() {
  for (const child of children) child.kill()
  setTimeout(() => {
    for (const folder of [config, media]) rmSync(folder, { recursive: true, force: true, maxRetries: 5, retryDelay: 200 })
    process.exit()
  }, 500)
}
for (const signal of ['SIGINT', 'SIGTERM']) process.on(signal, stop)

// The tests start as soon as the app answers. The made-up services make all their files first, so on a busy computer they can be later than the app.
while (!(await fetch(fakes).then(() => true, () => false))) await new Promise((resolve) => setTimeout(resolve, 100))
children.push(start('DeveMediaManager', { ASPNETCORE_URLS: app, ASPNETCORE_WEBROOT: join(root, 'DeveMediaManager.Web', 'dist'), ConfigDirectory: config, MediaDirectory: media, PlexTv__ApiUrl: `${fakes}/plextv`, PlexTv__SignInUrl: `${fakes}/plextv/auth` }))
