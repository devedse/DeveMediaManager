<script setup lang="ts">
import { mdiAlertCircle, mdiCheckCircle, mdiMagnify, mdiRefresh, mdiServerNetworkOutline } from '@mdi/js'
import { computed, onBeforeUnmount, ref, shallowRef, useTemplateRef, watch } from 'vue'
import { api, type Download, type Downloads, type DownloadState } from '@/api'
import BarList from '@/charts/BarList.vue'
import { rowsStyle, useColumns } from '@/columns'
import EmptyState from '@/components/EmptyState.vue'
import FeatureOff from '@/components/FeatureOff.vue'
import FeatureSettings from '@/components/FeatureSettings.vue'
import PageHeader from '@/components/PageHeader.vue'
import PlaceHolder from '@/components/PlaceHolder.vue'
import ScrollBars from '@/components/ScrollBars.vue'
import ServiceLogo from '@/components/ServiceLogo.vue'
import SidePanel from '@/components/SidePanel.vue'
import SortMenu from '@/components/SortMenu.vue'
import { stateIcon, stateText } from '@/downloads/states'
import { formatAgo, formatDate, formatDays, formatSize, formatTime, plural } from '@/format'
import { distinct } from '@/library/filters'
import '@/list.css'
import { isOn, notifyError, usePreference, useRowCount } from '@/state'
import { useWidth } from '@/width'

/** What the download clients have right now. It only looks: nothing is started, stopped or removed here. */
const data = shallowRef<Downloads | null>(null)
const isLoading = ref(false)
const search = ref('')
const states = usePreference<DownloadState[]>('downloads.states', [])
const source = ref<string | null>(null)
const clients = useRowCount('downloads.clients', 1)
const NO_SOURCE = 'Usenet'
let timer = 0
let isActive = true

async function load() {
  clearTimeout(timer)
  isLoading.value = true
  try {
    data.value = await api.downloads()
    clients.remember(data.value.clients.length)
  } catch (error) {
    notifyError(error)
  } finally {
    isLoading.value = false
    if (isActive) timer = window.setTimeout(load, 30_000)
  }
}

const sourceOf = (download: Download) => download.source ?? NO_SOURCE
const sizeOf = (list: Download[]) => list.reduce((sum, download) => sum + download.sizeBytes, 0)
const all = computed(() => data.value?.downloads ?? [])
const bySource = computed(() =>
  distinct(all.value.map(sourceOf))
    .map((name) => ({ name, list: all.value.filter((download) => sourceOf(download) === name) }))
    .map(({ name, list }) => ({ key: name, label: name, value: sizeOf(list), text: formatSize(sizeOf(list)), note: plural(list.length, 'download'), isLink: true, isMuted: source.value !== null && source.value !== name }))
    .sort((a, b) => b.value - a.value),
)
const stateOptions = computed(() => distinct(all.value.map((download) => download.state)).map((value) => ({ value, title: stateText[value as DownloadState] })))
const shown = computed(() => {
  const words = search.value.toLowerCase().split(' ').filter(Boolean)
  return all.value.filter((download) => (source.value === null || sourceOf(download) === source.value) && (states.value.length === 0 || states.value.includes(download.state)) && words.every((word) => download.name.toLowerCase().includes(word)))
})
const cards = computed(() => data.value?.clients.map((client) => ({ ...client, list: all.value.filter((download) => download.clientId === client.id) })))

