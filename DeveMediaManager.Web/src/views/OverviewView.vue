<script setup lang="ts">
import { mdiConnection } from '@mdi/js'
import { computed, shallowRef, watch } from 'vue'
import { useRouter } from 'vue-router'
import { api, type Activity, type Library, type LibraryItem, type Play } from '@/api'
import ActivityRow from '@/components/ActivityRow.vue'
import EmptyState from '@/components/EmptyState.vue'
import PageHeader from '@/components/PageHeader.vue'
import SyncButton from '@/components/SyncButton.vue'
import BarList from '@/charts/BarList.vue'
import PeopleHeatmap from '@/charts/PeopleHeatmap.vue'
import { dayNumber, formatDuration, formatNumber, formatSize, plural } from '@/format'
import { buildYear } from '@/library/viewing'
import { features, notifyError, sync } from '@/state'

const router = useRouter()
const now = new Date()
const movies = shallowRef<Library | null>(null)
const series = shallowRef<Library | null>(null)
const plays = shallowRef<Play[]>([])
const activity = shallowRef<Activity[]>([])
const hasServices = shallowRef<boolean | null>(null)

async function load() {
  try {
    const [services, recent] = await Promise.all([api.services(), api.activity({})])
    hasServices.value = services.connections.length > 0
    activity.value = recent.items.slice(0, 6)
    const none = Promise.resolve(null)
    const loaded = await Promise.all([
      features.movies ? api.library('Movie') : none,
      features.series ? api.library('Series') : none,
      features.movies ? api.lastYear('Movie') : none,
      features.series ? api.lastYear('Series') : none,
    ])
    movies.value = loaded[0]
    series.value = loaded[1]
    plays.value = [...(loaded[2] ?? []), ...(loaded[3] ?? [])]
  } catch (error) {
    notifyError(error)
  }
}

watch(() => [sync.syncedAt, sync.busy], load, { immediate: true })

const sizeOf = (items: LibraryItem[]) => items.reduce((sum, item) => sum + item.sizeBytes, 0)
const daysIdle = (item: LibraryItem) => (item.lastWatchedAt ? dayNumber(now) - dayNumber(item.lastWatchedAt) : Infinity)
const all = computed(() => [...(movies.value?.items ?? []), ...(series.value?.items ?? [])])
const year = computed(() => buildYear(plays.value, now))

const tiles = computed(() => {
  const never = all.value.filter((item) => !item.lastWatchedAt)
  const old = all.value.filter((item) => item.lastWatchedAt && daysIdle(item) >= 365)
  return [
    { label: 'Library', value: formatSize(sizeOf(all.value)), note: `${formatNumber(movies.value?.items.length ?? 0)} movies, ${formatNumber(series.value?.items.length ?? 0)} series` },
    { label: 'Never watched', value: formatSize(sizeOf(never)), note: plural(never.length, 'title') },
    { label: 'Not watched for over a year', value: formatSize(sizeOf(old)), note: plural(old.length, 'title') },
    { label: 'Watched in the last year', value: formatDuration(year.value.people.reduce((sum, person) => sum + person.minutes, 0)), note: `by ${plural(year.value.people.length, 'person', 'people')}` },
  ]
})

const AGES = [
  { label: 'Last 3 months', from: 0, to: 91 },
  { label: '3 – 6 months ago', from: 91, to: 183 },
  { label: '6 – 12 months ago', from: 183, to: 365 },
  { label: '1 – 2 years ago', from: 365, to: 730 },
  { label: 'Over 2 years ago', from: 730, to: Infinity },
]

function byLastWatched(items: LibraryItem[]) {
  const never = items.filter((item) => !item.lastWatchedAt)
  const groups = [...AGES.map((age) => ({ label: age.label, items: items.filter((item) => daysIdle(item) >= age.from && daysIdle(item) < age.to && item.lastWatchedAt) })), { label: 'Never', items: never }]
  return groups.map((group) => ({ key: group.label, label: group.label, value: sizeOf(group.items), text: formatSize(sizeOf(group.items)), note: plural(group.items.length, 'title') }))
}

const spaces = computed(() =>
  [
    { title: 'Movies', to: '/movies', items: movies.value?.items ?? [] },
    { title: 'Series', to: '/series', items: series.value?.items ?? [] },
  ]
    .filter((space) => space.items.length > 0)
    .map((space) => ({ ...space, bars: byLastWatched(space.items) })),
)
</script>

<template>
  <div class="page">
    <PageHeader title="Overview"><SyncButton v-if="hasServices" /></PageHeader>

    <section v-if="hasServices === false" class="panel">
      <EmptyState :icon="mdiConnection" title="Connect your services" text="Start with Radarr and Sonarr for your library. Add Plex and Tautulli to see who watched what, and Seerr to see who requested it.">
        <v-btn color="primary" size="large" to="/services">Go to Services</v-btn>
      </EmptyState>
    </section>

    <template v-else-if="all.length > 0">
      <div class="tiles">
        <div v-for="tile in tiles" :key="tile.label" class="panel">
          <div class="small soft">{{ tile.label }}</div>
          <div class="value">{{ tile.value }}</div>
          <div class="small soft">{{ tile.note }}</div>
        </div>
      </div>

      <div class="columns mt-4">
        <section v-for="space in spaces" :key="space.title" class="panel">
          <div class="d-flex align-center mb-3">
            <span class="panel-title flex-grow-1">{{ space.title }}: space by when they were last watched</span>
            <v-btn variant="text" size="small" color="primary" @click="router.push(space.to)">View</v-btn>
          </div>
          <BarList :bars="space.bars" />
        </section>
      </div>

      <section v-if="year.people.length > 0" class="panel mt-4">
        <div class="panel-title mb-3">Who watched when, in the last year</div>
        <PeopleHeatmap :weeks="year.weeks" :people="year.people" />
      </section>
    </template>

    <section v-if="activity.length > 0" class="panel mt-4">
      <div class="d-flex align-center mb-1">
        <span class="panel-title flex-grow-1">Recent activity</span>
        <v-btn variant="text" size="small" color="primary" to="/activity">View all</v-btn>
      </div>
      <ActivityRow v-for="entry in activity" :key="entry.id" :activity="entry" />
    </section>
  </div>
</template>

<style scoped>
.tiles {
  display: grid;
  gap: 16px;
  grid-template-columns: repeat(auto-fit, minmax(158px, 1fr));
}

.value {
  font-size: 1.9rem;
  font-weight: 650;
  letter-spacing: -0.02em;
  line-height: 1.35;
}

.columns {
  display: grid;
  gap: 16px;
  grid-template-columns: repeat(auto-fit, minmax(min(100%, 420px), 1fr));
}
</style>
