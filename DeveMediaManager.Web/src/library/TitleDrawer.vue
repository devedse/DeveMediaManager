<script setup lang="ts">
import { mdiClose } from '@mdi/js'
import { computed, ref, watch } from 'vue'
import { api, type Kind, type LibraryItem, type Play } from '@/api'
import TitleTimeline from '@/charts/TitleTimeline.vue'
import { formatAgo, formatDate, formatDuration, formatEpisodes, formatSize, formatTime, plural } from '@/format'
import { notifyError } from '@/state'

/** Everything that is known about one title. */
const props = defineProps<{ kind: Kind }>()
const item = defineModel<LibraryItem | null>({ required: true })

const plays = ref<Play[]>([])
const showAllPlays = ref(false)
const now = new Date()

watch(item, async (value) => {
  plays.value = []
  showAllPlays.value = false
  if (!value) return
  try {
    const loaded = await api.plays(value.id)
    if (item.value?.id === value.id) plays.value = loaded
  } catch (error) {
    notifyError(error)
  }
})

const facts = computed(() => {
  const value = item.value
  if (!value) return []
  return [
    { label: 'Size', text: formatSize(value.sizeBytes) },
    { label: 'Last watched', text: value.lastWatchedAt ? formatAgo(value.lastWatchedAt) : 'Never' },
    { label: 'Added', text: value.addedAt ? formatDate(value.addedAt) : 'Unknown' },
    ...(props.kind === 'Series' ? [{ label: 'Episodes', text: String(value.episodeFileCount) }] : value.quality ? [{ label: 'Quality', text: value.quality }] : []),
  ]
})

const marks = computed(() => (item.value?.addedAt ? [{ at: item.value.addedAt, label: 'Added' }] : []))
const largestSeason = computed(() => Math.max(1, ...(item.value?.seasons.map((season) => season.sizeBytes) ?? [])))
const newestFirst = computed(() => [...plays.value].reverse())

function progress(user: string, seasonNumber: number) {
  return item.value?.watchers.find((watcher) => watcher.user === user)?.seasons.find((season) => season.number === seasonNumber)
}
</script>

