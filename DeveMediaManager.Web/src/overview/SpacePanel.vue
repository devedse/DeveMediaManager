<script setup lang="ts">
import { mdiChevronRight, mdiHarddisk } from '@mdi/js'
import { computed, shallowRef, watch } from 'vue'
import { api, type ActivityKind, type Kind, type Space } from '@/api'
import MonthColumns from '@/charts/MonthColumns.vue'
import ModeBadge from '@/components/ModeBadge.vue'
import PlaceHolder from '@/components/PlaceHolder.vue'
import { formatNumber, formatSize, plural } from '@/format'
import { applyFilters, prepare, readFilters } from '@/library/filters'
import { readKept } from '@/library/rules'
import type { LibraryStore } from '@/library/store'
import { features, isOn, jobs, notifyError, sync } from '@/state'

/** How full the disk is, what can go right now, and what came back so far. Always as high, so nothing moves when it is loaded. */
const props = defineProps<{ kinds: { kind: Kind; key: string; store: LibraryStore }[]; isLoaded: boolean }>()
const space = shallowRef<Space | null>(null)
const now = new Date()
watch(() => [sync.version, jobs.value.length > 0], () => api.space().then((value) => (space.value = value), notifyError), { immediate: true })

const used = computed(() => (space.value ? space.value.totalBytes - space.value.freeBytes : 0))
const usedShare = computed(() => (space.value?.totalBytes ? used.value / space.value.totalBytes : 0))

const rules = computed(() =>
  props.kinds.flatMap(({ kind, key, store }) => {
    const { isKeptFrom } = readKept(store.kept.value)
    return store.rules.value.map((rule) => {
      const found = applyFilters(prepare(kind, (store.library.value?.items ?? []).filter((item) => !isKeptFrom(item, rule.id)), now), readFilters(rule.filters, kind))
      return { key: `rule-${rule.id}`, title: rule.name, note: found.items.length === 0 ? 'Nothing' : kind === 'Movie' ? plural(found.items.length, 'movie') : plural(found.items.length, 'series', 'series'), bytes: found.sizeBytes, mode: rule.mode, isPaused: rule.pausedBecause !== null, to: { path: `/${key}`, query: { rule: String(rule.id) } } }
    })
  }),
)
const what: Record<string, string> = { torrents: 'torrent', leftovers: 'leftover', duplicates: 'file' }
const rows = computed(() => [
  ...rules.value,
  ...(space.value?.ready ?? []).map((ready) => ({ key: ready.feature, title: features[ready.feature]!.name, note: ready.count === 0 ? 'Nothing' : plural(ready.count, what[ready.feature]!), bytes: ready.bytes, mode: ready.isAuto ? ('Auto' as const) : ('Manual' as const), isPaused: !!features[ready.feature]!.pausedBecause, to: { path: `/${ready.feature}` } })),
])
const withoutRules = computed(() => props.kinds.filter(({ key, store }) => isOn(key) && store.rules.value.length === 0))

const kindNames: Partial<Record<ActivityKind, string>> = { Titles: 'Movies and series', Torrents: 'Torrents', Leftovers: 'Leftovers', Duplicates: 'Duplicates' }
const months = computed(() =>
  Array.from({ length: 12 }, (_, i) => {
    const date = new Date(now.getFullYear(), now.getMonth() - 11 + i, 1)
    const parts = (space.value?.freed ?? []).filter((freed) => freed.year === date.getFullYear() && freed.month === date.getMonth() + 1)
    return {
      key: `${date.getFullYear()}-${date.getMonth()}`,
      label: date.toLocaleDateString('en-GB', { month: 'narrow' }),
      title: date.toLocaleDateString('en-GB', { month: 'long', year: 'numeric' }),
      bytes: parts.reduce((sum, part) => sum + part.bytes, 0),
      parts: parts.map((part) => ({ title: kindNames[part.kind] ?? part.kind, bytes: part.bytes })),
    }
  }),
)
</script>

