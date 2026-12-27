import { onScopeDispose, ref, watch, type Ref } from 'vue'

/** The width of an element. Known before it is drawn for the first time, so nothing jumps. */
export function useWidth(element: Readonly<Ref<HTMLElement | null>>) {
  const width = ref(0)
  const observer = new ResizeObserver(([entry]) => (width.value = entry!.contentRect.width))
  watch(
    element,
    (now) => {
      observer.disconnect()
      if (!now) return
      width.value = now.clientWidth
      observer.observe(now)
    },
    { flush: 'post', immediate: true },
  )
  onScopeDispose(() => observer.disconnect())
  return width
}
