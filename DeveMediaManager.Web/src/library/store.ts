import { shallowRef, watch, type ShallowRef } from 'vue'
import { api, type Kind, type Library, type Play } from '@/api'
import { features, notifyError, sync } from '@/state'

/** The library of one kind, shared by all pages. It stays while a newer one is loading, so a page that you come back to is there at once. */
export interface LibraryStore {
  library: ShallowRef<Library | null>
  year: ShallowRef<Play[] | null>
}

export const featureOf = (kind: Kind) => (kind === 'Movie' ? 'movies' : 'series')

const stores = new Map<Kind, LibraryStore & { loadedFor: string }>()

/** Loads the library when it is needed, and again after every sync. */
export function useLibrary(kind: Kind): LibraryStore {
  let store = stores.get(kind)
  if (!store) stores.set(kind, (store = { library: shallowRef(null), year: shallowRef(null), loadedFor: '' }))
  const current = store
  const feature = features[featureOf(kind)]!

  watch(
    () => (feature.enabled ? `${sync.version} ${feature.minimumPercent}` : ''),
    async (version) => {
      if (!version || current.loadedFor === version) return
      current.loadedFor = version
      try {
        const [library, year] = await Promise.all([api.library(kind), api.lastYear(kind)])
        if (current.loadedFor !== version) return
        current.library.value = library
        current.year.value = year
      } catch (error) {
        current.loadedFor = ''
        notifyError(error)
      }
    },
    { immediate: true },
  )
  return current
}
