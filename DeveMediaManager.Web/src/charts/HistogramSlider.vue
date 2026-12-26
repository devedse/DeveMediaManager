<script setup lang="ts">
import { computed } from 'vue'
import type { Range } from '@/library/filters'

/** A range slider with, above every position, how many titles there are. */
const props = defineProps<{ title: string; labels: string[]; counts: number[]; describe: (from: string, to: string, isOpenStart: boolean, isOpenEnd: boolean) => string }>()
const model = defineModel<Range | null>({ required: true })

const last = computed(() => props.labels.length - 1)
const range = computed<Range>(() => model.value ?? [0, last.value])
const highest = computed(() => Math.max(1, ...props.counts))

const text = computed(() => {
  const [from, to] = range.value
  return model.value === null ? 'Any' : props.describe(props.labels[from]!, props.labels[to]!, from === 0, to === last.value)
})

function update(value: number[]) {
  const [from, to] = value as Range
  model.value = from === 0 && to === last.value ? null : [from, to]
}
</script>

<template>
  <div class="histogram-slider">
    <div class="d-flex justify-space-between ga-2 mb-1">
      <span class="small font-weight-medium flex-shrink-0">{{ title }}</span>
      <span class="small soft truncate">{{ text }}</span>
    </div>
    <div class="bars" aria-hidden="true">
      <div v-for="(count, i) in counts" :key="i" class="slot" :title="`${labels[i]}: ${count}`">
        <div class="bar" :class="{ off: i < range[0] || i > range[1] }" :style="{ height: count === 0 ? '0' : `${Math.max(6, (count / highest) * 100)}%` }" />
      </div>
    </div>
    <v-range-slider
      :model-value="range"
      :min="0"
      :max="last"
      :step="1"
      :aria-label="title"
      color="primary"
      density="compact"
      hide-details
      thumb-size="16"
      track-size="3"
      @update:model-value="update"
    />
  </div>
</template>

<style scoped>
.bars {
  align-items: end;
  display: flex;
  height: 40px;
  margin-bottom: -10px;
}

.slot {
  align-items: end;
  display: flex;
  flex: 1 1 0;
  height: 100%;
  padding: 0 1px;
}

.bar {
  background: var(--mark);
  border-radius: 3px 3px 0 0;
  margin: 0 auto;
  max-width: 24px;
  transition: height 0.2s ease, background-color 0.2s ease;
  width: 100%;
}

.bar.off {
  background: var(--mark-muted);
}

/* The slider starts and ends in the middle of the first and last bar. */
.histogram-slider :deep(.v-slider.v-input--horizontal) {
  margin-inline: calc(50% / v-bind('labels.length') - 8px);
}
</style>
