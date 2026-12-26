<script setup lang="ts">
import { mdiChartTimelineVariant, mdiCogOutline, mdiConnection, mdiFilterVariant, mdiPowerStandby, mdiTable } from '@mdi/js'
import { computed, ref, shallowRef, watch } from 'vue'
import { useDisplay } from 'vuetify'
import { api, type Kind, type Library, type LibraryItem, type Play } from '@/api'
import EmptyState from '@/components/EmptyState.vue'
import PageHeader from '@/components/PageHeader.vue'
import SyncButton from '@/components/SyncButton.vue'
import { formatDate, formatNumber, formatSize } from '@/format'
import ColumnPicker from '@/library/ColumnPicker.vue'
import { defaultColumns } from '@/library/columns'
import FilterPanel from '@/library/FilterPanel.vue'
import { applyFilters, buildScales, countActive, noFilters } from '@/library/filters'
import LibraryTable from '@/library/LibraryTable.vue'
import TitleDrawer from '@/library/TitleDrawer.vue'
import ViewingPanel from '@/library/ViewingPanel.vue'
import { features, notifyError, setFeature, sync, usePreference } from '@/state'

const props = defineProps<{ kind: Kind }>()

const { lgAndUp } = useDisplay()
const feature = props.kind === 'Movie' ? 'movies' : 'series'
const name = props.kind === 'Movie' ? 'Movies' : 'Series'
const now = new Date()

const library = shallowRef<Library | null>(null)
const year = shallowRef<Play[]>([])
const filters = ref(noFilters())
const columns = usePreference<string[]>(`columns.${feature}`, defaultColumns(props.kind))
const view = usePreference<'table' | 'viewing'>(`view.${feature}`, 'table')
const opened = shallowRef<LibraryItem | null>(null)
const areFiltersOpen = ref(false)
const isSwitching = ref(false)

const items = computed(() => library.value?.items ?? [])
const totalSize = computed(() => items.value.reduce((sum, item) => sum + item.sizeBytes, 0))
const scales = computed(() => buildScales(items.value, now))
const result = computed(() => applyFilters(items.value, filters.value, scales.value))
const activeFilters = computed(() => countActive(filters.value))
const plays = computed(() => {
  if (activeFilters.value === 0) return year.value
  const ids = new Set(result.value.items.map((item) => item.id))
  return year.value.filter((play) => play.itemId !== null && ids.has(play.itemId))
})

async function load() {
  try {
    ;[library.value, year.value] = await Promise.all([api.library(props.kind), api.lastYear(props.kind)])
  } catch (error) {
    notifyError(error)
  }
}

async function toggle(enabled: boolean) {
  isSwitching.value = true
  try {
    await setFeature(feature, enabled)
  } catch (error) {
    notifyError(error)
  } finally {
    isSwitching.value = false
  }
}

watch(() => [features[feature], sync.syncedAt], () => features[feature] && load(), { immediate: true })
</script>

