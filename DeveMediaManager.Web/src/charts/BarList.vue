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
      <span class="truncate label" :title="bar.label">{{ bar.label }}</span>
      <span class="num soft note">{{ bar.note }}</span>
      <span class="num">{{ bar.text }}</span>
      <span class="track"><span class="fill" :class="{ muted: bar.isMuted }" :style="{ width: `${(bar.value / highest) * 100}%` }" /></span>
    </component>
  </div>
</template>

<style scoped>
.bar-list {
  container-type: inline-size;
  display: grid;
  gap: 6px;
  grid-template-columns: minmax(0, 1fr);
}

.item {
  border-radius: 8px;
  display: grid;
  font-size: 0.875rem;
  gap: 5px 12px;
  grid-template-columns: minmax(0, 1fr) auto auto;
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
  align-self: center;
  grid-column: 1 / -1;
  height: 8px;
}

/* In a small panel the name has a line of its own with the value. All bars stay as wide, so they can be compared. */
@container (max-width: 380px) {
  .item {
    gap: 1px 12px;
    grid-template-columns: minmax(0, 1fr) 84px;
  }

  .item > .num:not(.note) {
    text-align: end;
  }

  .note {
    font-size: 0.8125rem;
    grid-area: 2 / 2;
    text-align: end;
    white-space: nowrap;
  }

  .track {
    grid-area: 2 / 1;
  }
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
