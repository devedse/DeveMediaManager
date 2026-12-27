import type { Directive } from 'vue'

const updates = new WeakMap<HTMLElement, () => void>()
const observers = new WeakMap<HTMLElement, ResizeObserver>()
const chosen = new WeakMap<HTMLElement, Element | null>()

/** For a row that scrolls sideways, such as tabs: its edge fades when there is more on that side, and what is chosen is in sight. */
export const vMore: Directive<HTMLElement> = {
  mounted(row) {
    const update = () => {
      const current = row.querySelector<HTMLElement>('[aria-current], [aria-pressed="true"]')
      if (current && chosen.get(row) !== current) {
        chosen.set(row, current)
        const [start, end] = [current.offsetLeft - row.offsetLeft - 56, current.offsetLeft - row.offsetLeft + current.offsetWidth + 56]
        if (start < row.scrollLeft) row.scrollLeft = start
        else if (end > row.scrollLeft + row.clientWidth) row.scrollLeft = end - row.clientWidth
      }
      row.toggleAttribute('data-more-start', row.scrollLeft > 4)
      row.toggleAttribute('data-more-end', row.scrollLeft + row.clientWidth < row.scrollWidth - 4)
    }
    updates.set(row, update)
    const observer = new ResizeObserver(update)
    observers.set(row, observer)
    observer.observe(row)
    row.addEventListener('scroll', update, { passive: true })
    update()
  },
  updated: (row) => updates.get(row)?.(),
  unmounted: (row) => observers.get(row)?.disconnect(),
}
