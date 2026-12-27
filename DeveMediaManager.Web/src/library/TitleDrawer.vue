<script setup lang="ts">
import { mdiClose, mdiImageOffOutline, mdiOpenInNew, mdiShieldCheckOutline, mdiShieldOffOutline, mdiTrashCanOutline } from '@mdi/js'
import { computed, ref, watch } from 'vue'
import { api, type Kind, type LibraryItem, type Play } from '@/api'
import TitleTimeline from '@/charts/TitleTimeline.vue'
import PlaceHolder from '@/components/PlaceHolder.vue'
import ScrollBars from '@/components/ScrollBars.vue'
import { formatAgo, formatDate, formatDuration, formatEpisodes, formatRuntime, formatSize, formatTime, plural } from '@/format'
import { notifyError } from '@/state'
import { describeUncertain, resolutionText, statusText } from './filters'

/** Everything that is known about one title. */
const props = defineProps<{ kind: Kind; minimumPercent: number; isKept: (item: LibraryItem) => boolean; going: Map<number, string> }>()
const item = defineModel<LibraryItem | null>({ required: true })
defineEmits<{ remove: [item: LibraryItem, seasons: number[]]; exclude: [item: LibraryItem]; include: [item: LibraryItem] }>()

const plays = ref<Play[] | null>(null)
const showAllPlays = ref(false)
const seasons = ref<number[]>([])
const now = new Date()

watch(item, async (value, old) => {
  if (value?.id !== old?.id) {
    plays.value = null
    showAllPlays.value = false
    seasons.value = []
  }
  if (!value) return
  try {
    const loaded = await api.plays(value.id)
    if (item.value?.id === value.id) plays.value = loaded
  } catch (error) {
    notifyError(error)
  }
})

const isExcluded = computed(() => item.value !== null && props.isKept(item.value))
const isGoing = computed(() => item.value !== null && props.going.has(item.value.id))
const chosenSeasons = computed(() => item.value?.seasons.filter((season) => seasons.value.includes(season.number)) ?? [])
const chosenSize = computed(() => chosenSeasons.value.reduce((sum, season) => sum + season.sizeBytes, 0))

const facts = computed(() => {
  const value = item.value
  if (!value) return []
  const list: [string, string | null | undefined][] = [
    ['Size', formatSize(value.sizeBytes)],
    ['Last watched', value.lastWatchedAt ? formatAgo(value.lastWatchedAt) : 'Never'],
    ['Added', value.addedAt ? formatDate(value.addedAt) : 'Unknown'],
    ['Newest episode', props.kind === 'Series' && value.newestEpisodeAt ? formatDate(value.newestEpisodeAt) : null],
    ['Episodes on disk', props.kind === 'Series' ? `${value.episodeFileCount} of ${value.episodeCount}` : null],
    ['Quality', value.quality ?? (value.resolution ? resolutionText(value.resolution) : null)],
    ['Video codec', value.videoCodec],
    ['Rating', value.rating?.toFixed(1)],
    ['Runtime', value.runtimeMinutes ? formatRuntime(value.runtimeMinutes) : null],
    ['Age rating', value.certification],
    ['Status', value.status ? statusText(value.status) : null],
    ['Monitored', value.monitored === null ? null : value.monitored ? 'Yes' : 'No'],
    [props.kind === 'Series' ? 'Network' : 'Studio', value.studio],
    ['Genres', value.genres.join(', ')],
    ['Languages', value.languages.join(', ')],
    ['Tags', value.tags.join(', ')],
    ['Plex library', value.library],
    ['Service', value.server],
  ]
  return list.filter((fact): fact is [string, string] => !!fact[1])
})

const links = computed(() => {
  const value = item.value
  if (!value) return []
  const list: [string, string | null][] = [
    ['TMDB', value.tmdbId ? `https://www.themoviedb.org/${props.kind === 'Movie' ? 'movie' : 'tv'}/${value.tmdbId}` : null],
    ['IMDb', value.imdbId ? `https://www.imdb.com/title/${value.imdbId}/` : null],
    ['TheTVDB', value.tvdbId && props.kind === 'Series' ? `https://www.thetvdb.com/dereferrer/series/${value.tvdbId}` : null],
  ]
  return list.filter((link): link is [string, string] => link[1] !== null)
})

const marks = computed(() => (item.value?.addedAt ? [{ at: item.value.addedAt, label: 'Added' }] : []))
const largestSeason = computed(() => Math.max(1, ...(item.value?.seasons.map((season) => season.sizeBytes) ?? [])))
const newestFirst = computed(() => [...(plays.value ?? [])].reverse())
const progress = (user: string, season: number) => item.value?.watchers.find((watcher) => watcher.user === user)?.seasons.find((watched) => watched.number === season)
const seasonsText = (seasons: number[]) => (seasons.length === 0 ? '' : seasons.length === 1 ? (seasons[0] === 0 ? 'Specials' : `Season ${seasons[0]}`) : `Seasons ${seasons.join(', ')}`)
</script>

