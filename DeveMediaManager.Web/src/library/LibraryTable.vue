<script setup lang="ts">
import { mdiImageOffOutline, mdiShieldCheckOutline } from '@mdi/js'
import { computed, useTemplateRef } from 'vue'
import { api, type Kind, type LibraryItem } from '@/api'
import SparkBars from '@/charts/SparkBars.vue'
import ScrollBars from '@/components/ScrollBars.vue'
import { formatAgo, formatDate, formatSize } from '@/format'
import { usePreference } from '@/state'
import { useWidth } from '@/width'
import { columnsOf, titleColumn } from './columns'
import WatcherLine from './WatcherLine.vue'

const props = defineProps<{ kind: Kind; items: LibraryItem[]; columns: string[]; history: string | null; isKept: (item: LibraryItem) => boolean; going: Map<number, string> }>()
defineEmits<{ open: [item: LibraryItem] }>()
const selected = defineModel<number[]>('selected', { required: true })

const sortBy = usePreference<{ key: string; order: 'asc' | 'desc' }[]>(`sort.${props.kind}`, [{ key: 'size', order: 'desc' }])

const shown = computed(() => columnsOf(props.kind).filter((column) => props.columns.includes(column.key)))
const textColumns = computed(() => shown.value.filter((column) => column.text))
const width = useWidth(useTemplateRef<HTMLElement>('root'))
const TITLE_WIDTH = 180
const SELECT_WIDTH = 44
/** The width that all columns together need. */
const needed = computed(() => shown.value.reduce((sum, column) => sum + column.width!, TITLE_WIDTH + SELECT_WIDTH))
/** Which part of its extra width each column gets. The title gets at least as much as the others together. */
const room = computed(() => Math.min(1, Math.max(0, width.value - needed.value) / 2 / Math.max(1, shown.value.reduce((sum, column) => sum + (column.grow ?? 0), 0))))
/** With more columns than fit, the title stays in sight while you scroll sideways. On a phone that would leave nothing to look at. */
const isTitleFixed = computed(() => width.value >= 600 && needed.value > width.value)
const headers = computed(() => [
  { key: 'data-table-select', title: '', width: SELECT_WIDTH, sortable: false, fixed: isTitleFixed.value },
  ...[titleColumn, ...shown.value].map((column) => ({
    fixed: column === titleColumn && isTitleFixed.value,
    key: column.key,
    title: column.title,
    align: column.align ?? ('start' as const),
    width: column.width ? Math.round(column.width + (column.grow ?? 0) * room.value) : isTitleFixed.value ? TITLE_WIDTH : undefined,
    value: column.sortValue,
    sort: (a: number | string, b: number | string) => (typeof a === 'number' ? a - (b as number) : a.localeCompare(b as string)),
  })),
])

const tableWidth = computed(() => `${needed.value}px`)

const rowProps = ({ item }: { item: LibraryItem }) => ({ class: { going: props.going.has(item.id) } })
const requesters = (item: LibraryItem) => [...new Set(item.requests.map((request) => request.user))]
const hidePoster = (event: Event) => ((event.target as HTMLElement).style.visibility = 'hidden')
</script>

