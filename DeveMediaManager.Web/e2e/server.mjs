// Starts the fake services and the app with an empty config folder, for the browser tests.
import { spawn } from 'node:child_process'
import { mkdtempSync, rmSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join } from 'node:path'

const root = join(import.meta.dirname, '..', '..')
const output = join('bin', process.env.CONFIGURATION ?? 'Debug', 'net11.0')
const [app, fakes] = [process.env.APP_URL, process.env.FAKES_URL]
const config = mkdtempSync(join(tmpdir(), 'devemediamanager-'))

function start(project, env) {
  const child = spawn('dotnet', [join(root, project, output, `${project}.dll`)], { cwd: join(root, project), env: { ...process.env, Logging__LogLevel__Default: 'Warning', ...env }, stdio: 'inherit' })
  child.on('exit', () => stop())
  return child
}

const children = [
  start('DeveMediaManager.FakeServices', { ASPNETCORE_URLS: fakes }),
  start('DeveMediaManager', { ASPNETCORE_URLS: app, ASPNETCORE_WEBROOT: join(root, 'DeveMediaManager.Web', 'dist'), ConfigDirectory: config, PlexTv__ApiUrl: `${fakes}/plextv`, PlexTv__SignInUrl: `${fakes}/plextv/auth` }),
]

function stop() {
  for (const child of children) child.kill()
  setTimeout(() => {
    rmSync(config, { recursive: true, force: true, maxRetries: 5, retryDelay: 200 })
    process.exit()
  }, 500)
}
for (const signal of ['SIGINT', 'SIGTERM']) process.on(signal, stop)
