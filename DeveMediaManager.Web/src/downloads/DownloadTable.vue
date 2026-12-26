<script setup lang="ts">
import type { Download, Downloads } from '@/api'
import { formatAgo, formatDate, formatDays, formatSize, formatTime } from '@/format'
import { usePreference } from '@/state'
import { stateIcon, stateText } from './states'

const props = defineProps<{ downloads: Download[]; clients: Downloads['clients'] }>()

const sortBy = usePreference<{ key: string; order: 'asc' | 'desc' }[]>('sort.downloads', [{ key: 'size', order: 'desc' }])
const clientName = (download: Download) => props.clients.find((client) => client.id === download.clientId)?.name ?? ''
const seeded = (seconds: number) => (seconds < 3600 ? `${Math.round(seconds / 60)} min` : seconds < 48 * 3600 ? `${Math.round(seconds / 3600)} h` : formatDays(Math.round(seconds / 86_400)))

const compare = (a: number | string, b: number | string) => (typeof a === 'number' ? a - (b as number) : a.localeCompare(b as string))
const column = (key: string, title: string, width: number, value: (download: Download) => number | string, align: 'start' | 'end' = 'start') => ({ key, title, width: key === 'name' ? undefined : width, minWidth: width, align, value, sort: compare })
const headers = [
  column('name', 'Name', 320, (d) => d.name.toLowerCase()),
  column('state', 'State', 150, (d) => d.state),
  column('size', 'Size', 100, (d) => d.sizeBytes, 'end'),
  column('source', 'Tracker', 170, (d) => d.source ?? ''),
  column('ratio', 'Ratio', 90, (d) => d.ratio ?? -1, 'end'),
  column('seeding', 'Seeding for', 130, (d) => d.seedingSeconds ?? -1, 'end'),
  column('added', 'Added', 140, (d) => (d.addedAt ? Date.parse(d.addedAt) : 0)),
  column('finished', 'Finished', 140, (d) => (d.finishedAt ? Date.parse(d.finishedAt) : 0)),
  column('client', 'Client', 130, clientName),
]
</script>

<template>
  <v-data-table-virtual v-model:sort-by="sortBy" :headers="headers" :items="downloads" item-value="id" :item-height="60" height="100%" fixed-header must-sort class="download-table">
    <template #[`item.name`]="{ item }">
      <div class="name" :title="item.name">{{ item.name }}</div>
      <div v-if="item.category || item.folder" class="small soft truncate line" :title="item.folder ?? undefined">{{ [item.category, item.folder].filter(Boolean).join(' · ') }}</div>
    </template>
    <template #[`item.state`]="{ item }">
      <span class="state" :title="item.detail ?? undefined"><v-icon v-bind="stateIcon[item.state]" size="18" />{{ stateText[item.state] }}<span v-if="item.percent < 100 && item.state !== 'Failed' && item.state !== 'Removed'" class="soft num">{{ item.percent }}%</span></span>
    </template>
    <template #[`item.size`]="{ item }"><span class="num font-weight-medium">{{ formatSize(item.sizeBytes) }}</span></template>
    <template #[`item.source`]="{ item }"><span class="truncate d-block">{{ item.source ?? '–' }}</span></template>
    <template #[`item.ratio`]="{ item }"><span class="num">{{ item.ratio?.toFixed(2) ?? '–' }}</span></template>
    <template #[`item.seeding`]="{ item }"><span class="num">{{ item.seedingSeconds === null ? '–' : seeded(item.seedingSeconds) }}</span></template>
    <template #[`item.added`]="{ item }"><span v-if="item.addedAt" :title="`${formatDate(item.addedAt)} ${formatTime(item.addedAt)}`">{{ formatAgo(item.addedAt) }}</span><template v-else>–</template></template>
    <template #[`item.finished`]="{ item }"><span v-if="item.finishedAt" :title="`${formatDate(item.finishedAt)} ${formatTime(item.finishedAt)}`">{{ formatAgo(item.finishedAt) }}</span><template v-else>–</template></template>
    <template #[`item.client`]="{ item }">{{ clientName(item) }}</template>
    <template #no-data><div class="py-12 soft">Nothing matches.</div></template>
  </v-data-table-virtual>
</template>

<style scoped>
.download-table {
  background: transparent;
  font-size: 0.875rem;
}

.download-table :deep(table) {
  min-width: 1370px;
  table-layout: fixed;
}

.download-table :deep(tbody tr) {
  height: 60px;
}

.download-table :deep(th) {
  background: var(--panel) !important;
  color: var(--ink-soft);
  font-size: 0.8125rem;
  white-space: nowrap;
}

.name {
  font-weight: 600;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.state {
  align-items: center;
  display: flex;
  gap: 7px;
  white-space: nowrap;
}
</style>