<template>
  <v-navigation-drawer :model-value="item !== null" location="right" temporary width="760" class="drawer" @update:model-value="(open: boolean) => !open && (item = null)">
    <div v-if="item" class="whole">
      <div class="body">
        <div class="top">
          <img v-if="item.poster" :key="item.id" :src="api.posterUrl(item)" alt="" width="150" height="225" class="poster" />
          <span v-else class="poster none"><v-icon :icon="mdiImageOffOutline" size="36" /></span>
          <div class="text">
            <div class="d-flex ga-2">
              <h2>{{ item.title }} <span class="soft font-weight-regular">{{ item.year }}</span></h2>
              <v-btn :icon="mdiClose" variant="text" size="small" aria-label="Close" @click="item = null" />
            </div>
            <dl class="facts">
              <div v-for="[label, text] in facts" :key="label"><dt>{{ label }}</dt><dd>{{ text }}</dd></div>
            </dl>
          </div>
        </div>

        <div class="actions">
          <v-btn :prepend-icon="mdiTrashCanOutline" color="danger" height="40" :disabled="isExcluded || isGoing" @click="$emit('remove', item, [])">{{ isGoing ? going.get(item.id) : kind === 'Series' ? 'Remove series' : 'Remove' }}</v-btn>
          <v-btn v-if="isExcluded" :prepend-icon="mdiShieldOffOutline" variant="tonal" height="40" @click="$emit('include', item)">Stop excluding</v-btn>
          <v-btn v-else :prepend-icon="mdiShieldCheckOutline" variant="tonal" height="40" title="Rules skip excluded titles, and they can't be removed manually" @click="$emit('exclude', item)">Exclude</v-btn>
          <span v-if="isExcluded" class="small soft">Excluded titles can't be removed.</span>
        </div>

        <div v-if="links.length" class="d-flex flex-wrap ga-2">
          <v-btn v-for="[name, url] in links" :key="name" :href="url" target="_blank" rel="noopener noreferrer" :append-icon="mdiOpenInNew" variant="tonal" size="small" height="32">{{ name }}</v-btn>
        </div>
        <div v-if="item.path" class="path">{{ item.path }}</div>

        <section>
          <h3>Requests</h3>
          <p v-if="item.requests.length === 0" class="soft">Nobody requested this.</p>
          <ul v-else>
            <li v-for="(request, i) in item.requests" :key="i"><strong>{{ request.user }}</strong> <span class="soft">on {{ formatDate(request.requestedAt) }}</span><template v-if="request.seasons.length">: {{ seasonsText(request.seasons) }}</template></li>
          </ul>
        </section>

        <section>
          <h3>Watched in the last 12 months</h3>
          <p v-if="item.doubt" class="soft mb-2">{{ describeUncertain([item], kind, 1)[0] }}</p>
          <p v-if="item.watchers.length === 0 && !item.doubt" class="soft">Nobody has watched this.</p>
          <TitleTimeline v-else-if="plays && item.watchers.length > 0" :plays="plays.filter((play) => play.counts)" :marks="marks" :now="now" />
          <PlaceHolder v-else-if="item.watchers.length > 0" :height="item.watchers.length * 35 + 56" />
        </section>

        <section v-if="kind === 'Series'">
          <h3>Seasons</h3>
          <div class="scroller-box">
            <div class="scroller">
              <table class="table">
                <thead>
                  <tr><th class="pick"><span class="d-sr-only">Select</span></th><th>Season</th><th>Size</th><th>Episodes</th><th v-for="watcher in item.watchers" :key="watcher.user">{{ watcher.user }}</th></tr>
                </thead>
                <tbody>
                  <tr v-for="season in item.seasons" :key="season.number">
                    <td class="pick"><v-checkbox-btn v-model="seasons" :value="season.number" density="compact" color="accent" :disabled="isExcluded || isGoing || season.episodeFileCount === 0" :aria-label="season.number === 0 ? 'Select the specials' : `Select season ${season.number}`" /></td>
                    <td class="text-no-wrap">{{ season.number === 0 ? 'Specials' : season.number }}</td>
                    <td>
                      <span class="d-flex align-center ga-2 text-no-wrap"><span class="bar" :style="{ width: `${(season.sizeBytes / largestSeason) * 56}px` }" /><span class="num">{{ formatSize(season.sizeBytes) }}</span></span>
                    </td>
                    <td class="num">{{ season.episodeFileCount }}</td>
                    <td v-for="watcher in item.watchers" :key="watcher.user">
                      <span v-if="!progress(watcher.user, season.number)" class="soft">–</span>
                      <span v-else class="d-block text-no-wrap" :title="`Last watched ${formatDate(progress(watcher.user, season.number)!.lastWatchedAt)}`">
                        <span class="num">{{ progress(watcher.user, season.number)!.completed }}/{{ season.episodeFileCount }}</span>
                        <span v-if="progress(watcher.user, season.number)!.completedGone" class="small soft"> +{{ progress(watcher.user, season.number)!.completedGone }} deleted</span>
                        <span class="meter"><span :style="{ width: `${Math.min(100, (progress(watcher.user, season.number)!.completed / Math.max(1, season.episodeFileCount)) * 100)}%` }" /></span>
                      </span>
                    </td>
                  </tr>
                </tbody>
              </table>
            </div>
            <ScrollBars />
          </div>
          <div class="d-flex align-center flex-wrap ga-3 mt-3">
            <v-btn :prepend-icon="mdiTrashCanOutline" variant="tonal" height="40" :disabled="chosenSeasons.length === 0 || isExcluded || isGoing" @click="$emit('remove', item, seasons)">{{ chosenSeasons.length === 0 ? 'Remove seasons' : `Remove ${plural(chosenSeasons.length, 'season')}, ${formatSize(chosenSize)}` }}</v-btn>
            <span class="small soft">Select seasons to remove. Sonarr stops monitoring them, so they aren't downloaded again.</span>
          </div>
          <p v-if="item.watchers.some((watcher) => watcher.completedGone)" class="small soft mt-2">“Deleted” episodes were watched, but are no longer on disk.</p>
        </section>

        <section v-if="plays?.length">
          <v-btn v-if="!showAllPlays" variant="tonal" height="40" @click="showAllPlays = true">Show {{ plays.length === 1 ? 'the play' : `all ${plural(plays.length, 'play')}` }}</v-btn>
          <template v-else>
            <h3>All plays</h3>
            <div class="scroller-box">
              <div class="scroller">
                <table class="table">
                  <thead>
                    <tr><th>When</th><th>Who</th><th v-if="kind === 'Series'">Episode</th><th class="text-end">Watched</th><th class="text-end">Until</th></tr>
                  </thead>
                  <tbody>
                    <tr v-for="(play, i) in newestFirst" :key="i" :class="{ soft: !play.counts }">
                      <td class="text-no-wrap">{{ formatDate(play.at) }} <span class="soft">{{ formatTime(play.at) }}</span></td>
                      <td>{{ play.user }}</td>
                      <td v-if="kind === 'Series'">{{ formatEpisodes([play]) }} <span class="soft">{{ play.episodeTitle }}</span></td>
                      <td v-if="play.isMarked" class="text-end" colspan="2">Marked as watched</td>
                      <template v-else>
                        <td class="text-end num text-no-wrap">{{ formatDuration(play.minutes) }}</td>
                        <td class="text-end num text-no-wrap">{{ play.percent }}%<span v-if="!play.counts" class="d-block small">too short to count</span></td>
                      </template>
                    </tr>
                  </tbody>
                </table>
              </div>
              <ScrollBars />
            </div>
            <p v-if="plays.some((play) => !play.counts)" class="small soft mt-2">Only plays of at least {{ minimumPercent }}% count as watched. You can change this in the settings of this page.</p>
          </template>
        </section>
      </div>
      <ScrollBars />
    </div>
  </v-navigation-drawer>
