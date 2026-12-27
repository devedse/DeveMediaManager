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
  /** Someone can choose which of its libraries this app looks at. */
  hasLibraries: boolean
}

export interface ServerLibrary {
  id: string
  name: string
  kind: Kind
  isLeftOut: boolean
  /** Null when it isn't known yet. */
  titles: number | null
  sizeBytes: number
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

/** Whether something is only removed when you ask for it, or by itself. */
export type RemovalMode = 'Manual' | 'Auto'

export interface TorrentOptions {
  partlyUsedGigabytes: number
}

export interface LeftoverOptions {
  minimumDays: number
  reasons: LeftoverReason[]
}

export interface DuplicateOptions {
  hour: number
  everyDays: number
  minimumMegabytes: number
}

export interface Feature {
  key: string
  name: string
  enabled: boolean
  minimumPercent: number | null
  /** Null when the page has no such choice, or when it has one per rule. */
  mode: RemovalMode | null
  options: TorrentOptions | LeftoverOptions | DuplicateOptions | null
  pausedBecause: string | null
}

/** Stands for something exactly as it was shown. The server refuses to remove it when it became something else in the meantime. */
export type Seen = string

/** What is left out stays as it is. */
export interface FeatureUpdate {
  enabled?: boolean
  minimumPercent?: number | null
  mode?: RemovalMode
  options?: Feature['options']
  /** With Auto: everything that was in the list that you agreed to, see Seen. */
  confirmed?: Seen[]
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

/** Why what is known about a title may be wrong. No rule removes it by itself then. */
export type Doubt = 'NotInServer' | 'LoosePlays' | 'LostByManager'

export interface LibraryItem {
  id: number
  seen: Seen
  title: string
  sortTitle: string
  year: number | null
  sizeBytes: number
  addedAt: string | null
  /** For a series: when its newest episode came in. */
  newestEpisodeAt: string | null
  /** When something of it came in for the last time. */
  lastAddedAt: string | null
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
  doubt: Doubt | null
}

export interface Library {
  historyStartsAt: string | null
  /** The media servers that have titles of this kind, and don't know of anything that was watched. */
  withoutHistory: string[]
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

/** Filters with a name. An automatic one removes what it finds after every sync. */
export interface TitleRule {
  id: number
  name: string
  filters: unknown
  mode: RemovalMode
  pausedBecause: string | null
  lastRunAt: string | null
  lastResult: string | null
}

export interface RuleUpdate {
  name: string
  filters: unknown
  mode: RemovalMode
  confirmed?: Seen[]
}

export interface RulePreview {
  ids: number[]
  sizeBytes: number
  /** Titles that were here before the watch history starts, so nobody knows whether they were watched. */
  uncertainIds: number[]
  kept: number
  /** Why these filters can't be automatic. */
  mistake: string | null
  /** Why it would do nothing right now. */
  problem: string | null
}

export interface KeptTitle {
  id: number
  /** The rule that leaves it alone, or 0 for all of them. */
  ruleId: number
  /** The titles in the library that it is about: more than one when there are copies, none when it isn't there now. */
  itemIds: number[]
  title: string
  keptBy: string
  keptAt: string
}

/** The version is another one after every job that is done. */
export interface Jobs {
  version: string
  problem: { id: string; title: string; message: string } | null
  jobs: Job[]
}

export type JobKind = 'RemoveTitle' | 'RemoveTorrent' | 'RemoveLeftover' | 'LinkDuplicates' | 'CheckTorrents' | 'CheckLeftovers' | 'FindDuplicates'

/** Something that waits for its turn, or is busy. */
export interface Job {
  id: number
  kind: JobKind
  title: string
  groupKey: string
  isRunning: boolean
  payload: { itemId?: number; seasons?: number[] | null; connectionId?: number; hash?: string; path?: string; setId?: number }
}

export type TorrentUse = 'Downloading' | 'Unknown' | 'WaitingForImport' | 'InUse' | 'PartlyInUse' | 'NoLongerNeeded' | 'NeverImported'

export interface Torrent {
  clientId: number
  hash: string
  seen: Seen
  name: string
  tracker: string | null
  category: string | null
  sizeBytes: number
  use: TorrentUse
  unusedBytes: number
  freesBytes: number
  canGo: boolean
  canGoAt: string | null
  explanation: string
  sharesFiles: boolean
  /** Something in it was never in the library, so it goes for good. */
  mayBeOnlyCopy: boolean
  addedAt: string | null
  finishedAt: string | null
  isStopped: boolean
  seedingSeconds: number
  ratio: number | null
  itemId: number | null
  fileCount: number
}

export interface TrackerRule {
  tracker: string
  mode: RemovalMode
  minimumDays: number
  minimumRatio: number | null
  pausedBecause: string | null
}

/** False when a setting or a service changed since the last check, so the next one can find something else. */
export interface CheckedList {
  isCurrent: boolean
}

/** What needs the services and the media folder, and so can't always find out everything. */
export interface CarefulList extends CheckedList {
  problem: string | null
}

export interface Torrents extends CarefulList {
  hasMedia: boolean
  checkedAt: string | null
  torrents: Torrent[]
  rules: TrackerRule[]
}

export interface FileUse {
  path: string
  sizeBytes: number
  usedAt: string | null
}

export type LeftoverReason = 'Suspicious' | 'Failed' | 'Imported' | 'WithoutTorrent' | 'NeverImported' | 'Unknown' | 'Busy'

export interface Leftover {
  path: string
  seen: Seen
  name: string
  client: string
  reason: LeftoverReason
  explanation: string
  isFolder: boolean
  sizeBytes: number
  freesBytes: number
  changedAt: string
  canGo: boolean
  files: FileUse[]
}

export interface Leftovers extends CarefulList {
  hasMedia: boolean
  items: Leftover[]
}

export interface DuplicateSet {
  id: number
  seen: Seen
  sizeBytes: number
  freesBytes: number
  copies: number
  state: 'Found' | 'Impossible' | 'Different'
  explanation: string | null
  /** Names with the same number are links to each other already. */
  files: { path: string; copy: number }[]
}

export interface Duplicates extends CheckedList {
  hasMedia: boolean
  checkedAt: string | null
  sets: DuplicateSet[]
}

/** A folder of the library that the app can't see. */
export interface HiddenFolder {
  /** Null when it is everything that a service has. */
  folder: string | null
  because: 'NotAllowed' | 'NotThere' | 'NotFound' | 'Empty'
  services: string[]
  titles: number
  libraries: string[]
}

export interface Folders {
  root: string
  isThere: boolean
  /** It isn't there now, and was before. */
  wasThere: boolean
  canWrite: boolean
  freeBytes: number
  totalBytes: number
  hidden: HiddenFolder[]
  services: { id: number; type: string; name: string; wasLookedFor: boolean; folders: { service: string; here: string; matches: number; isCertain: boolean; isChosen: boolean }[] }[]
}

export interface Space {
  hasMedia: boolean
  freeBytes: number
  totalBytes: number
  freedBytes: number
  freed: { year: number; month: number; kind: ActivityKind; bytes: number }[]
  ready: { feature: string; count: number; bytes: number; isAuto: boolean }[]
}

export type ActivityStatus = 'Running' | 'Succeeded' | 'Warning' | 'Failed' | 'Interrupted'
export type ActivityKind = 'Sync' | 'Services' | 'Settings' | 'Account' | 'Titles' | 'Torrents' | 'Leftovers' | 'Duplicates'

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
    throw new Error('Unable to connect to DeveMediaManager. Check that it is running.')
  }

