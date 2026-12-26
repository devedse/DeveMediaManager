<script setup lang="ts">
import type { RemovalMode } from '@/api'
import { modeIcon } from './modes'

/** Shows whether something happens by itself. */
defineProps<{ mode: RemovalMode; isPaused?: boolean }>()
</script>

<template>
  <span class="mode-badge" :class="isPaused ? 'paused' : mode.toLowerCase()"><v-icon :icon="modeIcon[isPaused ? 'Paused' : mode]" size="14" />{{ isPaused ? 'Paused' : mode }}</span>
</template>

<style scoped>
.mode-badge {
  align-items: center;
  border: 1px solid var(--line-strong);
  border-radius: 20px;
  color: var(--ink-soft);
  display: inline-flex;
  flex: none;
  font-size: 0.75rem;
  font-weight: 600;
  gap: 4px;
  height: 22px;
  padding: 0 9px 0 6px;
}

.auto {
  background: var(--auto);
  border-color: transparent;
  color: var(--on-auto);
}

.paused {
  border-color: rgb(var(--v-theme-warning));
  color: rgb(var(--v-theme-warning));
}
</style>
