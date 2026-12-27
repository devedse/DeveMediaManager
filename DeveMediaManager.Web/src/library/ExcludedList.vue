<script setup lang="ts">
import { mdiMagnify, mdiShieldCheckOutline } from '@mdi/js'
import { computed, ref } from 'vue'
import type { KeptTitle, LibraryItem, TitleRule } from '@/api'
import EmptyState from '@/components/EmptyState.vue'
import ScrollBars from '@/components/ScrollBars.vue'
import { formatDate, formatSize, plural } from '@/format'
import { EVERY_RULE } from './rules'

/** Every title that is excluded, with a way back. */
const props = defineProps<{ kept: KeptTitle[]; rules: TitleRule[]; items: LibraryItem[]; busy: number | null }>()
defineEmits<{ undo: [entry: KeptTitle]; open: [item: LibraryItem] }>()

const search = ref('')
const byId = computed(() => new Map(props.items.map((item) => [item.id, item])))
const rows = computed(() =>
  props.kept
    .filter((entry) => entry.title.toLowerCase().includes(search.value.trim().toLowerCase()))
    .map((entry) => ({ entry, item: entry.itemIds.map((id) => byId.value.get(id)).find((found) => found), from: entry.ruleId === EVERY_RULE ? 'All rules' : `Only ${props.rules.find((rule) => rule.id === entry.ruleId)?.name ?? ''}` })),
)
</script>

<template>
  <EmptyState v-if="kept.length === 0" :icon="mdiShieldCheckOutline" title="No excluded titles" text="Select titles and choose Exclude to make one rule or all rules skip them. Titles excluded from all rules can't be removed manually either." />
  <section v-else class="panel excluded">
    <div class="head">
      <p class="soft">Rules skip {{ kept.length === 1 ? 'this title' : `these ${plural(kept.length, 'title')}` }}. Titles excluded from all rules can't be removed manually either.</p>
      <v-text-field v-model="search" :prepend-inner-icon="mdiMagnify" placeholder="Search" aria-label="Search excluded titles" clearable class="search" @click:clear="search = ''" />
    </div>
    <div class="rows-box">
      <div class="rows">
        <table class="table">
          <thead><tr><th>Title</th><th>Excluded from</th><th>By</th><th>Since</th><th class="text-end">Size</th><th /></tr></thead>
          <tbody>
            <tr v-for="{ entry, item, from } in rows" :key="entry.id">
              <td><button v-if="item" type="button" class="link" @click="$emit('open', item)">{{ entry.title }}</button><template v-else><strong>{{ entry.title }}</strong> <span class="small soft">not in your library</span></template></td>
              <td>{{ from }}</td>
              <td>{{ entry.keptBy }}</td>
              <td class="text-no-wrap">{{ formatDate(entry.keptAt) }}</td>
              <td class="text-end num text-no-wrap">{{ item ? formatSize(item.sizeBytes) : '–' }}</td>
              <td class="text-end"><v-btn variant="tonal" size="small" height="34" :loading="busy === entry.id" :aria-label="`Stop excluding ${entry.title}`" @click="$emit('undo', entry)">Stop excluding</v-btn></td>
            </tr>
          </tbody>
        </table>
      </div>
      <ScrollBars />
    </div>
    <p v-if="rows.length === 0" class="soft pt-4">No titles match your search.</p>
  </section>
</template>

<style scoped>
.excluded {
  display: flex;
  flex-direction: column;
  min-height: 0;
}

.rows-box {
  min-height: 0;
  position: relative;
}

.rows {
  height: 100%;
  overflow: auto;
  padding: 0 14px 12px 0;
}

th {
  background: var(--panel);
  position: sticky;
  top: 0;
  z-index: 1;
}

.head {
  align-items: center;
  display: flex;
  flex-wrap: wrap;
  gap: 12px 24px;
  justify-content: space-between;
  margin-bottom: 12px;
}

.head p {
  flex: 1 1 320px;
}

.search {
  flex: 0 1 300px;
}

td:last-child {
  padding-right: 0;
}
</style>