  if (response.status === 401) onLoggedOut()
  if (!response.ok) throw new ApiError(await readProblem(response), response.status)
  const text = await response.text()
  return (text ? JSON.parse(text) : undefined) as T
}

/** Something that the server refused or could not do, with the reason as the message. */
export class ApiError extends Error {
  constructor(
    message: string,
    readonly status: number,
  ) {
    super(message)
  }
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
  return `Unexpected error (${response.status}). Check the DeveMediaManager log for details.`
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
  saveFeature: (key: string, update: FeatureUpdate & { enabled: boolean }) => put(`/features/${key}`, update),
  settings: () => get<AppSettings>('/settings'),
  saveSettings: (settings: AppSettings) => put('/settings', settings),
  version: () => get<{ version: string }>('/version'),

  services: () => get<Services>('/services'),
  checkServices: () => post<Services>('/services/check'),
  testService: (input: ConnectionInput, id?: number) => post<TestResult>(`/services/test${id ? `?id=${id}` : ''}`, input),
  saveService: (input: ConnectionInput, id?: number) => (id ? put<Connection>(`/services/${id}`, input) : post<Connection>('/services', input)),
  removeService: (id: number) => remove(`/services/${id}`),
  libraries: (id: number) => get<ServerLibrary[]>(`/services/${id}/libraries`),
  leaveOut: (id: number, libraries: string[]) => put(`/services/${id}/libraries`, libraries),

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