const clientName = (download: Download) => data.value?.clients.find((client) => client.id === download.clientId)?.name ?? ''
const seeded = (seconds: number) => (seconds < 3600 ? `${Math.round(seconds / 60)} min` : seconds < 48 * 3600 ? `${Math.round(seconds / 3600)} h` : formatDays(Math.round(seconds / 86_400)))
const time = (date: string | null) => (date ? Date.parse(date) : 0)
const list = useColumns<Download>('downloads', { key: 'size', order: 'desc' }, useWidth(useTemplateRef<HTMLElement>('main')), () => [
  { key: 'name', title: 'Name', align: 'start', value: (d) => d.name.toLowerCase() },
  { key: 'size', title: 'Size', width: 96, align: 'end', value: (d) => d.sizeBytes },
  { key: 'state', title: 'State', width: 156, align: 'start', value: (d) => d.state, text: (d) => stateText[d.state] },
  { key: 'source', title: 'Tracker', width: 170, align: 'start', value: (d) => d.source ?? '', text: (d) => d.source },
  { key: 'added', title: 'Added', width: 128, align: 'start', value: (d) => time(d.addedAt), text: (d) => d.addedAt && `Added ${formatAgo(d.addedAt)}` },
  { key: 'ratio', title: 'Ratio', width: 80, align: 'end', value: (d) => d.ratio ?? -1, text: (d) => (d.ratio === null ? null : `Ratio ${d.ratio.toFixed(2)}`) },
  { key: 'seeding', title: 'Seeded for', width: 116, align: 'end', value: (d) => d.seedingSeconds ?? -1, text: (d) => (d.seedingSeconds === null ? null : `Seeded for ${seeded(d.seedingSeconds)}`) },
  { key: 'finished', title: 'Finished', width: 128, align: 'start', value: (d) => time(d.finishedAt), text: (d) => d.finishedAt && `Finished ${formatAgo(d.finishedAt)}` },
  { key: 'client', title: 'Client', width: 130, align: 'start', value: clientName, text: (d) => (cards.value!.length > 1 ? clientName(d) : null) },
], () => shown.value)

watch(() => isOn('downloads'), (on) => on && load(), { immediate: true })
onBeforeUnmount(() => {
  isActive = false
  clearTimeout(timer)
})
</script>

