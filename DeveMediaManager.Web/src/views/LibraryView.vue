<script setup lang="ts">
import { mdiChartTimelineVariant, mdiFilterVariant, mdiServerNetworkOutline, mdiTable } from '@mdi/js'
import { computed, ref, shallowRef, watch } from 'vue'
import { useDisplay } from 'vuetify'
import type { Kind, LibraryItem } from '@/api'
import EmptyState from '@/components/EmptyState.vue'
import FeatureOff from '@/components/FeatureOff.vue'
import FeatureSettings from '@/components/FeatureSettings.vue'
import PageHeader from '@/components/PageHeader.vue'
import PlaceHolder from '@/components/PlaceHolder.vue'
import SyncStatus from '@/components/SyncStatus.vue'
import { formatNumber, formatSize } from '@/format'
import ColumnPicker from '@/library/ColumnPicker.vue'
import { defaultColumns } from '@/library/columns'
import FilterPanel from '@/library/FilterPanel.vue'
import { applyFilters, countActive, prepare, readFilters } from '@/library/filters'
import LibraryTable from '@/library/LibraryTable.vue'
import { featureOf, useLibrary } from '@/library/store'
import TitleDrawer from '@/library/TitleDrawer.vue'
import ViewingPanel from '@/library/ViewingPanel.vue'
import { features, isOn, sync, usePreference } from '@/state'

const props = defineProps<{ kind: Kind }>()

const { lgAndUp } = useDisplay()
const feature = featureOf(props.kind)
const { name } = features[feature]!
const plural = name.toLowerCase()
const now = new Date()

const { library, year } = useLibrary(props.kind)
const stored = usePreference<unknown>(`filters.${feature}`, null)
const filters = computed({ get: () => readFilters(stored.value, props.kind), set: (value) => (stored.value = value) })
const columns = usePreference<string[]>(`columns.${feature}`, defaultColumns(props.kind))
const view = usePreference<'table' | 'viewing'>(`view.${feature}`, 'table')
const opened = shallowRef<LibraryItem | null>(null)
const areFiltersOpen = ref(false)

const items = computed(() => library.value?.items ?? [])
const totalSize = computed(() => items.value.reduce((sum, item) => sum + item.sizeBytes, 0))
const prepared = computed(() => prepare(props.kind, items.value, now))
const result = computed(() => applyFilters(prepared.value, filters.value))
const activeFilters = computed(() => countActive(filters.value))
const plays = computed(() => {
  if (activeFilters.value === 0) return year.value ?? []
  const ids = new Set(result.value.items.map((item) => item.id))
  return year.value?.filter((play) => play.itemId !== null && ids.has(play.itemId)) ?? []
})

// After a sync the same title is a new object.
watch(items, (list) => opened.value && (opened.value = list.find((item) => item.id === opened.value!.id) ?? null))
</script>

