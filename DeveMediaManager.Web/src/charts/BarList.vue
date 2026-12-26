<script setup lang="ts">
import { computed } from 'vue'

export interface Bar {
  key: string
  label: string
  value: number
  /** The value as text, at the end of the bar. */
  text: string
  note?: string
  isMuted?: boolean
  isLink?: boolean
}

const props = defineProps<{ bars: Bar[] }>()
defineEmits<{ choose: [key: string] }>()
const highest = computed(() => Math.max(1, ...props.bars.map((bar) => bar.value)))
</script>

<template>
  <div class="bar-list">
    <component
      :is="bar.isLink ? 'button' : 'div'"
      v-for="bar in bars"
      :key="bar.key"
      class="item"
      :class="{ link: bar.isLink }"
      :type="bar.isLink ? 'button' : undefined"
      @click="bar.isLink && $emit('choose', bar.key)"
    >
      <span class="d-flex justify-space-between ga-3">
        <span class="truncate">{{ bar.label }}</span>
        <span class="flex-shrink-0 num"><span v-if="bar.note" class="soft mr-3">{{ bar.note }}</span>{{ bar.text }}</span>
      </span>
      <span class="track"><span class="fill" :class="{ muted: bar.isMuted }" :style="{ width: `${(bar.value / highest) * 100}%` }" /></span>
    </component>
  </div>
</template>

<style scoped>
.bar-list {
  display: grid;
  gap: 6px;
  grid-template-columns: minmax(0, 1fr);
}

.item {
  border-radius: 8px;
  display: block;
  font-size: 0.875rem;
  margin: 0 -8px;
  padding: 4px 8px 6px;
  text-align: start;
}

.link {
  cursor: pointer;
}

.link:hover,
.link:focus-visible {
  background: var(--raised);
  outline: none;
}

.track {
  display: block;
  height: 8px;
  margin-top: 5px;
}

.fill {
  background: var(--mark);
  border-radius: 0 4px 4px 0;
  display: block;
  height: 100%;
  transition: width 0.3s ease;
}

.fill.muted {
  background: var(--mark-muted);
}
</style>
