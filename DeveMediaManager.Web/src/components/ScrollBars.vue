<script setup lang="ts">
import { onBeforeUnmount, onMounted, reactive, useTemplateRef } from 'vue'

/**
 * Scrollbars that are always visible, for the element right before this one. Many browsers only show their own while
 * someone scrolls, so nobody sees that there is more. Both belong in an element with a position.
 */
const THICK = 12
const root = useTemplateRef<HTMLElement>('root')
const box = reactive({ left: 0, top: 0, width: 0, height: 0 })
const bars = reactive({ y: { isNeeded: false, track: 0, thumb: 0, start: 0 }, x: { isNeeded: false, track: 0, thumb: 0, start: 0 } })
let scroller: HTMLElement
let sizes: ResizeObserver | undefined
let children: MutationObserver | undefined

/** The names of what is measured, for each direction. */
const names = { y: { all: 'scrollHeight', seen: 'clientHeight', at: 'scrollTop', pointer: 'clientY' }, x: { all: 'scrollWidth', seen: 'clientWidth', at: 'scrollLeft', pointer: 'clientX' } } as const
type Axis = keyof typeof names

function measure() {
  let [left, top] = [0, 0]
  for (let element: HTMLElement | null = scroller; element && element !== root.value!.offsetParent; element = element.offsetParent as HTMLElement | null) {
    left += element.offsetLeft
    top += element.offsetTop
  }
  // The titles of the columns stay where they are, so the bar starts below them.
  const head = scroller.querySelector<HTMLElement>(':scope > table > thead')?.offsetHeight ?? 0
  Object.assign(box, { left, top: top + head, width: scroller.clientWidth, height: scroller.clientHeight - head })
  for (const axis of ['x', 'y'] as const) bars[axis].isNeeded = scroller[names[axis].all] > scroller[names[axis].seen] + 1
  for (const axis of ['x', 'y'] as const) {
    const [all, seen] = [scroller[names[axis].all], scroller[names[axis].seen]]
    const track = (axis === 'y' ? box.height : box.width) - (bars[axis === 'y' ? 'x' : 'y'].isNeeded ? THICK : 0)
    const thumb = Math.max(32, Math.round((track * seen) / all))
    Object.assign(bars[axis], { track, thumb, start: all > seen ? Math.round(((track - thumb) * scroller[names[axis].at]) / (all - seen)) : 0 })
  }
}

function drag(event: PointerEvent, axis: Axis) {
  const { all, seen, at, pointer } = names[axis]
  const thumb = event.currentTarget as HTMLElement
  const [from, start] = [event[pointer], scroller[at]]
  const factor = (scroller[all] - scroller[seen]) / Math.max(1, bars[axis].track - bars[axis].thumb)
  const move = (now: PointerEvent) => (scroller[at] = start + (now[pointer] - from) * factor)
  thumb.setPointerCapture(event.pointerId)
  thumb.addEventListener('pointermove', move)
  thumb.addEventListener('lostpointercapture', () => thumb.removeEventListener('pointermove', move), { once: true })
}

/** A press next to the thumb goes one screen further. */
function page(event: PointerEvent, axis: Axis) {
  const track = (event.currentTarget as HTMLElement).getBoundingClientRect()
  const pressed = axis === 'y' ? event.clientY - track.top : event.clientX - track.left
  const step = scroller[names[axis].seen] * 0.9 * (pressed < bars[axis].start ? -1 : 1)
  scroller.scrollBy({ [axis === 'y' ? 'top' : 'left']: step, behavior: 'smooth' })
}

onMounted(() => {
  const before = root.value!.previousElementSibling as HTMLElement
  scroller = before.querySelector<HTMLElement>(':scope > .v-table__wrapper') ?? before
  scroller.toggleAttribute('data-scroller', true)
  scroller.addEventListener('scroll', measure, { passive: true })
  sizes = new ResizeObserver(measure)
  const observe = () => [scroller, ...scroller.children].forEach((element) => sizes!.observe(element))
  children = new MutationObserver(observe)
  children.observe(scroller, { childList: true })
  observe()
  measure()
})

onBeforeUnmount(() => {
  sizes?.disconnect()
  children?.disconnect()
  scroller?.removeEventListener('scroll', measure)
})
</script>

<template>
  <div ref="root" class="scroll-bars" aria-hidden="true" :style="{ left: `${box.left}px`, top: `${box.top}px`, width: `${box.width}px`, height: `${box.height}px` }" @wheel.passive="scroller.scrollBy($event.deltaX, $event.deltaY)">
    <template v-for="axis in ['y', 'x'] as const" :key="axis">
      <div v-if="bars[axis].isNeeded" class="track" :class="axis" :style="{ [axis === 'y' ? 'height' : 'width']: `${bars[axis].track}px` }" @pointerdown.self.prevent="page($event, axis)">
        <div class="thumb" :style="{ [axis === 'y' ? 'height' : 'width']: `${bars[axis].thumb}px`, transform: `translate${axis.toUpperCase()}(${bars[axis].start}px)` }" @pointerdown.prevent="drag($event, axis)" />
      </div>
    </template>
  </div>
</template>

<style scoped>
.scroll-bars {
  pointer-events: none;
  position: absolute;
  z-index: 4;
}

.track {
  pointer-events: auto;
  position: absolute;
  touch-action: none;
}

.y {
  right: 0;
  top: 0;
  width: 12px;
}

.x {
  bottom: 0;
  height: 12px;
  left: 0;
}

.thumb {
  display: grid;
  place-items: center;
}

.y .thumb {
  width: 100%;
}

.x .thumb {
  height: 100%;
}

.thumb::before {
  background: var(--scroll);
  border-radius: 4px;
  content: '';
  transition: background-color 0.15s ease, width 0.15s ease, height 0.15s ease;
}

.y .thumb::before {
  height: calc(100% - 4px);
  width: 6px;
}

.x .thumb::before {
  height: 6px;
  width: calc(100% - 4px);
}

.track:hover .thumb::before,
.thumb:active::before {
  background: var(--ink-soft);
}

.y:hover .thumb::before {
  width: 8px;
}

.x:hover .thumb::before {
  height: 8px;
}

/* A finger scrolls the list itself. There the bar only shows where you are. */
@media (pointer: coarse) {
  .track {
    pointer-events: none;
  }

  .y .thumb::before {
    width: 4px;
  }

  .x .thumb::before {
    height: 4px;
  }
}
</style>
