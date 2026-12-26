<script setup lang="ts">
import { mdiAlertCircle, mdiCheckCircle, mdiMagnify, mdiRefresh, mdiServerNetworkOutline } from '@mdi/js'
import { computed, onBeforeUnmount, ref, shallowRef, watch } from 'vue'
import { api, type Download, type Downloads, type DownloadState } from '@/api'
import BarList from '@/charts/BarList.vue'
import EmptyState from '@/components/EmptyState.vue'
import FeatureOff from '@/components/FeatureOff.vue'
import FeatureSettings from '@/components/FeatureSettings.vue'
import PageHeader from '@/components/PageHeader.vue'
import PlaceHolder from '@/components/PlaceHolder.vue'
import ServiceLogo from '@/components/ServiceLogo.vue'
import DownloadTable from '@/downloads/DownloadTable.vue'
import { stateText } from '@/downloads/states'
import { formatSize, plural } from '@/format'
import { distinct } from '@/library/filters'
import { isOn, notifyError, usePreference, useRowCount } from '@/state'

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

watch(() => isOn('downloads'), (on) => on && load(), { immediate: true })
onBeforeUnmount(() => {
  isActive = false
  clearTimeout(timer)
})
</script>

<template>
  <div class="page">
    <PageHeader title="Downloads" subtitle="What your download clients have right now. This page only looks, and changes nothing.">
      <template v-if="isOn('downloads')">
        <v-btn :prepend-icon="mdiRefresh" variant="tonal" height="40" :loading="isLoading && data !== null" @click="load">Refresh</v-btn>
      </template>
      <template v-if="isOn('downloads')" #corner>
        <FeatureSettings feature="downloads" off-text="When this is off, the app doesn't ask your download clients for anything." />
      </template>
    </PageHeader>

    <FeatureOff v-if="!isOn('downloads')" feature="downloads" text="Turn it on to see your torrents per tracker and your Usenet downloads." />
    <EmptyState v-else-if="data && data.clients.length === 0" :icon="mdiServerNetworkOutline" title="No download client yet" text="Connect qBittorrent or NZBGet to see what they have.">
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

      <div v-if="data" class="layout">
        <section class="panel">
          <h2>Where they come from</h2>
          <p class="small soft mb-3">Choose one to see only those.</p>
          <BarList :bars="bySource" @choose="(key) => (source = source === key ? null : key)" />
        </section>
        <div class="list">
          <div class="toolbar">
            <v-text-field v-model="search" :prepend-inner-icon="mdiMagnify" placeholder="Search downloads" aria-label="Search downloads" clearable @click:clear="search = ''" />
            <v-select v-model="states" :items="stateOptions" multiple clearable placeholder="Any state" persistent-placeholder aria-label="State" />
            <span class="small soft num count">{{ plural(shown.length, 'download') }}, {{ formatSize(sizeOf(shown)) }}</span>
          </div>
          <section class="panel table-panel"><DownloadTable :downloads="shown" :clients="data.clients" /></section>
        </div>
      </div>
      <div v-else key="loading" class="layout">
        <section class="panel bars"><PlaceHolder v-for="i in 6" :key="i" height="22px" /></section>
        <div class="list">
          <PlaceHolder height="40px" />
          <section class="panel table-panel"><div class="pa-4"><PlaceHolder v-for="i in 8" :key="i" height="32px" class="mb-5" /></div></section>
        </div>
      </div>
    </template>
  </div>
</template>

<style scoped>
.cards {
  display: grid;
  gap: 16px;
  grid-template-columns: repeat(auto-fill, minmax(min(100%, 340px), 1fr));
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

h2 {
  font-size: 1.0625rem;
  font-weight: 650;
}

.layout {
  display: grid;
  gap: 20px;
}

.bars {
  align-content: start;
  display: grid;
  gap: 24px;
}

.list {
  display: flex;
  flex-direction: column;
  gap: 14px;
  min-width: 0;
}

.toolbar {
  align-items: center;
  display: flex;
  flex-wrap: wrap;
  gap: 14px;
}

.toolbar .v-input {
  flex: 1 1 200px;
  max-width: 340px;
}

.count {
  margin-left: auto;
}

.table-panel {
  height: max(420px, calc(100dvh - 300px));
  overflow: hidden;
  padding: 0;
}

@media (min-width: 1145px) {
  .layout {
    align-items: start;
    grid-template-columns: 320px minmax(0, 1fr);
  }
}
</style>
