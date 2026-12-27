import { computed, effectScope, reactive, ref, type Ref, shallowRef, watch } from 'vue'
import { api, type Feature, type FeatureUpdate, type Job, type Services, type SyncStatus } from './api'

export const session = reactive({ loaded: false, setupRequired: false, username: null as string | null })
export const features = reactive<Record<string, Feature>>({})
export const message = ref<{ text: string; isError: boolean } | null>(null)
export const version = ref('')

const preferences = new Map<string, Ref<unknown>>()
let storedPreferences: Record<string, unknown> = {}

export function notify(text: string) {
  message.value = { text, isError: false }
}

export function notifyError(error: unknown) {
  message.value = { text: error instanceof Error ? error.message : String(error), isError: true }
}

/** Loads what every page needs, so no page has to be drawn before it is known what is on it. */
export async function loadSession() {
  const account = await api.account()
  if (account.username) {
    const [stored, list, status] = await Promise.all([api.preferences(), api.features(), api.syncStatus()])
    storedPreferences = { ...stored, ...takeUnsaved() }
    for (const [key, value] of preferences) value.value = storedPreferences[key] ?? value.value
    useFeatures(list)
    Object.assign(sync, status)
    api.version().then((value) => (version.value = value.version), notifyError)
  }
  Object.assign(session, account, { loaded: true })
}

export const isOn = (key: string) => features[key]?.enabled ?? false

/** Changes the ones that are there already, because pages hold on to them. */
function useFeatures(list: Feature[]) {
  for (const feature of list) {
    if (features[feature.key]) Object.assign(features[feature.key]!, feature)
    else features[feature.key] = feature
  }
}

export async function loadFeatures() {
  useFeatures(await api.features())
}

export async function saveFeature(key: string, update: FeatureUpdate) {
  await api.saveFeature(key, { enabled: features[key]!.enabled, ...update })
  await loadFeatures()
  expectJobs()
}

/** The choices that the server hasn't confirmed yet, each with the timer of its save. */
const unsaved = new Map<string, number>()

async function savePreference(key: string) {
  const timer = unsaved.get(key)
  clearTimeout(timer)
  try {
    await api.savePreference(key, preferences.get(key)!.value)
  } catch (error) {
    notifyError(error)
  }
  if (unsaved.get(key) === timer) unsaved.delete(key) // Otherwise it changed again in the meantime.
}

// A page that opens right after this one can be faster than the last save, so it also gets what was not saved yet.
const UNSAVED = 'unsaved-preferences'
addEventListener('pagehide', () => {
  if (unsaved.size === 0) return
  sessionStorage.setItem(UNSAVED, JSON.stringify(Object.fromEntries([...unsaved.keys()].map((key) => [key, preferences.get(key)!.value]))))
  for (const key of unsaved.keys()) void savePreference(key)
})

function takeUnsaved(): Record<string, unknown> {
  const value = sessionStorage.getItem(UNSAVED)
  sessionStorage.removeItem(UNSAVED)
  return value ? JSON.parse(value) : {}
}

/** A choice in the UI that is stored on the server, so it is the same on every device. */
export function usePreference<T>(key: string, fallback: T): Ref<T> {
  const existing = preferences.get(key)
  if (existing) return existing as Ref<T>

  const preference = ref(storedPreferences[key] ?? fallback) as Ref<T>
  preferences.set(key, preference as Ref<unknown>)
  // Detached: otherwise it would stop together with the page that was the first to use it.
  effectScope(true).run(() =>
    watch(
      preference,
      () => {
        clearTimeout(unsaved.get(key))
        unsaved.set(key, window.setTimeout(savePreference, 400, key))
      },
      { deep: true },
    ),
  )
  return preference
}

/**
 * How many rows something had the last time, in this browser. While it loads, that many placeholders take the place of
 * the rows, so the page has the right size from the start.
 */
export function useRowCount(key: string, fallback: number) {
  const stored = Number(localStorage.getItem(`rows.${key}`) ?? fallback)
  return {
    expected: Number.isFinite(stored) ? stored : fallback,
    /** False the first time in this browser. */
    isKnown: localStorage.getItem(`rows.${key}`) !== null,
    remember: (count: number) => localStorage.setItem(`rows.${key}`, String(count)),
  }
}

/** The services with their state. Null until they are loaded. */
export const services = shallowRef<Services | null>(null)
export const hasServices = computed(() => (services.value ? services.value.connections.length > 0 : null))
export const brokenServices = computed(() => services.value?.connections.filter((connection) => connection.checkSucceeded === false) ?? [])

export async function loadServices() {
  services.value = await api.services()
}

/** What still has to be done, with what is busy first. */
export const jobs = shallowRef<Job[]>([])
/** How many jobs there were since the last time that nothing was waiting, for "3 of 12". */
export const jobsTotal = ref(0)
let knownJobs = new Set<number>()
let knownVersion: string | null = null
let knownProblem: string | null = null
let isOutdated = false
let reloadedAt = 0

async function loadJobs() {
  const { version, problem, jobs: list } = await api.jobs()
  jobsTotal.value = list.length === 0 ? 0 : jobsTotal.value + list.filter((job) => !knownJobs.has(job.id)).length
  const left = new Set(list.map((job) => job.id))
  isOutdated ||= knownVersion !== null && (version !== knownVersion || [...knownJobs].some((id) => !left.has(id)))
  if (problem && problem.id !== knownProblem && knownVersion !== null) notifyError(new Error(`${problem.title} didn't work. ${problem.message}`))
  knownJobs = left
  knownVersion = version
  knownProblem = problem?.id ?? null
  jobs.value = list
  // With a long list the pages are not loaded again after every single one.
  if (!isOutdated || (list.length > 0 && Date.now() - reloadedAt < 10_000)) return
  isOutdated = false
  reloadedAt = Date.now()
  await loadFeatures() // It can have paused something.
  sync.version++
}

/** The version goes up whenever there may be something new in the library. */
export const sync = reactive<SyncStatus & { version: number }>({ busy: false, syncedAt: null, attemptedAt: null, problems: [], version: 0 })
let timer = 0

/** Keeps an eye on the sync and the services: often while a sync runs, now and then otherwise. */
export async function watchServer() {
  clearTimeout(timer)
  if (!session.username) return
  try {
    const status = await api.syncStatus()
    if (!status.busy && (sync.busy || status.attemptedAt !== sync.attemptedAt)) sync.version++
    Object.assign(sync, status)
    await loadJobs()
    if (!sync.busy && jobs.value.length === 0) await loadServices()
  } catch {
    // The next round tries again.
  }
  clearTimeout(timer)
  timer = window.setTimeout(watchServer, sync.busy || jobs.value.length > 0 ? 1500 : 30_000)
}

export async function startSync() {
  try {
    await api.startSync()
    expectSync()
  } catch (error) {
    notifyError(error)
  }
}

/** The server starts a sync by itself after some changes; this shows it right away. */
export function expectSync() {
  sync.busy = true
  clearTimeout(timer)
  timer = window.setTimeout(watchServer, 800)
}

/** The same for what goes into the queue. */
export function expectJobs() {
  clearTimeout(timer)
  timer = window.setTimeout(watchServer, 150)
}

export async function stopJobs() {
  try {
    await api.stopJobs()
    notify('Nothing more will be done')
  } catch (error) {
    notifyError(error)
  }
  expectJobs()
}