<template>
  <div ref="root" class="root">
    <v-data-table-virtual
      v-model="selected"
      v-model:sort-by="sortBy"
      :headers="headers"
      :items="items"
      item-value="id"
      :item-height="84"
      fixed-header
      must-sort
      hover
      show-select
      select-strategy="all"
      :row-props="rowProps"
      class="library-table"
      :class="{ selecting: selected.length > 0 }"
      @click:row="(_: Event, row: { item: LibraryItem }) => $emit('open', row.item)"
    >
      <template #[`header.data-table-select`]="{ allSelected, selectAll, someSelected }">
        <v-checkbox-btn :model-value="allSelected" :indeterminate="someSelected && !allSelected" :disabled="items.length === 0" density="compact" color="accent" :aria-label="`Select all ${items.length} in this list`" @update:model-value="(value) => selectAll(!!value)" />
      </template>
      <template #[`item.data-table-select`]="{ internalItem, isSelected, toggleSelect, index, item }">
        <div class="select" @click.stop="toggleSelect(internalItem, index, $event as MouseEvent)">
          <v-checkbox-btn :model-value="isSelected(internalItem)" density="compact" color="accent" :aria-label="`Select ${item.title}`" @click.stop="toggleSelect(internalItem, index, $event as MouseEvent)" />
        </div>
      </template>
      <template #[`item.title`]="{ item }">
        <div class="title-cell">
          <img v-if="item.poster" :src="api.posterUrl(item)" alt="" loading="lazy" width="44" height="66" @error="hidePoster" />
          <span v-else class="no-poster"><v-icon :icon="mdiImageOffOutline" size="20" /></span>
          <button type="button" class="title-button" @click.stop="$emit('open', item)">
            <span class="name">{{ item.title }}</span>
            <span v-if="going.has(item.id)" class="small going-text d-block">{{ going.get(item.id) }}</span>
            <span v-else-if="isKept(item) || !item.title.endsWith(`(${item.year})`)" class="small soft d-block">{{ item.title.endsWith(`(${item.year})`) ? '' : item.year }} <span v-if="isKept(item)" class="kept" title="Rules skip it, and it can't be removed manually"><v-icon :icon="mdiShieldCheckOutline" size="15" />Excluded</span></span>
          </button>
        </div>
      </template>
      <template #[`item.size`]="{ item }"><span class="num font-weight-medium">{{ formatSize(item.sizeBytes) }}</span></template>
      <template #[`item.lastWatched`]="{ item }">
        <template v-if="item.lastWatchedAt">
          <div>{{ formatAgo(item.lastWatchedAt) }}</div>
          <div class="small soft">{{ formatDate(item.lastWatchedAt) }}</div>
        </template>
        <span v-else class="soft" :title="history ?? undefined">Never</span>
      </template>
      <template #[`item.watchers`]="{ item }">
        <span v-if="item.watchers.length === 0" class="soft">Nobody</span>
        <template v-else>
          <WatcherLine v-for="watcher in item.watchers.slice(0, item.watchers.length > 3 ? 2 : 3)" :key="watcher.user" :watcher="watcher" :kind="kind" :episode-count="item.episodeFileCount" />
          <div v-if="item.watchers.length > 3" class="small soft">and {{ item.watchers.length - 2 }} more</div>
        </template>
      </template>
      <template #[`item.requestedBy`]="{ item }">
        <span v-if="item.requests.length === 0" class="soft">–</span>
        <template v-else>
          <div v-for="user in requesters(item).slice(0, 3)" :key="user" class="truncate">{{ user }}</div>
          <div v-if="requesters(item).length > 3" class="small soft">and {{ requesters(item).length - 3 }} more</div>
        </template>
      </template>
      <template #[`item.requestedAt`]="{ item }">
        <span v-if="item.requests.length === 0" class="soft">–</span>
        <template v-else>
          <div>{{ formatAgo(item.requests[0]!.requestedAt) }}</div>
          <div class="small soft">{{ formatDate(item.requests[0]!.requestedAt) }}</div>
        </template>
      </template>
      <template #[`item.trend`]="{ item }"><SparkBars :minutes="item.monthlyMinutes" /></template>
      <template #[`item.added`]="{ item }">
        <template v-if="item.addedAt">
          <div>{{ formatAgo(item.addedAt) }}</div>
          <div class="small soft">{{ formatDate(item.addedAt) }}</div>
        </template>
        <span v-else class="soft">–</span>
      </template>
      <template #[`item.newestEpisode`]="{ item }">
        <template v-if="item.newestEpisodeAt">
          <div>{{ formatAgo(item.newestEpisodeAt) }}</div>
          <div class="small soft">{{ formatDate(item.newestEpisodeAt) }}</div>
        </template>
        <span v-else class="soft">–</span>
      </template>
      <template v-for="column in textColumns" :key="column.key" #[`item.${column.key}`]="{ item }">
        <span v-if="column.text!(item)" class="text" :class="{ num: column.align }" :title="column.text!(item)!">{{ column.text!(item) }}</span>
        <span v-else class="soft">–</span>
      </template>
      <template #[`item.path`]="{ item }"><span class="path">{{ item.path }}</span></template>
      <template #no-data>
        <div class="py-12 soft">No titles match these filters.</div>
      </template>
    </v-data-table-virtual>
    <ScrollBars />
  </div>
</template>

<style scoped>
.root {
  position: relative;
}

.library-table {
  background: transparent;
  height: 100%;
  font-size: 0.875rem;
}

/* The widths don't depend on what is in the rows, so the columns stay in place while you scroll. */
.library-table :deep(table) {
  min-width: v-bind(tableWidth);
  table-layout: fixed;
}

.library-table :deep(tbody tr) {
  cursor: pointer;
  height: 84px;
}

.library-table :deep(td),
.library-table :deep(th) {
  box-sizing: border-box;
  padding: 0 10px !important;
}

.library-table :deep(td:first-child),
.library-table :deep(th:first-child) {
  padding: 0 0 0 8px !important;
}

/* What scrolls below the title may not shine through. */
.library-table :deep(td.v-data-table-column--fixed) {
  background: var(--panel);
}

/* Room for the bar with what you can do, so the last rows don't stay below it. */
.library-table.selecting :deep(.v-table__wrapper) {
  padding-bottom: 84px;
}

.library-table :deep(tr.going) {
  opacity: 0.55;
}

.select {
  align-items: center;
  cursor: default;
  display: flex;
  height: 84px;
}

.going-text {
  color: var(--accent);
  font-weight: 600;
}

.kept {
  align-items: center;
  display: inline-flex;
  gap: 3px;
}

.library-table :deep(th) {
  background: var(--panel) !important;
  color: var(--ink-soft);
  font-size: 0.8125rem;
  white-space: nowrap;
}

.title-cell {
  align-items: center;
  display: flex;
  gap: 14px;
}

.title-cell img,
.no-poster {
  background: var(--raised);
  border-radius: 6px;
  flex: none;
  object-fit: cover;
}

.no-poster {
  align-items: center;
  color: var(--ink-soft);
  display: flex;
  height: 66px;
  justify-content: center;
  width: 44px;
}

.text {
  -webkit-box-orient: vertical;
  -webkit-line-clamp: 3;
  display: -webkit-box;
  overflow: hidden;
}

.title-button {
  min-width: 0;
  outline-offset: 4px;
  text-align: start;
}

.name {
  -webkit-box-orient: vertical;
  -webkit-line-clamp: 2;
  display: -webkit-box;
  font-weight: 600;
  line-height: 1.35;
  overflow: hidden;
}
</style>
