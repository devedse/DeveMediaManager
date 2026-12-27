<script setup lang="ts">
import { mdiChevronRight, mdiDatabaseImportOutline, mdiServerNetworkOutline } from '@mdi/js'
import { computed, ref, shallowRef, watch } from 'vue'
import { useRouter } from 'vue-router'
import { api, type Activity, type LibraryItem } from '@/api'
import BarList from '@/charts/BarList.vue'
import PeopleHeatmap from '@/charts/PeopleHeatmap.vue'
import ActivityRow from '@/components/ActivityRow.vue'
import EmptyState from '@/components/EmptyState.vue'
import PageHeader from '@/components/PageHeader.vue'
import PlaceHolder from '@/components/PlaceHolder.vue'
import SyncStatus from '@/components/SyncStatus.vue'
import { dayNumber, formatDuration, formatNumber, formatSize, plural } from '@/format'
import { describeNeverWatched } from '@/library/history'
import { useLibrary } from '@/library/store'
import SpacePanel from '@/overview/SpacePanel.vue'
import { buildYear } from '@/library/viewing'
import ImportDialog from '@/services/ImportDialog.vue'
import { hasServices, isOn, loadServices, notifyError, services, sync, useRowCount } from '@/state'

const ACTIVITIES = 6
const router = useRouter()
const now = new Date()
const isImporting = ref(false)
const movies = useLibrary('Movie')
const series = useLibrary('Series')
const activity = shallowRef<Activity[] | null>(null)
const people = useRowCount('people', 6)

if (!services.value) loadServices().catch(notifyError)
watch(() => [sync.version, sync.busy], () => api.activity({}).then((page) => (activity.value = page.items.slice(0, ACTIVITIES)), notifyError), { immediate: true })

const kinds = computed(() => [
  { kind: 'Movie' as const, key: 'movies', title: 'Movies', store: movies },
  { kind: 'Series' as const, key: 'series', title: 'Series', store: series },
].filter((kind) => isOn(kind.key)))
const isLoaded = computed(() => kinds.value.every(({ store }) => store.library.value && store.year.value))
const isEmpty = computed(() => isLoaded.value && all.value.length === 0)
const itemsOf = (key: string) => kinds.value.find((kind) => kind.key === key)?.store.library.value?.items ?? []

const all = computed(() => kinds.value.flatMap(({ key }) => itemsOf(key)))
const year = computed(() => buildYear(kinds.value.flatMap(({ store }) => store.year.value ?? []), now))
watch(isLoaded, (loaded) => loaded && people.remember(year.value.people.length), { immediate: true })

const sizeOf = (items: LibraryItem[]) => items.reduce((sum, item) => sum + item.sizeBytes, 0)
const daysIdle = (item: LibraryItem) => (item.lastWatchedAt ? dayNumber(now) - dayNumber(item.lastWatchedAt) : Infinity)

const tiles = computed(() => {
  const never = all.value.filter((item) => !item.lastWatchedAt)
  const old = all.value.filter((item) => item.lastWatchedAt && daysIdle(item) > 365)
  return [
    { label: 'Library', value: formatSize(sizeOf(all.value)), note: kinds.value.map(({ key, title }) => `${formatNumber(itemsOf(key).length)} ${title.toLowerCase()}`).join(', ') },
    { label: 'Never watched', value: formatSize(sizeOf(never)), note: describeNeverWatched(never.length, kinds.value.map(({ store }) => store.library.value).filter((library) => library !== null)) },
    { label: 'Not watched for over a year', value: formatSize(sizeOf(old)), note: plural(old.length, 'title') },
    { label: 'Watched in the last year', value: formatDuration(year.value.people.reduce((sum, person) => sum + person.minutes, 0)), note: `by ${plural(year.value.people.length, 'person', 'people')}` },
  ]
})

const AGES = [
  { label: 'Last 3 months', to: 91 },
  { label: '3 – 6 months ago', to: 183 },
  { label: '6 – 12 months ago', to: 365 },
  { label: '1 – 2 years ago', to: 731 },
  { label: 'Over 2 years ago', to: Number.MAX_VALUE },
  { label: 'Never', to: Infinity },
]

/** The size of the titles by when they were last watched, from recent to never. */
function byLastWatched(items: LibraryItem[]) {
  const groups = AGES.map((): LibraryItem[] => [])
  for (const item of items) groups[AGES.findIndex((age) => daysIdle(item) <= age.to)]!.push(item)
  return AGES.map(({ label }, i) => ({ key: label, label, value: sizeOf(groups[i]!), text: formatSize(sizeOf(groups[i]!)), note: plural(groups[i]!.length, 'title') }))
}
</script>

