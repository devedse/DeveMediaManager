<script setup lang="ts">
import { computed, ref } from 'vue'
import { formatSize } from '@/format'
import ChartTip from './ChartTip.vue'

export interface Month {
  key: string
  /** Short, below the column. */
  label: string
  title: string
  bytes: number
  parts: { title: string; bytes: number }[]
}

/** A column per month. What a month is made of shows when you point at it. */
const props = defineProps<{ months: Month[]; name: string }>()
const highest = computed(() => Math.max(1, ...props.months.map((month) => month.bytes)))
const tip = ref<{ month: Month; x: number; y: number } | null>(null)

function show(event: Event, month: Month) {
  const box = (event.currentTarget as HTMLElement).getBoundingClientRect()
  tip.value = { month, x: box.left + box.width / 2, y: box.top }
}
</script>

<template>
  <div class="months" role="list" :aria-label="name" @mouseleave="tip = null">
    <div v-for="month in months" :key="month.key" class="month" role="listitem" tabindex="0" :aria-label="`${month.title}: ${formatSize(month.bytes)}`" @mouseenter="show($event, month)" @focus="show($event, month)" @blur="tip = null">
      <span class="space"><span class="column" :class="{ empty: month.bytes === 0 }" :style="{ height: month.bytes === 0 ? '2px' : `max(4px, ${(month.bytes / highest) * 100}%)` }" /></span>
      <span class="label" aria-hidden="true">{{ month.label }}</span>
    </div>
    <ChartTip v-if="tip" :x="tip.x" :y="tip.y">
      <strong>{{ formatSize(tip.month.bytes) }}</strong>{{ tip.month.title }}
      <span v-for="part in tip.month.parts" :key="part.title" class="d-flex justify-space-between ga-4 small"><span>{{ part.title }}</span><span class="num">{{ formatSize(part.bytes) }}</span></span>
    </ChartTip>
  </div>
</template>

<style scoped>
.months {
  display: flex;
  height: 100%;
}

.month {
  border-radius: 6px;
  display: flex;
  flex: 1 1 0;
  flex-direction: column;
  gap: 5px;
  min-width: 0;
  outline: none;
  padding: 4px 2px 0;
}

.month:hover,
.month:focus-visible {
  background: var(--raised);
}

.space {
  align-items: end;
  border-bottom: 1px solid var(--line-strong);
  display: flex;
  flex: 1 1 0;
  justify-content: center;
}

.column {
  background: var(--mark);
  border-radius: 4px 4px 0 0;
  max-width: 24px;
  width: 80%;
}

.column.empty {
  background: var(--mark-muted);
}

.label {
  color: var(--ink-soft);
  font-size: 0.6875rem;
  text-align: center;
}
</style>