<template>
  <div class="page" :class="{ full: isOn(feature) }">
    <PageHeader :title="name" subtitle="What you have, who asked for it and who watched it.">
      <template v-if="isOn(feature)">
        <SyncStatus />
        <FeatureSettings :feature="feature" :off-text="`When this is off, ${plural} are no longer synced. What is stored stays, and nothing is deleted.`" />
      </template>
    </PageHeader>

    <FeatureOff v-if="!isOn(feature)" :feature="feature" :text="`Turn it on to see how much space your ${plural} take, who asked for them, and who watched them when.`" />
    <EmptyState v-else-if="library && items.length === 0" :icon="mdiServerNetworkOutline" :title="sync.busy ? 'Syncing' : `No ${plural} yet`" :text="sync.busy ? 'Your library shows up here in a moment.' : `Connect ${kind === 'Movie' ? 'Radarr' : 'Sonarr'} or Plex to see your ${plural} here.`">
      <v-progress-circular v-if="sync.busy" indeterminate color="accent" />
      <v-btn v-else color="primary" size="large" to="/services">Go to Services</v-btn>
    </EmptyState>

    <div v-else class="layout">
      <aside v-if="lgAndUp" class="panel side">
        <FilterPanel v-if="library" v-model="filters" :prepared="prepared" :histograms="result.histograms" />
        <div v-else class="side-loading">
          <PlaceHolder :width="70" height="28px" />
          <PlaceHolder height="40px" />
          <PlaceHolder v-for="i in 4" :key="i" height="84px" />
          <PlaceHolder v-for="i in 4" :key="i" height="66px" />
        </div>
      </aside>
      <div class="content">
        <div class="toolbar">
          <div class="summary">
            <div class="total">
              <template v-if="library">{{ formatSize(result.sizeBytes) }} <span v-if="activeFilters" class="soft">of {{ formatSize(totalSize) }}</span></template>
              <PlaceHolder v-else :width="130" />
            </div>
            <div class="small soft num">
              <template v-if="library">{{ activeFilters ? `${formatNumber(result.items.length)} of ${formatNumber(items.length)}` : formatNumber(items.length) }} {{ plural }}</template>
              <PlaceHolder v-else :width="90" />
            </div>
            <div class="share" aria-hidden="true"><span :style="{ width: library ? `${(result.sizeBytes / Math.max(1, totalSize)) * 100}%` : 0 }" /></div>
          </div>
          <v-btn v-if="!lgAndUp" :prepend-icon="mdiFilterVariant" variant="tonal" height="40" :disabled="!library" @click="areFiltersOpen = !areFiltersOpen">Filters{{ activeFilters ? ` (${activeFilters})` : '' }}</v-btn>
          <ColumnPicker v-model="columns" :kind="kind" :disabled="view !== 'table'" />
          <v-btn-toggle v-model="view" mandatory variant="tonal" rounded="lg" class="view-toggle" aria-label="View">
            <v-btn value="table" :prepend-icon="mdiTable">Titles</v-btn>
            <v-btn value="viewing" :prepend-icon="mdiChartTimelineVariant">Last year</v-btn>
          </v-btn-toggle>
        </div>
        <section v-if="!lgAndUp && areFiltersOpen && library" class="panel"><FilterPanel v-model="filters" :prepared="prepared" :histograms="result.histograms" /></section>
        <section v-if="view === 'table'" class="panel table-panel">
          <LibraryTable v-if="library" :kind="kind" :items="result.items" :columns="columns" :history-starts-at="library.historyStartsAt" @open="opened = $event" />
          <div v-else>
            <div class="row-loading head-loading"><PlaceHolder width="100%" /></div>
            <div v-for="i in 9" :key="i" class="row-loading"><PlaceHolder :width="44" :height="66" /><span><PlaceHolder :width="160" /><br /><PlaceHolder :width="50" /></span></div>
          </div>
        </section>
        <div v-else class="viewing">
          <ViewingPanel v-if="library && year" :plays="plays" :now="now" :history-starts-at="library.historyStartsAt" @open="(id) => (opened = items.find((item) => item.id === id) ?? null)" />
          <section v-else class="panel"><PlaceHolder height="280px" /></section>
        </div>
      </div>
    </div>

    <TitleDrawer v-model="opened" :kind="kind" :minimum-percent="library?.minimumPercent ?? 0" />
  </div>
</template>

<style scoped>
.page {
  max-width: 2400px;
}

.layout {
  display: grid;
  gap: 22px;
}

.content {
  display: flex;
  flex-direction: column;
  gap: 16px;
  min-width: 0;
}

.toolbar {
  align-items: end;
  display: flex;
  flex-wrap: wrap;
  gap: 12px;
}

.summary {
  flex: 1 1 260px;
}

.total {
  font-size: 1.875rem;
  font-weight: 700;
  letter-spacing: -0.02em;
  line-height: 1.2;
}

.total .soft {
  font-size: 1.0625rem;
  font-weight: 400;
  letter-spacing: 0;
}

.share {
  background: var(--mark-track);
  border-radius: 3px;
  height: 6px;
  margin-top: 8px;
  max-width: 380px;
  overflow: hidden;
}

.share span {
  background: var(--mark);
  border-radius: 3px;
  display: block;
  height: 100%;
  transition: width 0.25s ease;
}

.view-toggle {
  height: 40px !important;
}

.table-panel {
  height: calc(100dvh - 140px);
  overflow: hidden;
  padding: 0;
}

.table-panel > * {
  height: 100%;
}

.side-loading {
  display: grid;
  gap: 18px;
}

.row-loading {
  align-items: center;
  border-bottom: 1px solid var(--line);
  display: flex;
  gap: 14px;
  height: 84px;
  padding: 0 16px;
}

.head-loading {
  height: 56px;
}

/* On a large screen the page is as high as the window, and the filters and the titles each scroll by themselves. */
@media (min-width: 1145px) {
  .full {
    display: flex;
    flex-direction: column;
    height: 100dvh;
    min-height: 640px;
    padding-bottom: 24px;
  }

  .full .layout {
    flex: 1 1 0;
    grid-template-columns: 288px minmax(0, 1fr);
    min-height: 0;
  }

  .side {
    overflow-y: auto;
    scrollbar-gutter: stable;
    scrollbar-width: thin;
  }

  .content {
    min-height: 0;
  }

  .table-panel {
    flex: 1 1 0;
    height: auto;
    min-height: 0;
  }

  .viewing {
    flex: 1 1 0;
    margin-right: -14px;
    min-height: 0;
    overflow-y: scroll;
    padding-right: 6px;
    scrollbar-width: thin;
  }
}
</style>
