<script setup lang="ts">
import { mdiCheckCircle, mdiCheckCircleOutline } from '@mdi/js'
import { computed } from 'vue'
import type { Kind, Watcher } from '@/api'
import { formatShortAgo } from '@/format'

const props = defineProps<{ watcher: Watcher; kind: Kind; episodeCount: number }>()
const share = computed(() => (props.kind === 'Movie' ? (props.watcher.completed ? 100 : props.watcher.bestPercent) : Math.min(100, (props.watcher.completed / Math.max(1, props.episodeCount)) * 100)))
</script>

<template>
  <div class="watcher">
    <span class="truncate">{{ watcher.user }}</span>
    <span class="meter"><span :style="{ width: `${share}%` }" /></span>
    <span class="num progress">
      <v-icon v-if="watcher.onlyMarked && kind === 'Movie'" :icon="mdiCheckCircleOutline" size="14" class="soft" aria-label="Marked as watched" title="Marked as watched, without playing it" />
      <template v-else-if="kind === 'Series'">{{ watcher.completed }}/{{ episodeCount }}</template>
      <v-icon v-else-if="watcher.completed" :icon="mdiCheckCircle" title="Watched to the end" size="14" color="success" aria-label="Watched to the end" />
      <template v-else>{{ watcher.bestPercent }}%</template>
    </span>
    <span class="soft truncate">{{ formatShortAgo(watcher.lastWatchedAt) }}</span>
  </div>
</template>

<style scoped>
.watcher {
  align-items: center;
  display: grid;
  font-size: 0.8125rem;
  gap: 6px;
  grid-template-columns: minmax(50px, 1fr) 26px 50px 76px;
  line-height: 20px;
}

.meter {
  background: var(--mark-track);
  border-radius: 3px;
  height: 5px;
  overflow: hidden;
}

.meter span {
  background: var(--mark);
  border-radius: 3px;
  display: block;
  height: 100%;
}
</style>
