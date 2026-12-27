<script setup lang="ts">
import { computed, ref } from 'vue'
import ChartTip from '@/charts/ChartTip.vue'
import PlaceHolder from '@/components/PlaceHolder.vue'
import { formatSize, plural } from '@/format'

export interface Part {
  key: string
  title: string
  text: string
  color: string
  count: number
  bytes: number
}

/** One bar with all space, divided by what it is used for. The names below it are its legend, its numbers and a filter. */
const props = defineProps<{ parts: Part[]; what: string; isLoading?: boolean }>()
const chosen = defineModel<string | null>({ required: true })
const total = computed(() => Math.max(1, props.parts.reduce((sum, part) => sum + part.bytes, 0)))
const shown = computed(() => props.parts.filter((part) => part.bytes > 0))
const tip = ref<{ part: Part; x: number; y: number } | null>(null)
const toggle = (key: string) => (chosen.value = chosen.value === key ? null : key)
const share = (part: Part) => `${((part.bytes / total.value) * 100).toFixed(part.bytes / total.value < 0.1 ? 1 : 0)}%`

function show(event: MouseEvent, part: Part) {
  const box = (event.currentTarget as HTMLElement).getBoundingClientRect()
  tip.value = { part, x: event.clientX, y: box.top }
}
</script>

<template>
  <div class="usage-bar">
    <div class="bar" aria-hidden="true" @mouseleave="tip = null">
      <span v-for="part in shown" :key="part.key" class="part" :class="{ off: chosen !== null && chosen !== part.key }" :style="{ background: part.color, flexGrow: part.bytes / total }" @mousemove="show($event, part)" @click="toggle(part.key)" />
    </div>
    <div class="legend">
      <button v-for="part in parts" :key="part.key" type="button" :disabled="isLoading" :aria-pressed="chosen === part.key" @click="toggle(part.key)">
        <span class="title"><span class="key" :style="{ background: part.color }" />{{ part.title }}</span>
        <span class="size num"><PlaceHolder v-if="isLoading" :width="80" /><template v-else>{{ formatSize(part.bytes) }}</template></span>
        <span class="small soft num count"><PlaceHolder v-if="isLoading" :width="64" /><template v-else>{{ plural(part.count, what) }}</template></span>
        <span class="small soft text">{{ part.text }}</span>
      </button>
    </div>
    <ChartTip v-if="tip" :x="tip.x" :y="tip.y"><strong>{{ formatSize(tip.part.bytes) }}</strong>{{ tip.part.title }}, {{ plural(tip.part.count, what) }}, {{ share(tip.part) }}</ChartTip>
  </div>
</template>

<style scoped>
.bar {
  background: var(--raised);
  border-radius: 5px;
  display: flex;
  gap: 2px;
  height: 22px;
  overflow: hidden;
}

.part {
  cursor: pointer;
  flex: 0 1 0;
  min-width: 3px;
  transition: opacity 0.2s ease;
}

.part.off {
  opacity: 0.3;
}

.legend {
  display: grid;
  gap: 8px;
  grid-template-columns: repeat(auto-fit, minmax(min(100%, 170px), 1fr));
  margin: 14px -10px -10px;
}

button {
  border: 1px solid transparent;
  border-radius: 10px;
  display: flex;
  flex-direction: column;
  padding: 9px 10px;
  text-align: start;
}

button:hover,
button:focus-visible {
  background: var(--raised);
  outline: none;
}

button:focus-visible {
  border-color: var(--line-strong);
}

button[aria-pressed='true'] {
  background: var(--chosen);
  border-color: var(--accent);
}

.title {
  align-items: center;
  display: flex;
  font-size: 0.875rem;
  font-weight: 600;
  gap: 8px;
}

.key {
  border-radius: 3px;
  flex: none;
  height: 12px;
  width: 12px;
}

.size {
  font-size: 1.375rem;
  font-weight: 700;
  letter-spacing: -0.015em;
  line-height: 1.4;
}

.usage-bar {
  container-type: inline-size;
}

/* A line for each on a smaller screen. */
@container (max-width: 700px) {
  .legend {
    gap: 2px;
    grid-template-columns: minmax(0, 1fr);
  }

  button {
    align-items: center;
    display: grid;
    gap: 12px;
    grid-template: 'title text count size' / 158px minmax(0, 1fr) 96px 72px;
    padding: 5px 10px;
  }

  .title {
    grid-area: title;
  }

  .text {
    grid-area: text;
  }

  .count {
    grid-area: count;
    text-align: end;
  }

  .size {
    font-size: 0.9375rem;
    grid-area: size;
    letter-spacing: 0;
    text-align: end;
  }
}

@container (max-width: 480px) {
  button {
    gap: 8px;
    grid-template: 'title count size' / minmax(0, 1fr) 82px 62px;
  }

  .text {
    display: none;
  }
}
</style>