  titleRules: (kind: Kind) => get<TitleRule[]>(`/title-rules/${kind}`),
  previewRule: (kind: Kind, filters: unknown, ruleId?: number) => post<RulePreview>(`/title-rules/${kind}/preview`, { filters, ruleId }),
  addRule: (kind: Kind, rule: RuleUpdate) => post<TitleRule>(`/title-rules/${kind}`, rule),
  saveRule: (id: number, rule: RuleUpdate) => put<TitleRule>(`/title-rules/${id}`, rule),
  removeRule: (id: number) => remove(`/title-rules/${id}`),
  kept: (kind: Kind) => get<KeptTitle[]>(`/kept/${kind}`),
  keep: (itemIds: number[], ruleId: number) => post('/kept', { itemIds, ruleId }),
  stopKeeping: (id: number) => remove(`/kept/${id}`),
  removeTitles: (items: { id: number; seen: Seen; seasons?: number[] }[]) => post<{ added: number }>('/library/remove', { items }),

  jobs: () => get<Jobs>('/jobs'),
  stopJobs: () => remove('/jobs'),

  downloads: () => get<Downloads>('/downloads'),

  torrents: () => get<Torrents>('/torrents'),
  torrentFiles: (torrent: Torrent) => get<FileUse[]>(`/torrents/${torrent.clientId}/${encodeURIComponent(torrent.hash)}/files`),
  checkTorrents: () => post('/torrents/check'),
  saveTrackerRule: (rule: { tracker: string; mode: RemovalMode; minimumDays: number; minimumRatio: number | null; confirmed?: Seen[] }) => put('/torrents/rules', rule),
  removeTrackerRule: (tracker: string) => remove(`/torrents/rules/${encodeURIComponent(tracker)}`),
  removeTorrents: (torrents: Torrent[]) => post<{ added: number }>('/torrents/remove', torrents.map(({ clientId, hash, seen }) => ({ clientId, hash, seen }))),

  leftovers: () => get<Leftovers>('/leftovers'),
  checkLeftovers: () => post('/leftovers/check'),
  removeLeftovers: (leftovers: Leftover[]) => post<{ added: number }>('/leftovers/remove', leftovers.map(({ path, seen }) => ({ path, seen }))),

  duplicates: () => get<Duplicates>('/duplicates'),
  checkDuplicates: () => post('/duplicates/check'),
  linkDuplicates: (ids: number[]) => post<{ added: number }>('/duplicates/link', ids),

  folders: () => get<Folders>('/folders'),
  forgetMedia: () => remove('/folders'),
  saveFolders: (id: number, folders: { service: string; here: string }[]) => put(`/folders/${id}`, folders),
  space: () => get<Space>('/space'),

  activity: (query: { kind?: string | null; status?: string | null; before?: number }) => {
    const parameters = new URLSearchParams(Object.entries(query).filter(([, value]) => value != null).map(([key, value]) => [key, String(value)]))
    return get<{ items: Activity[]; hasMore: boolean }>(`/activity?${parameters}`)
  },
  activitySteps: (id: number) => get<ActivityStep[]>(`/activity/${id}/steps`),
}
