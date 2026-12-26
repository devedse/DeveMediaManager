<script setup lang="ts">
import { mdiClose, mdiEyeOffOutline } from '@mdi/js'
import { computed, ref, watch } from 'vue'
import type { Play } from '@/api'
import PeopleHeatmap from '@/charts/PeopleHeatmap.vue'
import EmptyState from '@/components/EmptyState.vue'
import { formatDate, formatDuration, plural } from '@/format'
import { buildYear, groupByTitle } from './viewing'

/** The last year: who watched when, and below it what. */
const props = defineProps<{ plays: Play[]; now: Date }>()
defineEmits<{ open: [itemId: number] }>()

const ROWS = 100
const year = computed(() => buildYear(props.plays, props.now))
const selected = ref<{ user: string; week: number } | null>(null)
watch(year, () => (selected.value = null))

const shown = computed(() => {
  if (!selected.value) return year.value.people.flatMap((person) => person.weeks.flatMap((week) => week.plays))
  return year.value.people.find((person) => person.user === selected.value!.user)?.weeks[selected.value.week]?.plays ?? []
})
const titles = computed(() => groupByTitle(shown.value))
const longest = computed(() => titles.value[0]?.minutes ?? 1)
const hasEpisodes = computed(() => titles.value.some((title) => title.episodeCount > 0))
const heading = computed(() => (selected.value ? `${selected.value.user}, ${year.value.weeks[selected.value.week]!.label}` : 'Most watched in the last year'))
</script>

<template>
  <EmptyState v-if="year.people.length === 0" :icon="mdiEyeOffOutline" title="Nothing watched" text="Nobody watched any of these titles in the last year." />
  <template v-else>
    <section class="panel">
      <div class="panel-title mb-1">Who watched when</div>
      <p class="small soft mb-3">Every square is a week. Choose one to see what was watched.</p>
      <PeopleHeatmap v-model="selected" is-selectable :weeks="year.weeks" :people="year.people" />
    </section>

    <section class="panel mt-4">
      <div class="d-flex align-center ga-2 mb-2">
        <span class="panel-title">{{ heading }}</span>
        <v-btn v-if="selected" :prepend-icon="mdiClose" size="small" variant="tonal" @click="selected = null">Show the whole year</v-btn>
        <span class="small soft ml-auto">{{ plural(titles.length, 'title') }}</span>
      </div>
      <div class="scroller">
        <table>
          <thead>
            <tr><th>Title</th><th class="bar-column">Watched</th><th v-if="hasEpisodes" class="text-end">Episodes</th><th>By</th><th>Last time</th></tr>
          </thead>
          <tbody>
            <tr v-for="title in titles.slice(0, ROWS)" :key="title.key">
              <td>
                <button v-if="title.itemId !== null" type="button" class="link" @click="$emit('open', title.itemId)">{{ title.title }}</button>
                <template v-else>{{ title.title }} <span class="small soft">no longer in the library</span></template>
              </td>
              <td class="bar-column">
                <span class="d-flex align-center ga-2"><span class="bar" :style="{ width: `${(title.minutes / longest) * 90}px` }" /><span class="num">{{ formatDuration(title.minutes) }}</span></span>
              </td>
              <td v-if="hasEpisodes" class="text-end num" :title="title.episodes">{{ selected && title.episodes.length < 40 ? title.episodes : title.episodeCount || '–' }}</td>
              <td>{{ title.users.join(', ') }}</td>
              <td class="text-no-wrap">{{ formatDate(title.last) }}</td>
            </tr>
          </tbody>
        </table>
      </div>
      <p v-if="titles.length > ROWS" class="small soft mt-3">The first {{ ROWS }} are shown. Use the filters to find another title.</p>
    </section>
  </template>
</template>

<style scoped>
.scroller {
  overflow-x: auto;
}

table {
  border-collapse: collapse;
  font-size: 0.875rem;
  width: 100%;
}

th {
  color: var(--ink-soft);
  font-size: 0.8125rem;
  font-weight: 500;
}

th:not(.text-end) {
  text-align: start;
}

th,
td {
  border-bottom: 1px solid var(--line);
  padding: 9px 12px 9px 0;
}

.bar-column {
  width: 170px;
}

.bar {
  background: var(--mark);
  border-radius: 0 4px 4px 0;
  height: 8px;
  min-width: 3px;
}

.link {
  font-weight: 600;
  text-align: start;
}

.link:hover,
.link:focus-visible {
  text-decoration: underline;
  text-underline-offset: 3px;
}
</style>
