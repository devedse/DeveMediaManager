<script setup lang="ts">
import { mdiHistory } from '@mdi/js'
import { computed, nextTick, onBeforeUnmount, onMounted, ref, useTemplateRef, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { mergeNewest, type ActivityPage } from '@/activity/merge'
import { api, type Activity } from '@/api'
import ActivityRow from '@/components/ActivityRow.vue'
import EmptyState from '@/components/EmptyState.vue'
import PageHeader from '@/components/PageHeader.vue'
import PlaceHolder from '@/components/PlaceHolder.vue'
import { dayNumber, formatDate } from '@/format'
import { jobs, notifyError, sync } from '@/state'

const kinds = [{ title: 'All types', value: null }, { title: 'Movies and series', value: 'Titles' }, { title: 'Torrents', value: 'Torrents' }, { title: 'Leftovers', value: 'Leftovers' }, { title: 'Duplicates', value: 'Duplicates' }, { title: 'Sync', value: 'Sync' }, { title: 'Services', value: 'Services' }, { title: 'Settings', value: 'Settings' }, { title: 'Accounts', value: 'Account' }]
const statuses = [{ title: 'Any status', value: null }, { title: 'Completed', value: 'Succeeded' }, { title: 'Completed with warnings', value: 'Warning' }, { title: 'Failed', value: 'Failed' }, { title: 'Interrupted', value: 'Interrupted' }, { title: 'Running', value: 'Running' }]
/** In milliseconds, as long as the animations in the styles below take. */
const POP = { enter: 2300, leave: 300 }

// Other pages link to what they did, so the kind is in the address.
const route = useRoute()
const router = useRouter()
const kind = computed({
  get: () => kinds.find(({ value }) => value !== null && value === route.query.kind)?.value ?? null,
  set: (value) => void router.replace({ query: value ? { kind: value } : {} }),
})
const status = ref<string | null>(null)
const shown = ref<ActivityPage | null>(null)
const isLoadingMore = ref(false)
const page = useTemplateRef<HTMLElement>('page')
/** Whether entries move into place when they come and go. */
const isAnimated = ref(false)
let timer = 0
let lastRequest = 0
let lastShown = 0
let isActive = true

const days = computed(() => {
  const groups: { day: number; label: string; items: Activity[] }[] = []
  const today = dayNumber(new Date())
  for (const item of shown.value?.items ?? []) {
    const day = dayNumber(item.startedAt)
    const label = day === today ? 'Today' : day === today - 1 ? 'Yesterday' : formatDate(item.startedAt)
    if (groups.at(-1)?.day !== day) groups.push({ day, label, items: [] })
    groups.at(-1)!.items.push(item)
  }
  return groups
})

/** At the top of the list, new entries pop in. For someone who scrolled further down, what they are reading stays where it is. */
async function show(next: ActivityPage) {
  const rows = [...(page.value?.querySelectorAll('.row') ?? [])]
  const top = page.value ? page.value.getBoundingClientRect().top + window.scrollY : 0 // Below the bar on a phone.
  isAnimated.value = shown.value !== null && (rows.length === 0 || rows[0]!.getBoundingClientRect().top >= top)
  const reading = isAnimated.value ? undefined : rows.find((row) => row.getBoundingClientRect().bottom > top)
  const before = reading?.getBoundingClientRect().top ?? 0
  shown.value = next
  await nextTick()
  if (reading?.isConnected) window.scrollBy({ top: reading.getBoundingClientRect().top - before, behavior: 'instant' })
}

async function refresh() {
  clearTimeout(timer)
  const request = ++lastRequest
  const filter = { kind: kind.value, status: status.value }
  let pause = 10_000 // After an error, so the message doesn't come back all the time.
  try {
    const newest = await api.activity(filter)
    // An answer can be overtaken by a newer one.
    if (!isActive || filter.kind !== kind.value || filter.status !== status.value || request < lastShown) return
    lastShown = request
    await show(shown.value ? mergeNewest(shown.value, newest) : newest)
    pause = sync.busy || jobs.value.length > 0 || newest.items.some((item) => item.status === 'Running') ? 1500 : 5000
  } catch (error) {
    notifyError(error)
  }
  if (isActive && request === lastRequest) timer = window.setTimeout(refresh, pause)
}

async function loadMore() {
  isLoadingMore.value = true
  const filter = { kind: kind.value, status: status.value }
  const last = shown.value!.items.at(-1)!.id
  try {
    const older = await api.activity({ ...filter, before: last })
    // The list can be another one by now.
    if (filter.kind !== kind.value || filter.status !== status.value || shown.value?.items.at(-1)?.id !== last) return
    isAnimated.value = false
    shown.value = { items: [...shown.value.items, ...older.items], hasMore: older.hasMore }
  } catch (error) {
    notifyError(error)
  } finally {
    isLoadingMore.value = false
  }
}

watch([kind, status], () => {
  shown.value = null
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
  <div ref="page" class="page">
    <PageHeader title="Activity" subtitle="Everything DeveMediaManager did, and why.">
      <v-select v-model="kind" :items="kinds" aria-label="Type" class="filter" />
      <v-select v-model="status" :items="statuses" aria-label="Status" class="filter" />
    </PageHeader>

    <template v-if="!shown">
      <h2><PlaceHolder :width="70" /></h2>
      <section class="panel rows">
        <div v-for="i in 8" :key="i" class="loading">
          <PlaceHolder :width="40" :height="40" />
          <span><PlaceHolder :width="130" /><br /><PlaceHolder :width="280" /></span>
        </div>
      </section>
    </template>
    <EmptyState v-else-if="shown.items.length === 0" :icon="mdiHistory" title="No activity" :text="kind || status ? 'No activity matches these filters.' : 'Everything DeveMediaManager does is listed here.'" />
    <TransitionGroup v-else tag="div" name="pop" :css="isAnimated" :appear="isAnimated" :duration="POP">
      <div v-for="{ day, label, items } in days" :key="day" class="day">
        <div>
          <h2>{{ label }}</h2>
          <TransitionGroup tag="section" name="pop" class="panel rows" :css="isAnimated" :duration="POP">
            <div v-for="item in items" :key="item.id" class="row"><ActivityRow :activity="item" /></div>
          </TransitionGroup>
        </div>
      </div>
    </TransitionGroup>
    <div v-if="shown?.hasMore" class="text-center mt-6"><v-btn variant="tonal" height="40" :loading="isLoadingMore" @click="loadMore">Show older activity</v-btn></div>
  </div>
</template>

<style scoped>
/* What someone is reading is kept in its place by the page itself, because not every browser does it. */
.page {
  overflow-anchor: none;
}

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
  margin: 0 4px 10px;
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

.day,
.row {
  display: grid;
  grid-template-columns: minmax(0, 1fr);
  grid-template-rows: 1fr;
}

.day:not(:last-child) > * {
  padding-bottom: 26px;
}

.row {
  isolation: isolate;
  position: relative;
}

.row:not(:last-child) > * {
  border-bottom: 1px solid var(--line);
}

/* A new entry makes room for itself and pops in, and lights up for a moment. */
.pop-enter-active {
  transition: grid-template-rows 0.45s cubic-bezier(0.2, 0.8, 0.2, 1);
}

.pop-enter-active > *,
.pop-leave-active > * {
  min-height: 0;
  overflow: hidden;
}

.pop-enter-active > * {
  transition:
    opacity 0.3s ease 0.08s,
    transform 0.55s cubic-bezier(0.3, 1.5, 0.5, 1) 0.05s;
}

.pop-enter-from,
.pop-leave-to {
  grid-template-rows: 0fr;
}

.pop-enter-from > * {
  opacity: 0;
  transform: translateY(-18px) scale(0.96);
}

.row.pop-enter-active::before {
  animation: light-up 2.2s ease-out both;
  background: var(--accent);
  border-radius: 10px;
  content: '';
  inset: 4px -12px;
  position: absolute;
  z-index: -1;
}

@keyframes light-up {
  from,
  to {
    opacity: 0;
  }

  18% {
    opacity: 0.2;
  }
}

.pop-leave-to {
  opacity: 0;
}

.pop-leave-active {
  transition:
    grid-template-rows 0.3s ease,
    opacity 0.2s ease;
}
</style>
