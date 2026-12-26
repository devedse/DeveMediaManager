import { computed, reactive, ref, shallowRef, watch, type Ref } from 'vue'
import { api, type Feature, type Services, type SyncStatus } from './api'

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
    storedPreferences = stored
    for (const [key, value] of preferences) value.value = stored[key] ?? value.value
    for (const feature of list) features[feature.key] = feature
    Object.assign(sync, status)
    api.version().then((value) => (version.value = value.version), notifyError)
  }
  Object.assign(session, account, { loaded: true })
}

export const isOn = (key: string) => features[key]?.enabled ?? false

export async function saveFeature(key: string, enabled: boolean, minimumPercent = features[key]!.minimumPercent) {
  await api.saveFeature(key, enabled, minimumPercent)
  Object.assign(features[key]!, { enabled, minimumPercent })
}

const unsaved = new Map<string, number>()

function savePreference(key: string) {
  clearTimeout(unsaved.get(key))
  unsaved.delete(key)
  api.savePreference(key, preferences.get(key)!.value).catch(notifyError)
}

addEventListener('pagehide', () => [...unsaved.keys()].forEach(savePreference))

/** A choice in the UI that is stored on the server, so it is the same on every device. */
export function usePreference<T>(key: string, fallback: T): Ref<T> {
  const existing = preferences.get(key)
  if (existing) return existing as Ref<T>

  const preference = ref(storedPreferences[key] ?? fallback) as Ref<T>
  preferences.set(key, preference as Ref<unknown>)
  watch(
    preference,
    () => {
      clearTimeout(unsaved.get(key))
      unsaved.set(key, window.setTimeout(savePreference, 400, key))
    },
    { deep: true },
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
    if (!sync.busy) await loadServices()
  } catch {
    // The next round tries again.
  }
  clearTimeout(timer)
  timer = window.setTimeout(watchServer, sync.busy ? 1500 : 30_000)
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
