<script setup lang="ts">
import { computed } from 'vue'

/** A tooltip at a position on the screen. The chart decides where it is and what is in it. */
const props = defineProps<{ x: number; y: number }>()

const style = computed(() => {
  const isRight = props.x > window.innerWidth - 300
  const isTop = props.y < 220
  return {
    left: `${props.x}px`,
    top: `${props.y}px`,
    transform: `translate(${isRight ? 'calc(-100% + 16px)' : '-16px'}, ${isTop ? '14px' : 'calc(-100% - 14px)'})`,
  }
})
</script>

<template>
  <Teleport to="body">
    <div class="chart-tip" role="tooltip" :style="style"><slot /></div>
  </Teleport>
</template>

<style>
.chart-tip {
  background: #2a313d;
  border: 1px solid rgba(255, 255, 255, 0.12);
  border-radius: 10px;
  box-shadow: 0 8px 28px rgba(0, 0, 0, 0.45);
  color: var(--ink);
  font-family: var(--app-font);
  font-size: 0.8125rem;
  line-height: 1.45;
  max-width: 300px;
  padding: 8px 12px;
  pointer-events: none;
  position: fixed;
  width: max-content;
  z-index: 3000;
}

.chart-tip strong {
  display: block;
  font-size: 0.9375rem;
  font-weight: 600;
}
</style>
