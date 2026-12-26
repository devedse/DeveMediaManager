<script setup lang="ts">
import { mdiHistory } from '@mdi/js'
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { api, type Activity } from '@/api'
import ActivityRow from '@/components/ActivityRow.vue'
import EmptyState from '@/components/EmptyState.vue'
import PageHeader from '@/components/PageHeader.vue'
import { dayNumber, formatDate } from '@/format'
import { notifyError } from '@/state'

const kind = ref<string | null>(null)
const status = ref<string | null>(null)
const items = ref<Activity[]>([])
const hasMore = ref(false)
const isLoaded = ref(false)
const isLoadingMore = ref(false)
let timer = 0
let isActive = true

const days = computed(() => {
  const groups: { label: string; items: Activity[] }[] = []
  const today = dayNumber(new Date())
  for (const item of items.value) {
    const age = today - dayNumber(item.startedAt)
    const label = age === 0 ? 'Today' : age === 1 ? 'Yesterday' : formatDate(item.startedAt)
    if (groups.at(-1)?.label !== label) groups.push({ label, items: [] })
    groups.at(-1)!.items.push(item)
  }
  return groups
})

/** Reloads the newest entries, and keeps the older ones that were already shown. */
async function refresh() {
  clearTimeout(timer)
  const filter = { kind: kind.value, status: status.value }
  try {
    const page = await api.activity(filter)
    if (filter.kind !== kind.value || filter.status !== status.value) return
    const oldest = page.items.at(-1)?.id
    const older = page.hasMore && isLoaded.value ? items.value.filter((item) => item.id < oldest!) : []
    if (older.length === 0) hasMore.value = page.hasMore
    items.value = [...page.items, ...older]
    isLoaded.value = true
  } catch (error) {
    notifyError(error)
  }
  if (isActive) timer = window.setTimeout(refresh, items.value.some((item) => item.status === 'Running') ? 1500 : 10_000)
}

async function loadMore() {
  isLoadingMore.value = true
  try {
    const page = await api.activity({ kind: kind.value, status: status.value, before: items.value.at(-1)?.id })
    items.value.push(...page.items)
    hasMore.value = page.hasMore
  } catch (error) {
    notifyError(error)
  } finally {
    isLoadingMore.value = false
  }
}

watch([kind, status], () => {
  isLoaded.value = false
  refresh()
})
onMounted(refresh)
onBeforeUnmount(() => {
  isActive = false
  clearTimeout(timer)
})
</script>

<template>
  <div class="page narrow">
    <PageHeader title="Activity" subtitle="Everything the app did, and why.">
      <v-select v-model="kind" label="What" clearable max-width="180" min-width="150" :items="[{ title: 'Sync', value: 'Sync' }, { title: 'Services', value: 'Services' }, { title: 'Settings', value: 'Settings' }, { title: 'Account', value: 'Account' }]" />
      <v-select v-model="status" label="Result" clearable max-width="200" min-width="170" :items="[{ title: 'Done', value: 'Succeeded' }, { title: 'With problems', value: 'Warning' }, { title: 'Failed', value: 'Failed' }, { title: 'Interrupted', value: 'Interrupted' }, { title: 'Running', value: 'Running' }]" />
    </PageHeader>
    <section v-if="isLoaded && items.length === 0" class="panel"><EmptyState :icon="mdiHistory" title="Nothing here" :text="kind || status ? 'No activity matches these filters.' : 'Everything the app does shows up here.'" /></section>
    <template v-for="day in days" :key="day.label">
      <h2>{{ day.label }}</h2>
      <section class="panel py-1"><ActivityRow v-for="item in day.items" :key="item.id" :activity="item" /></section>
    </template>
    <div v-if="hasMore" class="text-center mt-5"><v-btn variant="tonal" :loading="isLoadingMore" @click="loadMore">Show older activity</v-btn></div>
  </div>
</template>

<style scoped>
.narrow {
  max-width: 1080px;
}

h2 {
  color: var(--ink-soft);
  font-size: 0.875rem;
  font-weight: 600;
  margin: 22px 4px 8px;
}
</style>