<template>
  <div class="space">
    <section class="panel disk">
      <h2>Disk</h2>
      <template v-if="space?.hasMedia">
        <div class="value">{{ formatSize(space.freeBytes) }} <span class="unit soft">free</span></div>
        <div class="meter" role="meter" aria-label="Used space" :aria-valuenow="Math.round(usedShare * 100)" aria-valuemin="0" aria-valuemax="100"><span :style="{ width: `${usedShare * 100}%` }" :class="{ full: usedShare > 0.9 }" /></div>
        <div class="small soft num">{{ formatSize(used) }} of {{ formatSize(space.totalBytes) }} used, {{ formatNumber(Math.round(usedShare * 100)) }}%</div>
      </template>
      <template v-else-if="space">
        <p class="small soft"><v-icon :icon="mdiHarddisk" size="18" class="mr-1" />The app can't see your files yet. Connect your media folder to see how full the disk is, and to clean up torrents, leftovers and duplicates.</p>
        <router-link to="/settings/folders" class="font-weight-bold">Show me how</router-link>
      </template>
      <template v-else><div class="value"><PlaceHolder :width="130" /></div><PlaceHolder height="10px" /></template>
    </section>

    <section class="panel ready">
      <h2>What can go now</h2>
      <div v-if="space && isLoaded" class="rows">
        <router-link v-for="row in rows" :key="row.key" :to="row.to">
          <span class="name"><span class="truncate font-weight-bold">{{ row.title }}</span><ModeBadge :mode="row.mode" :is-paused="row.isPaused" /></span>
          <span class="small soft note">{{ row.note }}</span>
          <span class="num font-weight-bold size">{{ row.bytes ? formatSize(row.bytes) : '–' }}</span>
          <v-icon :icon="mdiChevronRight" size="18" class="soft" />
        </router-link>
        <p v-if="withoutRules.length > 0" class="small soft hint">Make a rule on {{ withoutRules.map(({ key }) => features[key]!.name).join(' or ') }} to see here what nobody watches anymore.</p>
      </div>
      <div v-else class="rows"><div v-for="i in 4" :key="i" class="loading"><PlaceHolder height="18px" /></div></div>
    </section>

    <section class="panel freed">
      <h2>Given back</h2>
      <template v-if="space">
        <div class="value">{{ formatSize(space.freedBytes) }} <span class="unit soft">so far</span></div>
        <div class="chart"><MonthColumns v-if="space.freedBytes > 0" :months="months" name="Given back per month" /><p v-else class="small soft">Nothing was removed yet. Every month gets a column here.</p></div>
      </template>
      <template v-else><div class="value"><PlaceHolder :width="130" /></div><div class="chart"><PlaceHolder height="100%" /></div></template>
    </section>
  </div>
</template>

<style scoped>
.space {
  display: grid;
  gap: 20px;
  grid-template-columns: minmax(0, 1fr) minmax(0, 1.9fr) minmax(0, 1fr);
  margin-top: 20px;
}

.panel {
  display: flex;
  flex-direction: column;
  height: 296px; /* Room for six things that can go. With more it scrolls. */
  overflow: hidden;
}

h2 {
  font-size: 1.0625rem;
  font-weight: 650;
  margin-bottom: 6px;
}

.value {
  font-size: 2.125rem;
  font-weight: 700;
  letter-spacing: -0.025em;
  line-height: 1.35;
}

.unit {
  font-size: 1rem;
  font-weight: 500;
  letter-spacing: 0;
}

.meter {
  background: var(--raised);
  border-radius: 6px;
  height: 12px;
  margin: 22px 0 10px;
  overflow: hidden;
}

.meter > span {
  background: var(--mark);
  border-radius: 6px;
  display: block;
  height: 100%;
}

.meter > .full {
  background: rgb(var(--v-theme-warning));
}

.rows {
  flex: 1 1 0;
  margin: 0 -10px -8px;
  overflow-y: auto;
  scrollbar-width: thin;
}

.rows > a {
  align-items: center;
  border-radius: 8px;
  color: inherit;
  display: grid;
  gap: 0 12px;
  grid-template-columns: minmax(0, 1fr) auto 76px 18px;
  height: 36px;
  padding: 0 10px;
  text-decoration: none;
}

.rows > a:hover,
.rows > a:focus-visible {
  background: var(--raised);
  outline: none;
}

.name {
  align-items: center;
  display: flex;
  gap: 10px;
  min-width: 0;
}

.size {
  text-align: end;
}

.hint,
.loading {
  padding: 10px;
}

.chart {
  flex: 1 1 0;
  margin-top: 10px;
  min-height: 0;
}

@media (max-width: 1144px) {
  .space {
    grid-template-columns: minmax(0, 1fr) minmax(0, 1fr);
  }

  .ready {
    grid-column: 1 / -1;
    grid-row: 1;
  }
}

@media (max-width: 700px) {
  .space {
    grid-template-columns: minmax(0, 1fr);
  }

  .ready {
    grid-row: auto;
  }

  .note {
    display: none;
  }

  .rows > a {
    grid-template-columns: minmax(0, 1fr) 76px 18px;
  }
}
</style>
