import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { defineConfig } from '@playwright/test'

// Build the solution and the frontend first. The tests share one app and run in order, from an empty one to one that is in use.
const app = process.env.APP_URL ?? 'http://127.0.0.1:5310'
const fakes = process.env.FAKES_URL ?? 'http://127.0.0.1:5320'
const log = process.env.APP_LOG ?? join(tmpdir(), 'devemediamanager-e2e.log')
Object.assign(process.env, { APP_URL: app, FAKES_URL: fakes, APP_LOG: log })

export default defineConfig({
  testDir: 'e2e',
  workers: 1,
  timeout: 30_000,
  expect: { timeout: 10_000 },
  reporter: process.env.CI ? [['list'], ['html', { open: 'never' }]] : 'list',
  use: { baseURL: app, channel: process.env.BROWSER_CHANNEL, trace: 'retain-on-failure', viewport: { width: 1500, height: 950 }, locale: 'en-GB', timezoneId: 'Europe/London' },
  webServer: { command: 'node e2e/server.mjs', url: `${app}/health`, reuseExistingServer: !process.env.CI, env: { APP_URL: app, FAKES_URL: fakes, APP_LOG: log, CONFIGURATION: process.env.CONFIGURATION ?? 'Debug' }, stdout: 'pipe' },
})