</template>

<style scoped>
.drawer {
  background: var(--panel) !important;
  max-width: 100%;
}

.whole {
  height: 100%;
  position: relative;
}

.body {
  align-content: start;
  display: grid;
  gap: 24px;
  grid-template-columns: minmax(0, 1fr);
  height: 100%;
  overflow-y: auto;
  padding: 28px;
}

.top {
  display: flex;
  gap: 24px;
}

.text {
  flex: 1 1 0;
  min-width: 0;
}

.poster {
  background: var(--raised);
  border-radius: 10px;
  flex: none;
  object-fit: cover;
}

.none {
  align-items: center;
  color: var(--ink-soft);
  display: flex;
  height: 225px;
  justify-content: center;
  width: 150px;
}

h2 {
  flex-grow: 1;
  font-size: 1.5rem;
  font-weight: 700;
  letter-spacing: -0.015em;
  line-height: 1.3;
  margin-bottom: 14px;
}

h3 {
  font-size: 1.0625rem;
  font-weight: 650;
  margin-bottom: 8px;
}

ul {
  list-style: none;
}

.actions {
  align-items: center;
  display: flex;
  flex-wrap: wrap;
  gap: 12px;
}

.table .pick {
  padding: 0;
  width: 40px;
}

.bar {
  background: var(--mark);
  border-radius: 0 4px 4px 0;
  height: 8px;
  min-width: 2px;
}

.meter {
  background: var(--mark-track);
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

@media (max-width: 700px) {
  .body {
    padding: 18px;
  }

  .top {
    gap: 16px;
  }

  .poster {
    height: 126px;
    width: 84px;
  }

  h2 {
    font-size: 1.25rem;
  }
}
</style>