<template>
  <div class="page">
    <PageHeader :title="name" :subtitle="library?.historyStartsAt ? `Watch history since ${formatDate(library.historyStartsAt)}` : undefined">
      <template v-if="features[feature]">
        <SyncButton />
        <v-menu :close-on-content-click="false" location="bottom end">
          <template #activator="{ props: activator }"><v-btn v-bind="activator" :icon="mdiCogOutline" variant="tonal" size="small" :aria-label="`${name} settings`" /></template>
          <v-card width="320" class="pa-5">
            <v-switch :model-value="true" :label="`Use ${name}`" :loading="isSwitching" @update:model-value="toggle(false)" />
            <p class="small soft mt-2">When this is off, {{ name.toLowerCase() }} are no longer synced. What is stored stays, and nothing is deleted.</p>
          </v-card>
        </v-menu>
      </template>
    </PageHeader>

    <section v-if="!features[feature]" class="panel">
      <EmptyState :icon="mdiPowerStandby" :title="`${name} is turned off`" :text="`Turn it on to see how much space your ${name.toLowerCase()} take, who requested them, and who watched them when.`">
        <v-btn color="primary" size="large" :loading="isSwitching" @click="toggle(true)">Turn on {{ name }}</v-btn>
      </EmptyState>
    </section>

    <section v-else-if="library && items.length === 0" class="panel">
      <EmptyState :icon="mdiConnection" :title="sync.busy ? 'Syncing' : `No ${name.toLowerCase()} yet`" :text="sync.busy ? 'Your library shows up here in a moment.' : `Connect ${kind === 'Movie' ? 'Radarr' : 'Sonarr'} to see your ${name.toLowerCase()} here.`">
        <v-progress-circular v-if="sync.busy" indeterminate color="primary" />
        <v-btn v-else color="primary" size="large" to="/services">Go to Services</v-btn>
      </EmptyState>
    </section>

    <div v-else-if="library" class="layout">
      <aside v-if="lgAndUp" class="panel side"><FilterPanel v-model="filters" :kind="kind" :items="items" :scales="scales" :histograms="result.histograms" /></aside>
      <div class="content">
        <div class="d-flex align-end flex-wrap ga-3 mb-4">
          <div class="summary">
            <div class="total">{{ formatSize(result.sizeBytes) }} <span class="soft">{{ activeFilters ? `of ${formatSize(totalSize)}` : '' }}</span></div>
            <div class="small soft num">{{ activeFilters ? `${formatNumber(result.items.length)} of ${formatNumber(items.length)}` : formatNumber(items.length) }} {{ name.toLowerCase() }}</div>
            <div class="share" aria-hidden="true"><span :style="{ width: `${(result.sizeBytes / Math.max(1, totalSize)) * 100}%` }" /></div>
          </div>
          <v-btn v-if="!lgAndUp" :prepend-icon="mdiFilterVariant" variant="tonal" @click="areFiltersOpen = !areFiltersOpen">Filters{{ activeFilters ? ` (${activeFilters})` : '' }}</v-btn>
          <ColumnPicker v-if="view === 'table'" v-model="columns" :kind="kind" />
          <v-btn-toggle v-model="view" mandatory class="view-toggle" rounded="lg" color="primary" variant="tonal">
            <v-btn value="table" :prepend-icon="mdiTable">Titles</v-btn>
            <v-btn value="viewing" :prepend-icon="mdiChartTimelineVariant">Last year</v-btn>
          </v-btn-toggle>
        </div>
        <section v-if="!lgAndUp && areFiltersOpen" class="panel mb-4"><FilterPanel v-model="filters" :kind="kind" :items="items" :scales="scales" :histograms="result.histograms" /></section>
        <section v-if="view === 'table'" class="panel table-panel"><LibraryTable :kind="kind" :items="result.items" :columns="columns" @open="opened = $event" /></section>
        <ViewingPanel v-else :plays="plays" :now="now" @open="(id) => (opened = items.find((item) => item.id === id) ?? null)" />
      </div>
    </div>
    <v-progress-linear v-else indeterminate color="primary" rounded />

    <TitleDrawer v-model="opened" :kind="kind" />
  </div>
</template>

<style scoped>
.layout {
  display: grid;
  gap: 20px;
}

.content {
  min-width: 0;
}

.summary {
  flex: 1 1 260px;
}

.total {
  font-size: 1.75rem;
  font-weight: 650;
  letter-spacing: -0.02em;
  line-height: 1.2;
}

.total .soft {
  font-size: 1rem;
  font-weight: 400;
  letter-spacing: 0;
}

.view-toggle {
  height: 36px !important;
}

.share {
  background: #1d3553;
  border-radius: 3px;
  height: 6px;
  margin-top: 8px;
  max-width: 360px;
  overflow: hidden;
}

.share span {
  background: var(--mark);
  border-radius: 3px;
  display: block;
  height: 100%;
  transition: width 0.25s ease;
}

.table-panel {
  height: calc(100dvh - 210px);
  min-height: 420px;
  overflow: hidden;
  padding: 0;
}

.table-panel > * {
  height: 100%;
}

@media (min-width: 1145px) {
  .layout {
    grid-template-columns: 280px minmax(0, 1fr);
  }

  .side {
    align-self: start;
    max-height: calc(100dvh - 48px);
    overflow-y: auto;
    position: sticky;
    top: 24px;
  }
}
</style>
