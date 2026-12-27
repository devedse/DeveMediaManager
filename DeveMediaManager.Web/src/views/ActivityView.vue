<script setup lang="ts">
import { mdiArrowUp, mdiHistory } from '@mdi/js'
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { api, type Activity } from '@/api'
import ActivityRow from '@/components/ActivityRow.vue'
import EmptyState from '@/components/EmptyState.vue'
import PageHeader from '@/components/PageHeader.vue'
import PlaceHolder from '@/components/PlaceHolder.vue'
import { dayNumber, formatDate } from '@/format'
import { jobs, notifyError, sync } from '@/state'

const kinds = [{ title: 'All types', value: null }, { title: 'Movies and series', value: 'Titles' }, { title: 'Torrents', value: 'Torrents' }, { title: 'Leftovers', value: 'Leftovers' }, { title: 'Duplicates', value: 'Duplicates' }, { title: 'Sync', value: 'Sync' }, { title: 'Services', value: 'Services' }, { title: 'Settings', value: 'Settings' }, { title: 'Accounts', value: 'Account' }]
const statuses = [{ title: 'Any status', value: null }, { title: 'Completed', value: 'Succeeded' }, { title: 'Completed with warnings', value: 'Warning' }, { title: 'Failed', value: 'Failed' }, { title: 'Interrupted', value: 'Interrupted' }, { title: 'Running', value: 'Running' }]

// Other pages link to what they did, so the kind is in the address.
const route = useRoute()
const router = useRouter()
const kind = computed({
  get: () => kinds.find(({ value }) => value !== null && value === route.query.kind)?.value ?? null,
  set: (value) => void router.replace({ query: value ? { kind: value } : {} }),
})
const status = ref<string | null>(null)
const items = ref<Activity[] | null>(null)
/** New entries wait here until you ask for them, so what you are reading stays where it is. */
const waiting = ref<Activity[]>([])
const hasMore = ref(false)
const isLoadingMore = ref(false)
let timer = 0
let isActive = true

const days = computed(() => {
  const groups: { label: string; items: Activity[] }[] = []
  const today = dayNumber(new Date())
  for (const item of items.value ?? []) {
    const age = today - dayNumber(item.startedAt)
    const label = age === 0 ? 'Today' : age === 1 ? 'Yesterday' : formatDate(item.startedAt)
    if (groups.at(-1)?.label !== label) groups.push({ label, items: [] })
    groups.at(-1)!.items.push(item)
  }
  return groups
})

async function refresh() {
  clearTimeout(timer)
  const filter = { kind: kind.value, status: status.value }
  try {
    const page = await api.activity(filter)
    if (filter.kind !== kind.value || filter.status !== status.value) return
    if (!items.value) {
      items.value = page.items
      hasMore.value = page.hasMore
    } else {
      const newest = items.value[0]?.id ?? 0
      const updated = new Map(page.items.map((item) => [item.id, item]))
      items.value = items.value.map((item) => updated.get(item.id) ?? item)
      waiting.value = page.items.filter((item) => item.id > newest)
    }
  } catch (error) {
    notifyError(error)
  }
  if (isActive) timer = window.setTimeout(refresh, sync.busy || jobs.value.length > 0 || items.value?.some((item) => item.status === 'Running') ? 1500 : 10_000)
}

function showWaiting() {
  items.value = [...waiting.value, ...(items.value ?? [])]
  waiting.value = []
  window.scrollTo({ top: 0 })
}

async function loadMore() {
  isLoadingMore.value = true
  try {
    const page = await api.activity({ kind: kind.value, status: status.value, before: items.value!.at(-1)?.id })
    items.value!.push(...page.items)
    hasMore.value = page.hasMore
  } catch (error) {
    notifyError(error)
  } finally {
    isLoadingMore.value = false
  }
}

watch([kind, status], () => {
  items.value = null
  waiting.value = []
  refresh()
})
watch(() => [sync.busy, jobs.value.length > 0], refresh)
onMounted(refresh)
onBeforeUnmount(() => {
  isActive = false
  clearTimeout(timer)
})
</script>

<template>
  <div class="page">
    <PageHeader title="Activity" subtitle="Everything DeveMediaManager did, and why.">
      <v-btn v-if="waiting.length > 0" :prepend-icon="mdiArrowUp" color="primary" height="40" @click="showWaiting">Show {{ waiting.length }} new</v-btn>
      <v-select v-model="kind" :items="kinds" aria-label="Type" class="filter" />
      <v-select v-model="status" :items="statuses" aria-label="Status" class="filter" />
    </PageHeader>

    <template v-if="!items">
      <h2><PlaceHolder :width="70" /></h2>
      <section class="panel rows">
        <div v-for="i in 8" :key="i" class="loading">
          <PlaceHolder :width="40" :height="40" />
          <span><PlaceHolder :width="130" /><br /><PlaceHolder :width="280" /></span>
        </div>
      </section>
    </template>
    <EmptyState v-else-if="items.length === 0" :icon="mdiHistory" title="No activity" :text="kind || status ? 'No activity matches these filters.' : 'Everything DeveMediaManager does is listed here.'" />
    <template v-for="day in days" v-else :key="day.label">
      <h2>{{ day.label }}</h2>
      <section class="panel rows"><ActivityRow v-for="item in day.items" :key="item.id" :activity="item" /></section>
    </template>
    <div v-if="hasMore" class="text-center mt-6"><v-btn variant="tonal" height="40" :loading="isLoadingMore" @click="loadMore">Show older activity</v-btn></div>
  </div>
</template>

<style scoped>
.filter {
  width: 200px;
}

/* Next to each other on a phone as well. */
@media (max-width: 700px) {
  .filter {
    flex: 1 1 130px;
    width: auto;
  }
}

h2 {
  font-size: 1rem;
  font-weight: 650;
  line-height: 1.5;
  margin: 26px 4px 10px;
}

.rows {
  padding-block: 4px;
}

.loading {
  align-items: center;
  display: flex;
  gap: 14px;
  height: 68px;
}

.loading + .loading {
  border-top: 1px solid var(--line);
}
</style>
