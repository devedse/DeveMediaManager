export type Kind = 'Movie' | 'Series'

export interface ServiceDefinition {
  key: string
  name: string
  group: string
  purpose: string
  credentials: 'ApiKey' | 'PlexSignIn' | 'Login' | 'LoginOrApiKey'
  defaultPort: number
  docsUrl: string
  keyPath: string | null
  keyHelp: string | null
}

export interface Connection {
  id: number
  type: string
  name: string
  url: string
  username: string | null
  hasApiKey: boolean
  hasPassword: boolean
  acceptAnyCertificate: boolean
  serverId: string | null
  followsServer: boolean
  checkedAt: string | null
  checkSucceeded: boolean | null
  checkMessage: string | null
  downSince: string | null
  syncedAt: string | null
  syncProblem: string | null
}

export interface Services {
  definitions: ServiceDefinition[]
  connections: Connection[]
}

export interface ConnectionInput {
  type: string
  name: string
  url: string
  apiKey?: string
  username?: string
  password?: string
  acceptAnyCertificate: boolean
  plexSignIn?: string
  serverId?: string
}

export interface TestResult {
  succeeded: boolean
  message: string
  problem: string | null
  suggestedUrl: string | null
}

export interface PlexServer {
  id: string
  name: string
  version: string | null
  lastSeenAt: string | null
  addresses: { url: string; kind: 'Local' | 'LocalSecure' | 'Remote' | 'Relay'; milliseconds: number }[]
}

export interface FoundSettings {
  id: string
  services: { index: number; type: string; name: string; url: string; connectedAs: string | null }[]
}

export interface Feature {
  key: string
  name: string
  enabled: boolean
  minimumPercent: number | null
}

export interface Season {
  number: number
  sizeBytes: number
  episodeCount: number
  episodeFileCount: number
  lastWatchedAt: string | null
}

export interface Watcher {
  user: string
  completed: number
  completedGone: number
  bestPercent: number
  onlyMarked: boolean
  lastWatchedAt: string
  seasons: { number: number; completed: number; completedGone: number; lastWatchedAt: string }[]
}

export interface LibraryItem {
  id: number
  title: string
  sortTitle: string
  year: number | null
  sizeBytes: number
  addedAt: string | null
  quality: string | null
  status: string | null
  path: string | null
  server: string
  library: string | null
  monitored: boolean | null
  genres: string[]
  tags: string[]
  languages: string[]
  rating: number | null
  runtimeMinutes: number | null
  certification: string | null
  studio: string | null
  resolution: number | null
  videoCodec: string | null
  poster: string | null
  tmdbId: number | null
  tvdbId: number | null
  imdbId: string | null
  episodeCount: number
  episodeFileCount: number
  lastWatchedAt: string | null
  playCount: number
  monthlyMinutes: number[]
  seasons: Season[]
  watchers: Watcher[]
  requests: { user: string; requestedAt: string; seasons: number[] }[]
}

export interface Library {
  historyStartsAt: string | null
  minimumPercent: number
  items: LibraryItem[]
}

export interface Play {
  itemId: number | null
  title: string
  season: number | null
  episode: number | null
  episodeTitle: string | null
  user: string
  at: string
  minutes: number
  percent: number
  completed: boolean
  counts: boolean
  isMarked: boolean
}

export interface SyncStatus {
  busy: boolean
  syncedAt: string | null
  attemptedAt: string | null
  /** The names of the services that could not be read the last time. */
  problems: string[]
}

export type DownloadState = 'Downloading' | 'Paused' | 'Seeding' | 'Finished' | 'Failed' | 'Removed'

export interface Download {
  clientId: number
  id: string
  name: string
  sizeBytes: number
  state: DownloadState
  source: string | null
  category: string | null
  folder: string | null
  addedAt: string | null
  finishedAt: string | null
  ratio: number | null
  uploadedBytes: number | null
  seedingSeconds: number | null
  percent: number
  detail: string | null
}

export interface Downloads {
  clients: { id: number; type: string; name: string; problem: string | null }[]
  downloads: Download[]
}

export type ActivityStatus = 'Running' | 'Succeeded' | 'Warning' | 'Failed' | 'Interrupted'
export type ActivityKind = 'Sync' | 'Services' | 'Settings' | 'Account'

export interface Activity {
  id: number
  kind: ActivityKind
  status: ActivityStatus
  title: string
  reason: string
  triggeredBy: string
  summary: string | null
  startedAt: string
  finishedAt: string | null
  bytesFreed: number
  stepCount: number
}

export interface ActivityStep {
  id: number
  at: string
  level: 'Info' | 'Warning' | 'Error'
  message: string
  path: string | null
  bytes: number | null
}

export interface AppSettings {
  syncIntervalHours: number
  keepActivityDays: number
}

export interface User {
  id: number
  username: string
  isYou: boolean
}

let onLoggedOut = () => {}

/** Called when the server says that the login is no longer valid. */
export function whenLoggedOut(callback: () => void) {
  onLoggedOut = callback
}

