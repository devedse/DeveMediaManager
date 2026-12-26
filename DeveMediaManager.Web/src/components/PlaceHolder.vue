<script setup lang="ts">
/** Takes the place of something that is still loading. Within text it is as high as the text itself. */
defineProps<{ width?: number | string; height?: number | string }>()
const size = (value?: number | string) => (typeof value === 'number' ? `${value}px` : value)
</script>

<template>
  <span class="place-holder" aria-hidden="true" :style="{ width: size(width) ?? '100%', height: size(height) }" />
</template>

<style scoped>
.place-holder {
  animation: pulse 1.6s ease-in-out infinite;
  background: var(--placeholder);
  border-radius: 6px;
  display: inline-block;
  height: 0.75em;
  max-width: 100%;
  vertical-align: middle;
}

@keyframes pulse {
  50% {
    opacity: 0.45;
  }
}
</style>
