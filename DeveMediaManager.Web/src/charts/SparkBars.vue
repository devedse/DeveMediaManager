<script setup lang="ts">
import { computed } from 'vue'
import { formatDuration } from '@/format'

/** Twelve small bars: how much was watched in each of the last months. */
const props = defineProps<{ minutes: number[] }>()
const highest = computed(() => Math.max(1, ...props.minutes))
const total = computed(() => props.minutes.reduce((a, b) => a + b, 0))
</script>

<template>
  <span v-if="total === 0" class="soft">–</span>
  <span v-else class="spark" :title="`${formatDuration(total)} in the last 12 months`">
    <span v-for="(value, i) in minutes" :key="i" :class="{ empty: value === 0 }" :style="{ height: value === 0 ? '2px' : `${Math.max(14, (value / highest) * 100)}%` }" />
  </span>
</template>

<style scoped>
.spark {
  align-items: end;
  display: inline-flex;
  gap: 2px;
  height: 28px;
  width: 108px;
}

.spark > span {
  background: var(--mark);
  border-radius: 2px 2px 0 0;
  flex: 1 1 0;
}

.spark > .empty {
  background: var(--mark-muted);
}
</style>