<template>
  <div class="page">
    <PageHeader title="Overview" subtitle="Your library, disk space and watch history at a glance."><SyncStatus v-if="hasServices !== false" /></PageHeader>

    <EmptyState v-if="hasServices === false" :icon="mdiServerNetworkOutline" title="Connect your services" text="Start with Radarr and Sonarr for your library. Add Plex and Tautulli for watch history, and Seerr for requests.">
      <v-btn color="primary" size="large" to="/services">Go to Services</v-btn>
      <v-btn variant="tonal" size="large" :prepend-icon="mdiDatabaseImportOutline" @click="isImporting = true">Import from Maintainerr</v-btn>
    </EmptyState>
    <EmptyState v-else-if="isEmpty && !sync.busy" :icon="mdiServerNetworkOutline" title="Your library is empty" text="The connected services returned no titles. Check the last sync on the Activity page, or connect Radarr, Sonarr or Plex.">
      <v-btn color="primary" size="large" to="/services">Go to Services</v-btn>
    </EmptyState>

    <template v-else>
      <div class="tiles">
        <div v-for="(tile, i) in tiles" :key="i" class="panel">
          <div class="label soft">{{ tile.label }}</div>
          <div class="value"><template v-if="isLoaded">{{ tile.value }}</template><PlaceHolder v-else :width="120" /></div>
          <div class="small soft"><template v-if="isLoaded">{{ tile.note }}</template><PlaceHolder v-else :width="100" /></div>
        </div>
      </div>

      <SpacePanel :kinds="kinds" :is-loaded="isLoaded" />

      <div class="columns">
        <section v-for="{ key, title } in kinds" :key="key" class="panel">
          <div class="head">
            <h2>{{ title }} by last watched date</h2>
            <v-btn :append-icon="mdiChevronRight" variant="text" size="small" color="accent" @click="router.push(`/${key}`)">View</v-btn>
          </div>
          <BarList v-if="isLoaded" :bars="byLastWatched(itemsOf(key))" />
          <div v-else class="bars-loading"><PlaceHolder v-for="i in 6" :key="i" height="24px" /></div>
        </section>
      </div>

      <section class="panel">
        <div class="head"><h2>Watch activity in the last year</h2></div>
        <PlaceHolder v-if="!isLoaded" :height="people.expected * 26 + 58" />
        <p v-else-if="year.people.length === 0" class="soft">Nothing was watched in the last year. If this is wrong, check that Plex or Tautulli is connected.</p>
        <PeopleHeatmap v-else :weeks="year.weeks" :people="year.people" />
      </section>

      <section :key="`activity-${isLoaded}`" class="panel activity">
        <div class="head">
          <h2>Recent activity</h2>
          <v-btn :append-icon="mdiChevronRight" variant="text" size="small" color="accent" to="/activity">View all</v-btn>
        </div>
        <template v-if="activity && isLoaded"><ActivityRow v-for="entry in activity" :key="entry.id" :activity="entry" /></template>
        <PlaceHolder v-else :height="ACTIVITIES * 69" />
      </section>
    </template>

    <ImportDialog v-model="isImporting" />
  </div>
</template>

<style scoped>
.panel + .panel,
.columns,
section.panel {
  margin-top: 20px;
}

.tiles {
  display: grid;
  gap: 20px;
  grid-template-columns: repeat(auto-fit, minmax(min(100%, 210px), 1fr));
}

/* Two and two, where three and one would fit. */
@media (min-width: 540px) and (max-width: 1000px) {
  .tiles {
    grid-template-columns: repeat(2, 1fr);
  }
}

/* On a phone the four numbers are together on the screen. */
@media (max-width: 539px) {
  .tiles {
    gap: 12px;
    grid-template-columns: repeat(2, minmax(0, 1fr));
  }

  .tiles .panel {
    display: grid;
    grid-row: span 3;
    grid-template-rows: subgrid;
    padding: 14px;
    row-gap: 0;
  }

  .tiles .label {
    font-size: 0.8125rem;
  }

  .tiles .value {
    font-size: 1.625rem;
  }

  .tiles .small {
    min-height: 2lh;
  }
}

.tiles .panel,
.columns .panel {
  margin-top: 0;
}

.label {
  font-size: 0.9375rem;
}

.value {
  font-size: 2.125rem;
  font-weight: 700;
  letter-spacing: -0.025em;
  line-height: 1.35;
}

.columns {
  display: grid;
  gap: 20px;
  grid-template-columns: repeat(auto-fit, minmax(min(100%, 420px), 1fr));
}

.head {
  align-items: center;
  display: flex;
  justify-content: space-between;
  margin-bottom: 12px;
  min-height: 28px;
}

h2 {
  font-size: 1.0625rem;
  font-weight: 650;
}

.bars-loading {
  display: grid;
  gap: 26px;
  padding: 10px 0;
}

.activity {
  padding-bottom: 8px;
}
</style>
