<script setup lang="ts">
import { computed, ref } from 'vue'
import { plural } from '@/format'
import { positionOf, valueAt, type Range, type Slider } from '@/library/filters'
import RangeFields from './RangeFields.vue'

/** A range slider with a chart above it of how many titles there are. The exact values can be typed as well. */
const props = defineProps<{ slider: Slider; counts: number[] }>()
const model = defineModel<Range | undefined>({ required: true })

const isOpen = ref(false)
const last = computed(() => props.slider.points.length - 1)
const positions = computed<[number, number]>(() => {
  const [from, to] = model.value ?? [null, null]
  return [from === null ? 0 : positionOf(props.slider, from), to === null ? last.value : positionOf(props.slider, to)]
})
const highest = computed(() => Math.max(1, ...props.counts))
const text = computed(() => (model.value ? props.slider.describe(...model.value) : 'Any'))
const isIn = (bar: number) => (props.slider.isCount ? bar >= positions.value[0] && bar <= positions.value[1] : bar + 1 > positions.value[0] && bar < positions.value[1])

function describeBar(bar: number) {
  const { points, isCount, describe } = props.slider
  const [from, to] = [points[bar]!, isCount ? points[bar]! : points[bar + 1]!]
  return `${to === Infinity ? 'Never' : describe(from, to)}: ${plural(props.counts[bar]!, 'title')}`
}

/** Only an end that really moved gets a new value, so the other one keeps what was typed. */
function move(value: number[]) {
  const [from, to] = model.value ?? [null, null]
  const start = value[0] === positions.value[0] ? from : value[0]! <= 0 ? null : valueAt(props.slider, value[0]!)
  const end = value[1] === positions.value[1] ? to : value[1]! >= last.value ? null : valueAt(props.slider, value[1]!)
  model.value = start === null && end === null ? undefined : [start, end]
}
</script>

<template>
  <div class="histogram-slider">
    <v-menu v-model="isOpen" :close-on-content-click="false" location="bottom end">
      <template #activator="{ props: activator }">
        <button type="button" class="head" v-bind="activator" :title="`Type the exact values for ${slider.title.toLowerCase()}`">
          <span class="title">{{ slider.title }}</span>
          <span class="small truncate" :class="model ? 'chosen' : 'soft'">{{ text }}</span>
        </button>
      </template>
      <v-card width="300" class="pa-4"><RangeFields v-model="model" :slider="slider" @close="isOpen = false" /></v-card>
    </v-menu>
    <div class="bars" aria-hidden="true">
      <div v-for="(count, i) in counts" :key="i" class="slot" :title="describeBar(i)">
        <div class="bar" :class="{ off: !isIn(i) }" :style="{ height: count === 0 ? '0' : `${Math.max(6, (count / highest) * 100)}%` }" />
      </div>
    </div>
    <v-range-slider :model-value="positions" :min="0" :max="last" :step="slider.isCount ? 1 : 0.1" :aria-label="slider.title" :start-thumb-aria-label="`${slider.title}, from`" :end-thumb-aria-label="`${slider.title}, to`" color="mark" density="compact" hide-details thumb-size="16" track-size="3" class="slider" @update:model-value="move" />
  </div>
</template>

<style scoped>
.head {
  align-items: baseline;
  border-radius: 6px;
  display: flex;
  gap: 10px;
  justify-content: space-between;
  text-align: start;
  width: 100%;
}

.head:hover .small,
.head:focus-visible .small {
  text-decoration: underline;
  text-underline-offset: 3px;
}

.title {
  flex: none;
  font-size: 0.875rem;
  font-weight: 600;
}

.chosen {
  color: var(--accent);
  font-weight: 600;
}

.bars {
  align-items: end;
  display: flex;
  height: 42px;
  margin: 4px 8px -10px;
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
  max-width: 26px;
  transition: height 0.2s ease, background-color 0.2s ease;
  width: 100%;
}

.bar.off {
  background: var(--mark-muted);
}

/* The slider is as wide as the bars. For counts it starts and ends in the middle of the first and last bar. */
.slider {
  margin-inline: calc((100% - 16px) * v-bind("slider.isCount ? 0.5 / counts.length : 0"));
}

.slider :deep(.v-slider-track) {
  cursor: pointer;
}
</style>
