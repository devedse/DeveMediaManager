<script setup lang="ts">
import { computed, nextTick, onMounted, ref, useTemplateRef } from 'vue'
import ScrollBars from '@/components/ScrollBars.vue'
import { formatDuration, plural } from '@/format'
import { groupByTitle, heatLevel, type PersonYear, type Week } from '@/library/viewing'
import ChartTip from './ChartTip.vue'

/** Who watched how much in which week. */
const props = defineProps<{ weeks: Week[]; people: PersonYear[]; isSelectable?: boolean }>()
const selected = defineModel<{ user: string; week: number } | null>({ default: null })

const hovered = ref<{ row: number; week: number; x: number; y: number } | null>(null)
const focus = ref({ row: 0, week: props.weeks.length - 1 })
const grid = ref<HTMLElement>()
const scroller = useTemplateRef<HTMLElement>('scroller')
/** On a phone the last months are in sight first. */
onMounted(() => (scroller.value!.scrollLeft = scroller.value!.scrollWidth))

const tip = computed(() => {
  if (!hovered.value) return null
  const person = props.people[hovered.value.row]
  const cell = person?.weeks[hovered.value.week]
  if (!person || !cell) return null
  const titles = groupByTitle(cell.plays)
  return { user: person.user, week: props.weeks[hovered.value.week]!.label, minutes: cell.minutes, titles: titles.slice(0, 5), more: titles.length - 5 }
})

function show(event: Event, row: number, week: number) {
  const box = (event.currentTarget as HTMLElement).getBoundingClientRect()
  hovered.value = { row, week, x: box.left + box.width / 2, y: box.top + box.height / 2 }
}

function toggle(user: string, week: number) {
  if (!props.isSelectable) return
  selected.value = selected.value?.user === user && selected.value.week === week ? null : { user, week }
}

async function move(event: KeyboardEvent) {
  const steps: Record<string, [number, number]> = { ArrowLeft: [0, -1], ArrowRight: [0, 1], ArrowUp: [-1, 0], ArrowDown: [1, 0] }
  const step = steps[event.key]
  if (!step) return
  event.preventDefault()
  focus.value = {
    row: Math.min(props.people.length - 1, Math.max(0, focus.value.row + step[0])),
    week: Math.min(props.weeks.length - 1, Math.max(0, focus.value.week + step[1])),
  }
  await nextTick()
  grid.value?.querySelector<HTMLElement>('[tabindex="0"]')?.focus()
}
</script>

<template>
  <div>
    <div class="scroller-box">
      <div ref="scroller" class="scroller">
        <div ref="grid" class="heatmap" role="grid" aria-label="Hours watched per person per week" @keydown="move" @mouseleave="hovered = null">
          <div class="row" aria-hidden="true">
            <span class="name" />
            <div class="cells months">
              <span v-for="(week, i) in weeks" :key="i"><span v-if="week.month">{{ week.month }}</span></span>
            </div>
            <span class="total" />
          </div>
          <div v-for="(person, row) in people" :key="person.user" class="row" role="row">
            <span class="name truncate" role="rowheader" :title="person.user">{{ person.user }}</span>
            <div class="cells">
              <button
                v-for="(cell, week) in person.weeks"
                :key="week"
                type="button"
                role="gridcell"
                class="cell"
                :class="{ selectable: isSelectable && cell.plays.length > 0, selected: selected?.user === person.user && selected.week === week }"
                :style="{ '--shade': `var(--heat-${heatLevel(cell.minutes)})` }"
                :tabindex="focus.row === row && focus.week === week ? 0 : -1"
                :aria-label="`${person.user}, ${weeks[week]!.label}: ${cell.minutes ? formatDuration(cell.minutes) : 'nothing'}`"
                @mouseenter="show($event, row, week)"
                @focus="((focus = { row, week }), show($event, row, week))"
                @blur="hovered = null"
                @click="cell.plays.length && toggle(person.user, week)"
              />
            </div>
            <span class="total num">{{ formatDuration(person.minutes) }}</span>
          </div>
        </div>
      </div>
      <ScrollBars />
    </div>
    <div class="legend small soft">
      <span>Hours per week</span>
      <span v-for="(label, level) in ['0', '< 1', '1–3', '3–6', '6–10', '> 10']" :key="level" class="d-inline-flex align-center ga-1">
        <span class="swatch" :style="{ background: `var(--heat-${level})` }" />{{ label }}
      </span>
    </div>

    <ChartTip v-if="hovered && tip" :x="hovered.x" :y="hovered.y">
      <strong>{{ tip.minutes ? formatDuration(tip.minutes) : 'Nothing watched' }}</strong>
      <div class="soft">{{ tip.user }} · {{ tip.week }}</div>
      <div v-for="title in tip.titles" :key="title.key" class="mt-1">
        {{ title.title }} <span class="soft">{{ title.episodeCount > 6 ? plural(title.episodeCount, 'episode') : title.episodes }}</span>
      </div>
      <div v-if="tip.more > 0" class="soft mt-1">and {{ plural(tip.more, 'more title') }}</div>
    </ChartTip>
  </div>
</template>

<style scoped>
.scroller {
  padding: 3px 0 14px;
}

.heatmap {
  min-width: 590px;
}

.row {
  align-items: center;
  display: grid;
  gap: 10px;
  grid-template-columns: clamp(76px, 16%, 140px) minmax(0, 1fr) 50px;
}

.name {
  align-self: stretch;
  background: var(--panel);
  font-size: 0.8125rem;
  left: 0;
  line-height: 26px;
  position: sticky;
  z-index: 1;
}

.total {
  color: var(--ink-soft);
  font-size: 0.8125rem;
  text-align: end;
}

.cells {
  display: grid;
  grid-template-columns: repeat(53, minmax(0, 1fr));
}

.months {
  color: var(--ink-soft);
  font-size: 0.75rem;
  height: 20px;
}

.months > span {
  white-space: nowrap;
  width: 0;
}

.cell {
  background: none;
  cursor: default;
  height: 26px;
  outline: none;
  padding: 1px;
}

.cell.selectable {
  cursor: pointer;
}

.cell::before {
  background: var(--shade);
  border-radius: 4px;
  content: '';
  display: block;
  height: 100%;
}

.cell:hover::before,
.cell:focus-visible::before {
  outline: 2px solid var(--ink-soft);
}

.cell.selected::before {
  outline: 2px solid var(--ink);
}

.legend {
  align-items: center;
  display: flex;
  flex-wrap: wrap;
  gap: 6px 14px;
}

.swatch {
  border-radius: 3px;
  height: 12px;
  width: 12px;
}
</style>
