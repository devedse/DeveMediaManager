import { reactive, shallowRef, watch, type ShallowRef } from 'vue'
import { api, type Kind, type KeptTitle, type Library, type Play, type TitleRule } from '@/api'
import { features, notifyError, sync } from '@/state'
import type { Filters } from './filters'

/** The library of one kind, shared by all pages. It stays while a newer one is loading, so a page that you come back to is there at once. */
export interface LibraryStore {
  library: ShallowRef<Library | null>
  year: ShallowRef<Play[] | null>
  rules: ShallowRef<TitleRule[]>
  kept: ShallowRef<KeptTitle[]>
  /** The filters of a rule that were changed and not saved yet. They survive a visit to another page. */
  drafts: Record<number, Filters>
}

export const featureOf = (kind: Kind) => (kind === 'Movie' ? 'movies' : 'series')

const stores = new Map<Kind, LibraryStore & { loadedFor: string }>()

function storeOf(kind: Kind) {
  let store = stores.get(kind)
  if (!store) stores.set(kind, (store = { library: shallowRef(null), year: shallowRef(null), rules: shallowRef([]), kept: shallowRef([]), drafts: reactive({}), loadedFor: '' }))
  return store
}

/** Loads the library when it is needed, and again after every sync. */
export function useLibrary(kind: Kind): LibraryStore {
  const current = storeOf(kind)
  const feature = features[featureOf(kind)]!

  watch(
    () => (feature.enabled ? `${sync.version} ${feature.minimumPercent}` : ''),
    async (version) => {
      if (!version || current.loadedFor === version) return
      current.loadedFor = version
      try {
        const [library, year, rules, kept] = await Promise.all([api.library(kind), api.lastYear(kind), api.titleRules(kind), api.kept(kind)])
        if (current.loadedFor !== version) return
        current.rules.value = rules
        current.kept.value = kept
        current.year.value = year
        current.library.value = library
      } catch (error) {
        current.loadedFor = ''
        notifyError(error)
      }
    },
    { immediate: true },
  )
  return current
}

/** After a change of the rules or of what is excluded. The library itself is the same then. */
export async function reloadRules(kind: Kind) {
  const store = storeOf(kind)
  const [rules, kept] = await Promise.all([api.titleRules(kind), api.kept(kind)])
  store.rules.value = rules
  store.kept.value = kept
}

/** When the server knows something else than what is on the page. */
export async function reloadLibrary(kind: Kind) {
  storeOf(kind).library.value = await api.library(kind)
}
