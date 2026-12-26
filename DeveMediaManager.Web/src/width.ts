import { onBeforeUnmount, onMounted, ref, type Ref } from 'vue'

/** The width of an element. Known before it is drawn for the first time, so nothing jumps. */
export function useWidth(element: Readonly<Ref<HTMLElement | null>>) {
  const width = ref(0)
  const observer = new ResizeObserver(([entry]) => (width.value = entry!.contentRect.width))
  onMounted(() => {
    width.value = element.value!.clientWidth
    observer.observe(element.value!)
  })
  onBeforeUnmount(() => observer.disconnect())
  return width
}
