<script setup lang="ts">
import { mdiMagnify } from '@mdi/js'
import { computed } from 'vue'
import type { Kind, LibraryItem } from '@/api'
import HistogramSlider from '@/charts/HistogramSlider.vue'
import { countActive, distinct, noFilters, NOBODY, type FilterResult, type Scales } from './filters'

const props = defineProps<{ kind: Kind; items: LibraryItem[]; scales: Scales; histograms: FilterResult['histograms'] }>()
const filters = defineModel<ReturnType<typeof noFilters>>({ required: true })

const watchers = computed(() => distinct(props.items.flatMap((item) => item.watchers.map((watcher) => watcher.user))))
const requesters = computed(() => [{ title: 'Nobody', value: NOBODY }, ...distinct(props.items.flatMap((item) => item.requests.map((request) => request.user))).map((user) => ({ title: user, value: user }))])
const qualities = computed(() => distinct(props.items.map((item) => item.quality)))
const statuses = computed(() => distinct(props.items.map((item) => item.status)).map((status) => ({ title: status.charAt(0).toUpperCase() + status.slice(1), value: status })))
const servers = computed(() => distinct(props.items.map((item) => item.server)))

const describeSize = (from: string, to: string, isOpenStart: boolean, isOpenEnd: boolean) => (isOpenEnd ? `${from.replace('+', '')} or more` : isOpenStart ? `up to ${to}` : `${from} – ${to}`)
const describeTime = (from: string, to: string, isOpenStart: boolean, isOpenEnd: boolean) =>
  from === 'Never' ? 'Never' : isOpenEnd ? `Over ${from} ago` : isOpenStart ? `Up to about ${to}` : from === to ? `About ${from} ago` : `${from} – ${to} ago`
const describeIdle = (from: string, to: string, isOpenStart: boolean, isOpenEnd: boolean) => (isOpenEnd && from !== 'Never' ? `Not in ${from}` : describeTime(from, to, isOpenStart, isOpenEnd))
const describePeople = (from: string, to: string, isOpenStart: boolean, isOpenEnd: boolean) => (from === to ? (from === '0' ? 'Nobody' : from) : isOpenEnd ? `${from} or more` : `${from} – ${to}`)
</script>

<template>
  <div class="filters">
    <v-text-field v-model="filters.search" :prepend-inner-icon="mdiMagnify" placeholder="Search titles" aria-label="Search titles" density="compact" hide-details clearable @click:clear="filters.search = ''" />
    <HistogramSlider v-model="filters.size" title="Size" :labels="scales.size.labels" :counts="histograms.size" :describe="describeSize" />
    <HistogramSlider v-model="filters.idle" title="Last watched" :labels="scales.idle.labels" :counts="histograms.idle" :describe="describeIdle" />
    <HistogramSlider v-model="filters.age" title="Added" :labels="scales.age.labels" :counts="histograms.age" :describe="describeTime" />
    <HistogramSlider v-model="filters.watchers" title="People who watched" :labels="scales.watchers.labels" :counts="histograms.watchers" :describe="describePeople" />
    <v-select v-model="filters.requestedBy" :items="requesters" label="Requested by" multiple clearable />
    <v-select
      v-model="filters.requester"
      label="The one who requested it"
      :items="[
        { title: 'Doesn\'t matter', value: 'any' },
        { title: 'Has watched it', value: 'watched' },
        { title: 'Never watched it', value: 'not-watched' },
      ]"
    />
    <v-select v-model="filters.watchedBy" :items="watchers" label="Watched by" multiple clearable />
    <v-select v-model="filters.notWatchedBy" :items="watchers" label="Not watched by" multiple clearable />
    <v-select v-if="qualities.length > 1" v-model="filters.quality" :items="qualities" label="Quality" multiple clearable />
    <v-select v-if="kind === 'Series' && statuses.length > 1" v-model="filters.status" :items="statuses" label="Status" multiple clearable />
    <v-select v-if="servers.length > 1" v-model="filters.server" :items="servers" label="Service" multiple clearable />
    <v-btn variant="text" color="primary" :disabled="countActive(filters) === 0" @click="filters = noFilters()">Clear filters</v-btn>
  </div>
</template>

<style scoped>
.filters {
  display: grid;
  gap: 16px;
}
</style>
