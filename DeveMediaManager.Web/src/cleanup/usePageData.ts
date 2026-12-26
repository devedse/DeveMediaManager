import { onBeforeUnmount, ref, shallowRef, watch } from 'vue'
import type { JobKind } from '@/api'
import { expectJobs, isOn, jobs, notifyError, sync } from '@/state'

const cache = new Map<string, unknown>()

/** The data of a page that is loaded again whenever something may have changed. What was there before stays until then. */
export function usePageData<T>(feature: string, load: () => Promise<T>) {
  const data = shallowRef<T | null>((cache.get(feature) as T | undefined) ?? null)
  let isActive = true

  async function reload() {
    if (!isOn(feature)) return
    try {
      const loaded = await load()
      cache.set(feature, loaded)
      if (isActive) data.value = loaded
    } catch (error) {
      notifyError(error)
    }
  }

  watch(() => [sync.version, isOn(feature)], reload, { immediate: true })
  onBeforeUnmount(() => (isActive = false))
  return { data, reload }
}

/** Runs something that ends up in the queue, such as a check or a removal. */
export function useAction() {
  const isSaving = ref(false)
  async function run(action: () => Promise<unknown>, done?: () => void) {
    isSaving.value = true
    try {
      await action()
      expectJobs()
      done?.()
      return true
    } catch (error) {
      notifyError(error)
      return false
    } finally {
      isSaving.value = false
    }
  }
  return { isSaving, run }
}

export const isWaitingFor = (kind: JobKind) => jobs.value.some((job) => job.kind === kind)