<template>
  <v-navigation-drawer :model-value="item !== null" location="right" temporary width="720" class="drawer" @update:model-value="(open: boolean) => !open && (item = null)">
    <div v-if="item" class="pa-6">
      <div class="d-flex ga-5 mb-6">
        <img :key="item.id" :src="api.posterUrl(item.id)" alt="" width="120" height="180" class="poster" />
        <div class="flex-grow-1 min-width-0">
          <div class="d-flex ga-2">
            <h2 class="flex-grow-1">{{ item.title }} <span class="soft font-weight-regular">{{ item.year }}</span></h2>
            <v-btn :icon="mdiClose" variant="text" size="small" aria-label="Close" @click="item = null" />
          </div>
          <dl>
            <div v-for="fact in facts" :key="fact.label"><dt>{{ fact.label }}</dt><dd>{{ fact.text }}</dd></div>
          </dl>
          <p class="small mb-2">
            <template v-if="item.requests.length === 0"><span class="soft">Nobody requested this.</span></template>
            <span v-for="request in item.requests" v-else :key="request.user + request.requestedAt" class="d-block">Requested by <strong>{{ request.user }}</strong> <span class="soft">on {{ formatDate(request.requestedAt) }}</span></span>
          </p>
          <div class="path">{{ item.path }}</div>
        </div>
      </div>

      <section v-if="item.watchers.length > 0" class="mb-7">
        <div class="panel-title mb-3">Watched in the last 12 months</div>
        <TitleTimeline :plays="plays" :marks="marks" :now="now" />
      </section>
      <p v-else class="soft mb-7">Nobody has watched this.</p>

      <section v-if="kind === 'Series'" class="mb-7">
        <div class="panel-title mb-2">Seasons</div>
        <div class="scroller">
          <table>
            <thead>
              <tr><th>Season</th><th>Size</th><th v-for="watcher in item.watchers" :key="watcher.user">{{ watcher.user }}</th></tr>
            </thead>
            <tbody>
              <tr v-for="season in item.seasons" :key="season.number">
                <td class="text-no-wrap">{{ season.number === 0 ? 'Specials' : season.number }}</td>
                <td>
                  <span class="d-flex align-center ga-2 text-no-wrap"><span class="bar" :style="{ width: `${(season.sizeBytes / largestSeason) * 56}px` }" /><span class="num">{{ formatSize(season.sizeBytes) }}</span></span>
                </td>
                <td v-for="watcher in item.watchers" :key="watcher.user">
                  <span v-if="!progress(watcher.user, season.number)" class="soft">–</span>
                  <span v-else class="d-block text-no-wrap" :title="`Last watched ${formatDate(progress(watcher.user, season.number)!.lastWatchedAt)}`">
                    <span class="num">{{ progress(watcher.user, season.number)!.completed }}/{{ season.episodeFileCount }}</span>
                    <span class="meter"><span :style="{ width: `${Math.min(100, (progress(watcher.user, season.number)!.completed / Math.max(1, season.episodeFileCount)) * 100)}%` }" /></span>
                  </span>
                </td>
              </tr>
            </tbody>
          </table>
        </div>
      </section>

      <section v-if="plays.length > 0">
        <v-btn v-if="!showAllPlays" variant="tonal" @click="showAllPlays = true">Show {{ plays.length === 1 ? 'the play' : `all ${plural(plays.length, 'play')}` }}</v-btn>
        <template v-else>
          <div class="panel-title mb-2">All plays</div>
          <div class="scroller">
            <table>
              <thead>
                <tr><th>When</th><th>Who</th><th v-if="kind === 'Series'">Episode</th><th class="text-end">Watched</th><th class="text-end">Until</th></tr>
              </thead>
              <tbody>
                <tr v-for="(play, i) in newestFirst" :key="i">
                  <td class="text-no-wrap">{{ formatDate(play.at) }} <span class="soft">{{ formatTime(play.at) }}</span></td>
                  <td>{{ play.user }}</td>
                  <td v-if="kind === 'Series'">{{ formatEpisodes([play]) }} <span class="soft">{{ play.episodeTitle }}</span></td>
                  <td class="text-end num text-no-wrap">{{ formatDuration(play.minutes) }}</td>
                  <td class="text-end num">{{ play.percent }}%</td>
                </tr>
              </tbody>
            </table>
          </div>
        </template>
      </section>
    </div>
  </v-navigation-drawer>
</template>

<style scoped>
.drawer {
  max-width: 100vw;
}

.poster {
  background: var(--surface-raised);
  border-radius: 10px;
  flex: none;
  object-fit: cover;
}

.min-width-0 {
  min-width: 0;
}

h2 {
  font-size: 1.35rem;
  font-weight: 650;
  letter-spacing: -0.01em;
  line-height: 1.3;
}

dl {
  display: flex;
  flex-wrap: wrap;
  gap: 8px 28px;
  margin: 14px 0;
}

dt {
  color: var(--ink-soft);
  font-size: 0.75rem;
}

dd {
  font-weight: 600;
  margin: 0;
}

.scroller {
  overflow-x: auto;
}

table {
  border-collapse: collapse;
  font-size: 0.8125rem;
  width: 100%;
}

th {
  color: var(--ink-soft);
  font-weight: 500;
}

th:not(.text-end) {
  text-align: start;
}

th,
td {
  border-bottom: 1px solid var(--line);
  padding: 8px 14px 8px 0;
}

.bar {
  background: var(--mark);
  border-radius: 0 4px 4px 0;
  height: 8px;
  min-width: 2px;
}

.meter {
  background: #1d3553;
  border-radius: 2px;
  display: block;
  height: 4px;
  margin-top: 3px;
  max-width: 64px;
  overflow: hidden;
}

.meter span {
  background: var(--mark);
  display: block;
  height: 100%;
}
</style>