<template>
  <div class="page" :class="{ 'list-page': isOn('downloads') }">
    <PageHeader title="Downloads" subtitle="Everything in your download clients right now. This page is read-only.">
      <template v-if="isOn('downloads')">
        <v-btn :prepend-icon="mdiRefresh" variant="tonal" height="40" :loading="isLoading && data !== null" @click="load">Refresh</v-btn>
      </template>
      <template v-if="isOn('downloads')" #corner>
        <FeatureSettings feature="downloads" off-text="When this is off, downloads are not loaded from your download clients." />
      </template>
    </PageHeader>

    <FeatureOff v-if="!isOn('downloads')" feature="downloads" text="Turn it on to see your torrents per tracker and your Usenet downloads." />
    <EmptyState v-else-if="data && data.clients.length === 0" :icon="mdiServerNetworkOutline" title="No download client connected" text="Connect qBittorrent or NZBGet to see your downloads.">
      <v-btn color="primary" size="large" to="/services">Go to Services</v-btn>
    </EmptyState>

    <template v-else>
      <div class="cards">
        <template v-if="cards">
          <router-link v-for="client in cards" :key="client.id" :to="`/services/${client.type}`" class="panel card">
            <ServiceLogo :type="client.type" />
            <span class="card-text">
              <strong>{{ client.name }}</strong>
              <span class="status small" :title="client.problem ?? undefined"><v-icon :icon="client.problem ? mdiAlertCircle : mdiCheckCircle" :color="client.problem ? 'error' : 'success'" size="16" /><span class="truncate">{{ client.problem ?? plural(client.list.length, 'download') }}</span></span>
            </span>
            <span class="size">{{ client.problem ? '–' : formatSize(sizeOf(client.list)) }}</span>
          </router-link>
        </template>
        <template v-else>
          <div v-for="i in Math.max(1, clients.expected)" :key="i" class="panel card"><PlaceHolder :width="40" :height="40" /><span class="card-text"><strong><PlaceHolder :width="110" /></strong><span class="small"><PlaceHolder :width="90" /></span></span></div>
        </template>
      </div>

      <div :key="`layout-${data !== null}`" class="list-layout">
        <SidePanel title="Sources" text="Select one to filter the list." :summary="source ?? (data ? plural(bySource.length, 'source') : '')">
          <BarList v-if="data" :bars="bySource" @choose="(key) => (source = source === key ? null : key)" />
          <PlaceHolder v-for="i in 6" v-else :key="i" height="22px" class="mb-6" />
        </SidePanel>
        <div ref="main" class="list-main">
          <div class="list-toolbar">
            <v-text-field v-model="search" :prepend-inner-icon="mdiMagnify" placeholder="Search" aria-label="Search downloads" clearable @click:clear="search = ''" />
            <v-select v-model="states" :items="stateOptions" multiple clearable placeholder="Any state" persistent-placeholder aria-label="State" />
            <SortMenu v-if="list.hasHidden.value" v-model="list.sortBy.value" :columns="list.all.value" />
            <span class="small soft num count"><template v-if="data">{{ plural(shown.length, 'download') }}, {{ formatSize(sizeOf(shown)) }}</template><PlaceHolder v-else :width="130" /></span>
          </div>
          <section class="panel list-panel" :style="data ? rowsStyle(shown.length) : undefined">
            <template v-if="data">
              <v-data-table-virtual v-model:sort-by="list.sortBy.value" :headers="list.headers.value" :custom-key-sort="list.keepOrder.value" :items="list.sorted.value" item-value="id" :item-height="72" fixed-header must-sort class="list-table download-table">
                <template #[`item.name`]="{ item }">
                  <div class="cell-name" :title="item.name"><v-icon v-if="list.isHidden('state')" v-bind="stateIcon[item.state]" size="17" class="mr-1" />{{ item.name }}</div>
                  <div v-if="list.describe(item)" class="below">{{ list.describe(item) }}</div>
                  <div v-if="item.category || item.folder" class="below" :title="item.folder ?? undefined">{{ [item.category, item.folder].filter(Boolean).join(' · ') }}</div>
                </template>
                <template #[`item.state`]="{ item }">
                  <span class="state" :title="item.detail ?? undefined"><v-icon v-bind="stateIcon[item.state]" size="18" />{{ stateText[item.state] }}<span v-if="item.percent < 100 && item.state !== 'Failed' && item.state !== 'Removed'" class="soft num">{{ item.percent }}%</span></span>
                </template>
                <template #[`item.size`]="{ item }"><span class="num font-weight-medium">{{ formatSize(item.sizeBytes) }}</span></template>
                <template #[`item.source`]="{ item }"><span class="truncate d-block" :title="item.source ?? undefined">{{ item.source ?? '–' }}</span></template>
                <template #[`item.ratio`]="{ item }"><span class="num">{{ item.ratio?.toFixed(2) ?? '–' }}</span></template>
                <template #[`item.seeding`]="{ item }"><span class="num">{{ item.seedingSeconds === null ? '–' : seeded(item.seedingSeconds) }}</span></template>
                <template #[`item.added`]="{ item }"><span v-if="item.addedAt" :title="`${formatDate(item.addedAt)} ${formatTime(item.addedAt)}`">{{ formatAgo(item.addedAt) }}</span><template v-else>–</template></template>
                <template #[`item.finished`]="{ item }"><span v-if="item.finishedAt" :title="`${formatDate(item.finishedAt)} ${formatTime(item.finishedAt)}`">{{ formatAgo(item.finishedAt) }}</span><template v-else>–</template></template>
                <template #[`item.client`]="{ item }"><span class="truncate d-block">{{ clientName(item) }}</span></template>
                <template #no-data><div class="py-12 soft">No downloads match these filters.</div></template>
              </v-data-table-virtual>
              <ScrollBars />
            </template>
            <div v-else class="pa-5"><PlaceHolder v-for="i in 7" :key="i" height="40px" class="mb-6" /></div>
          </section>
        </div>
      </div>
    </template>
  </div>
</template>

<style scoped>
.cards {
  display: grid;
  gap: 16px;
  grid-template-columns: repeat(auto-fill, minmax(min(100%, 300px), 1fr));
  margin-bottom: 20px;
}

.card {
  align-items: center;
  color: inherit;
  display: flex;
  gap: 18px;
  height: 84px;
  padding: 0 18px;
  text-decoration: none;
}

a.card:hover,
a.card:focus-visible {
  background: var(--raised);
  border-color: var(--line-strong);
  outline: none;
}

@media (max-width: 700px) {
  .cards {
    gap: 10px;
  }

  .card {
    height: 68px;
  }
}

.card-text {
  display: flex;
  flex: 1 1 0;
  flex-direction: column;
  min-width: 0;
}

.status {
  align-items: center;
  color: var(--ink-soft);
  display: flex;
  gap: 6px;
}

.size {
  font-size: 1.375rem;
  font-weight: 700;
}

.state {
  align-items: center;
  display: flex;
  gap: 7px;
  white-space: nowrap;
}
</style>
