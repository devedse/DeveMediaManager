import { computed, ref, shallowRef, watch, type Ref } from 'vue'
import type { CheckedList, Seen } from '@/api'

/**
 * Asks whether something may go by itself, with the list that it starts with. The list stays the way it was shown, because
 * that is what someone agrees to. When it is another one by now the server refuses, and then the new one is shown.
 */
export function useAutoQuestion<T extends { seen: Seen }>(data: Ref<CheckedList | null>, reload: () => Promise<void>, find: () => T[]) {
  const isOpen = ref(false)
  const items = shallowRef<T[]>([])
  const isOld = computed(() => data.value?.isCurrent === false)

  const look = () => (items.value = find())

  function ask() {
    look()
    isOpen.value = true
  }

  /** @param save Returns whether it went well. */
  async function agree(save: (confirmed: Seen[]) => Promise<boolean>) {
    if (await save(items.value.map((item) => item.seen))) return (isOpen.value = false)
    await reload()
    look()
  }

  watch(isOld, (old) => !old && isOpen.value && look())
  return { isOpen, items, ask, agree, isOld, warning: computed(() => isOld.value && 'A setting or a service changed since the last check, so this list can be different now. Check again first.') }
}
