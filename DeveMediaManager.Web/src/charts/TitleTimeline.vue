<script setup lang="ts">
import { computed, ref } from 'vue'
import type { Play } from '@/api'
import { dayNumber, formatDate, formatDuration, formatEpisodes, formatShortDate } from '@/format'
import ChartTip from './ChartTip.vue'

/** When every person watched one title in the last year: one dot per day, larger when more was watched. */
const props = defineProps<{ plays: Play[]; marks: { at: string; label: string }[]; now: Date }>()

interface Dot {
  user: string
  left: number
  size: number
  minutes: number
  completed: boolean
  plays: Play[]
}

const hovered = ref<{ dot: Dot; x: number; y: number } | null>(null)
const start = computed(() => dayNumber(props.now) - 365)
const toLeft = (date: string | Date) => ((dayNumber(date) - start.value) / 365) * 100

const months = computed(() => {
  const list: { left: number; label: string }[] = []
  for (let i = 11; i >= 0; i--) {
    const first = new Date(props.now.getFullYear(), props.now.getMonth() - i, 1)
    list.push({ left: toLeft(first), label: first.toLocaleDateString('en-GB', { month: 'short' }) })
  }
  return list
})

const visibleMarks = computed(() => props.marks.filter((mark) => toLeft(mark.at) >= 0).map((mark) => ({ ...mark, left: toLeft(mark.at) })))

const people = computed(() => {
  const days = new Map<string, Dot>()
  const users = new Map<string, Dot[]>()
  for (const play of props.plays) {
    if (!users.has(play.user)) users.set(play.user, [])
    const left = toLeft(play.at)
    if (left < 0) continue
    const key = `${play.user}\n${dayNumber(play.at)}`
    let dot = days.get(key)
    if (!dot) {
      dot = { user: play.user, left, size: 0, minutes: 0, completed: false, plays: [] }
      days.set(key, dot)
      users.get(play.user)!.push(dot)
    }
    dot.minutes += Math.max(1, play.minutes)
    dot.completed ||= play.completed
    dot.plays.push(play)
  }
  for (const dot of days.values()) dot.size = Math.min(20, 9 + Math.sqrt(dot.minutes / 60) * 3)
  return [...users].map(([user, dots]) => ({ user, dots })).sort((a, b) => b.dots.length - a.dots.length)
})

const hasPartial = computed(() => people.value.some((person) => person.dots.some((dot) => !dot.completed)))

function show(event: Event, dot: Dot) {
  const box = (event.currentTarget as HTMLElement).getBoundingClientRect()
  hovered.value = { dot, x: box.left + box.width / 2, y: box.top + box.height / 2 }
}
</script>

<template>
  <div class="timeline">
    <div v-for="person in people" :key="person.user" class="row">
      <span class="name truncate small" :title="person.user">{{ person.user }}</span>
      <div class="track">
        <span v-for="mark in visibleMarks" :key="mark.label" class="mark" :style="{ left: `${mark.left}%` }" />
        <span v-if="person.dots.length === 0" class="small soft none">Over a year ago</span>
        <button
          v-for="dot in person.dots"
          :key="dot.left"
          type="button"
          class="hit"
          :style="{ left: `${dot.left}%` }"
          :aria-label="`${person.user}, ${formatDate(dot.plays[0]!.at)}: ${formatDuration(dot.minutes)}`"
          @mouseenter="show($event, dot)"
          @mouseleave="hovered = null"
          @focus="show($event, dot)"
          @blur="hovered = null"
        >
          <span class="dot" :class="{ partial: !dot.completed }" :style="{ width: `${dot.size}px`, height: `${dot.size}px` }" />
        </button>
      </div>
    </div>
    <div class="row" aria-hidden="true">
      <span />
      <div class="axis soft">
        <span v-for="month in months" :key="month.left" :style="{ left: `${month.left}%` }">{{ month.label }}</span>
      </div>
    </div>
    <div class="legend small soft">
      <span class="d-inline-flex align-center ga-2"><span class="dot static" />{{ hasPartial ? 'Watched to the end' : 'Watched' }}, larger dots are longer plays</span>
      <span v-if="hasPartial" class="d-inline-flex align-center ga-2"><span class="dot static partial" />Partly watched</span>
      <span v-for="mark in visibleMarks" :key="mark.label" class="d-inline-flex align-center ga-2"><span class="mark static" />{{ mark.label }} {{ formatShortDate(mark.at) }}</span>
    </div>

    <ChartTip v-if="hovered" :x="hovered.x" :y="hovered.y">
      <strong>{{ formatDuration(hovered.dot.minutes) }}</strong>
      <div class="soft">{{ hovered.dot.user }} · {{ formatDate(hovered.dot.plays[0]!.at) }}</div>
      <div v-if="hovered.dot.plays[0]!.episode !== null" class="mt-1">{{ formatEpisodes(hovered.dot.plays) }}</div>
      <div v-if="!hovered.dot.completed" class="mt-1">Stopped at {{ Math.max(...hovered.dot.plays.map((play) => play.percent)) }}%</div>
    </ChartTip>
  </div>
</template>

<style scoped>
.row {
  align-items: center;
  display: grid;
  gap: 12px;
  grid-template-columns: 120px 1fr;
}

.track {
  border-bottom: 1px solid var(--grid);
  height: 34px;
  margin: 0 10px;
  position: relative;
}

.none {
  left: 0;
  position: absolute;
  top: 7px;
}

.hit {
  align-items: center;
  background: none;
  border: 0;
  display: flex;
  height: 28px;
  justify-content: center;
  margin-left: -14px;
  outline: none;
  position: absolute;
  top: 3px;
  width: 28px;
}

.dot {
  background: var(--mark);
  border-radius: 50%;
  box-shadow: 0 0 0 2px var(--panel);
  flex: none;
}

.dot.partial {
  background: var(--panel);
  border: 2px solid var(--mark);
}

.dot.static {
  height: 10px;
  width: 10px;
}

.hit:hover .dot,
.hit:focus-visible .dot {
  box-shadow: 0 0 0 2px var(--panel), 0 0 0 4px var(--ink-soft);
}

.mark {
  background: var(--ink-soft);
  height: 100%;
  position: absolute;
  width: 1px;
}

.mark.static {
  height: 14px;
  position: static;
}

.axis {
  font-size: 0.75rem;
  height: 20px;
  margin: 4px 10px 0;
  overflow: hidden;
  position: relative;
}

.axis span {
  position: absolute;
}

.legend {
  display: flex;
  flex-wrap: wrap;
  gap: 4px 18px;
  margin-top: 8px;
}
</style>