async function send<T>(method: string, path: string, body?: unknown, keepalive = false): Promise<T> {
  const isFile = body instanceof Blob
  let response: Response
  try {
    response = await fetch(`/api${path}`, {
      method,
      keepalive,
      headers: body === undefined || isFile ? undefined : { 'Content-Type': 'application/json' },
      body: body === undefined ? undefined : isFile ? body : JSON.stringify(body),
    })
  } catch {
    throw new Error("The app can't be reached. Is it still running?")
  }

  if (response.status === 401) onLoggedOut()
  if (!response.ok) throw new Error(await readProblem(response))
  const text = await response.text()
  return (text ? JSON.parse(text) : undefined) as T
}

async function readProblem(response: Response) {
  if (response.status === 401) return 'Log in again.'
  if (response.status === 429) return 'Too many attempts. Wait a minute and try again.'
  if (response.status === 413) return 'This file is too big.'
  try {
    const problem = await response.json()
    if (problem.detail) return problem.detail as string
  } catch {
    // Not a problem document; fall through to the general message.
  }
  return `Something went wrong (${response.status}). The log of the app says more.`
}

const get = <T>(path: string) => send<T>('GET', path)
const post = <T = void>(path: string, body?: unknown) => send<T>('POST', path, body)
const put = <T = void>(path: string, body: unknown) => send<T>('PUT', path, body)
const remove = (path: string) => send<void>('DELETE', path)

const timeZone = encodeURIComponent(Intl.DateTimeFormat().resolvedOptions().timeZone)

export const api = {
  account: () => get<{ setupRequired: boolean; username: string | null }>('/account'),
  setup: (username: string, password: string) => post('/account/setup', { username, password }),
  login: (username: string, password: string) => post('/account/login', { username, password }),
  logout: () => post('/account/logout'),
  changePassword: (currentPassword: string, newPassword: string) => post('/account/password', { currentPassword, newPassword }),
  users: () => get<User[]>('/account/users'),
  addUser: (username: string, password: string) => post<User>('/account/users', { username, password }),
  removeUser: (id: number) => remove(`/account/users/${id}`),

  preferences: () => get<Record<string, unknown>>('/preferences'),
  /** Also arrives when the page is closed right after. */
  savePreference: (key: string, value: unknown) => send<void>('PUT', `/preferences/${encodeURIComponent(key)}`, value, true),
  features: () => get<Feature[]>('/features'),
  saveFeature: (key: string, enabled: boolean, minimumPercent: number | null) => put(`/features/${key}`, { enabled, minimumPercent }),
  settings: () => get<AppSettings>('/settings'),
  saveSettings: (settings: AppSettings) => put('/settings', settings),
  version: () => get<{ version: string }>('/version'),

  services: () => get<Services>('/services'),
  checkServices: () => post<Services>('/services/check'),
  testService: (input: ConnectionInput, id?: number) => post<TestResult>(`/services/test${id ? `?id=${id}` : ''}`, input),
  saveService: (input: ConnectionInput, id?: number) => (id ? put<Connection>(`/services/${id}`, input) : post<Connection>('/services', input)),
  removeService: (id: number) => remove(`/services/${id}`),

  startPlexSignIn: () => post<{ id: string; url: string }>('/plex/sign-in'),
  plexSignIn: (id: string) => get<{ signedIn: boolean }>(`/plex/sign-in/${id}`),
  plexServers: (signIn: string) => get<PlexServer[]>(`/plex/sign-in/${signIn}/servers`),
  plexServersOf: (connectionId: number) => get<PlexServer[]>(`/plex/connections/${connectionId}/servers`),

  readMaintainerr: (source: string | File) => (typeof source === 'string' ? post<FoundSettings>('/import/maintainerr/address', { url: source }) : post<FoundSettings>('/import/maintainerr/file', source)),
  importMaintainerr: (id: string, services: number[]) => post<{ index: number; succeeded: boolean; message: string }[]>(`/import/maintainerr/${id}`, { services }),

  library: (kind: Kind) => get<Library>(`/library/${kind}?timeZone=${timeZone}`),
  lastYear: (kind: Kind) => get<Play[]>(`/library/${kind}/last-year`),
  plays: (id: number) => get<Play[]>(`/library/items/${id}/plays`),
  posterUrl: (item: LibraryItem) => `/api/library/items/${item.id}/poster?v=${item.poster}`,
  syncStatus: () => get<SyncStatus>('/library/sync'),
  startSync: () => post('/library/sync'),

  downloads: () => get<Downloads>('/downloads'),

  activity: (query: { kind?: string | null; status?: string | null; before?: number }) => {
    const parameters = new URLSearchParams(Object.entries(query).filter(([, value]) => value != null).map(([key, value]) => [key, String(value)]))
    return get<{ items: Activity[]; hasMore: boolean }>(`/activity?${parameters}`)
  },
  activitySteps: (id: number) => get<ActivityStep[]>(`/activity/${id}/steps`),
}
