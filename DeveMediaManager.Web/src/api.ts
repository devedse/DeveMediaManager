export type Kind = 'Movie' | 'Series'

export interface ServiceDefinition {
  key: string
  name: string
  group: string
  description: string
  credentials: 'ApiKey' | 'Token' | 'Login'
  urlExample: string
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
  checkedAt: string | null
  checkSucceeded: boolean | null
  checkMessage: string | null
}

export interface ConnectionInput {
  type: string
  name: string
  url: string
  apiKey: string
  username: string
  password: string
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
  bestPercent: number
  lastWatchedAt: string
  seasons: { number: number; completed: number; lastWatchedAt: string }[]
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
  episodeCount: number
  episodeFileCount: number
  lastWatchedAt: string | null
  playCount: number
  monthlyMinutes: number[]
  seasons: Season[]
  watchers: Watcher[]
  requests: { user: string; requestedAt: string }[]
}

export interface Library {
  syncedAt: string | null
  historyStartsAt: string | null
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

let onLoggedOut = () => {}

/** Called when the server says that the login is no longer valid. */
export function whenLoggedOut(callback: () => void) {
  onLoggedOut = callback
}

async function send<T>(method: string, path: string, body?: unknown): Promise<T> {
  let response: Response
  try {
    response = await fetch(`/api${path}`, {
      method,
      headers: body === undefined ? undefined : { 'Content-Type': 'application/json' },
      body: body === undefined ? undefined : JSON.stringify(body),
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

export const api = {
  account: () => get<{ setupRequired: boolean; username: string | null }>('/account'),
  setup: (username: string, password: string) => post('/account/setup', { username, password }),
  login: (username: string, password: string) => post('/account/login', { username, password }),
  logout: () => post('/account/logout'),
  changePassword: (currentPassword: string, newPassword: string) => post('/account/password', { currentPassword, newPassword }),

  preferences: () => get<Record<string, unknown>>('/preferences'),
  savePreference: (key: string, value: unknown) => put(`/preferences/${encodeURIComponent(key)}`, value),
  features: () => get<{ key: string; name: string; enabled: boolean }[]>('/features'),
  setFeature: (key: string, enabled: boolean) => put(`/features/${key}`, { enabled }),
  settings: () => get<AppSettings>('/settings'),
  saveSettings: (settings: AppSettings) => put('/settings', settings),
  version: () => get<{ version: string }>('/version'),

  services: () => get<{ definitions: ServiceDefinition[]; connections: Connection[] }>('/services'),
  testService: (input: ConnectionInput, id?: number) => post<{ succeeded: boolean; message: string }>(`/services/test${id ? `?id=${id}` : ''}`, input),
  saveService: (input: ConnectionInput, id?: number) => (id ? put<Connection>(`/services/${id}`, input) : post<Connection>('/services', input)),
  removeService: (id: number) => send<void>('DELETE', `/services/${id}`),

  library: (kind: Kind) => get<Library>(`/library/${kind}`),
  lastYear: (kind: Kind) => get<Play[]>(`/library/${kind}/last-year`),
  plays: (id: number) => get<Play[]>(`/library/items/${id}/plays`),
  posterUrl: (id: number) => `/api/library/items/${id}/poster`,
  syncStatus: () => get<{ busy: boolean; syncedAt: string | null }>('/library/sync'),
  startSync: () => post('/library/sync'),

  activity: (query: { kind?: string | null; status?: string | null; before?: number }) => {
    const parameters = new URLSearchParams(Object.entries(query).filter(([, value]) => value != null).map(([key, value]) => [key, String(value)]))
    return get<{ items: Activity[]; hasMore: boolean }>(`/activity?${parameters}`)
  },
  activitySteps: (id: number) => get<ActivityStep[]>(`/activity/${id}/steps`),
}
