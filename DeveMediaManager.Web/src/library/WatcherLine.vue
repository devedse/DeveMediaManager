<script setup lang="ts">
import { mdiCheckCircle } from '@mdi/js'
import { computed } from 'vue'
import type { Kind, Watcher } from '@/api'
import { formatAgo } from '@/format'

const props = defineProps<{ watcher: Watcher; kind: Kind; episodeCount: number }>()
const share = computed(() => (props.kind === 'Movie' ? (props.watcher.completed ? 100 : props.watcher.bestPercent) : Math.min(100, (props.watcher.completed / Math.max(1, props.episodeCount)) * 100)))
</script>

<template>
  <div class="watcher">
    <span class="truncate">{{ watcher.user }}</span>
    <span class="meter"><span :style="{ width: `${share}%` }" /></span>
    <span class="num progress">
      <template v-if="kind === 'Series'">{{ watcher.completed }}/{{ episodeCount }}</template>
      <v-icon v-else-if="watcher.completed" :icon="mdiCheckCircle" size="14" color="success" aria-label="Watched to the end" />
      <template v-else>{{ watcher.bestPercent }}%</template>
    </span>
    <span class="soft truncate">{{ formatAgo(watcher.lastWatchedAt) }}</span>
  </div>
</template>

<style scoped>
.watcher {
  align-items: center;
  display: grid;
  font-size: 0.8125rem;
  gap: 7px;
  grid-template-columns: minmax(44px, 1fr) 30px 46px 88px;
  line-height: 20px;
}

.meter {
  background: #1d3553;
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
