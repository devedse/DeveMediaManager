import { reactive, ref, watch, type Ref } from 'vue'
import { api } from './api'

export const session = reactive({ loaded: false, setupRequired: false, username: null as string | null })
export const features = reactive<Record<string, boolean>>({})
export const message = ref<{ text: string; isError: boolean } | null>(null)

const preferences = new Map<string, Ref<unknown>>()
let storedPreferences: Record<string, unknown> = {}

export function notify(text: string) {
  message.value = { text, isError: false }
}

export function notifyError(error: unknown) {
  message.value = { text: error instanceof Error ? error.message : String(error), isError: true }
}

export async function loadSession() {
  const account = await api.account()
  if (account.username) {
    const [stored, list] = await Promise.all([api.preferences(), api.features()])
    storedPreferences = stored
    for (const [key, value] of preferences) value.value = stored[key] ?? value.value
    for (const feature of list) features[feature.key] = feature.enabled
  }
  Object.assign(session, account, { loaded: true })
}

export async function setFeature(key: string, enabled: boolean) {
  await api.setFeature(key, enabled)
  features[key] = enabled
}

/** A choice in the UI that is stored on the server, so it is the same on every device. */
export function usePreference<T>(key: string, fallback: T): Ref<T> {
  const existing = preferences.get(key)
  if (existing) return existing as Ref<T>

  const preference = ref(storedPreferences[key] ?? fallback) as Ref<T>
  preferences.set(key, preference as Ref<unknown>)
  let timer = 0
  watch(
    preference,
    (value) => {
      clearTimeout(timer)
      timer = window.setTimeout(() => api.savePreference(key, value).catch(notifyError), 400)
    },
    { deep: true },
  )
  return preference
}

export const sync = reactive({ busy: false, syncedAt: null as string | null })
let syncTimer = 0

/** Keeps an eye on the sync: often while it runs, now and then otherwise. */
export async function watchSync() {
  clearTimeout(syncTimer)
  if (!session.username) return
  try {
    Object.assign(sync, await api.syncStatus())
  } catch {
    // The next round tries again.
  }
  syncTimer = window.setTimeout(watchSync, sync.busy ? 1500 : 30_000)
}

export async function startSync() {
  try {
    await api.startSync()
    sync.busy = true
    clearTimeout(syncTimer)
    syncTimer = window.setTimeout(watchSync, 800)
  } catch (error) {
    notifyError(error)
  }
}
