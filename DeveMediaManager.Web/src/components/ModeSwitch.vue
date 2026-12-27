<script setup lang="ts">
import type { RemovalMode } from '@/api'
import { modeIcon } from './modes'

/** Asks for the other mode. It only changes when the page agrees, because Auto first shows what it is going to do. */
defineProps<{ mode: RemovalMode; disabled?: boolean }>()
defineEmits<{ choose: [mode: RemovalMode] }>()
</script>

<template>
  <v-btn-toggle :model-value="mode" mandatory variant="tonal" rounded="lg" class="mode-switch" aria-label="Manual or automatic" :disabled="disabled" @update:model-value="(value: RemovalMode) => value !== mode && $emit('choose', value)">
    <v-btn value="Manual" :prepend-icon="modeIcon.Manual" title="Only when you start it yourself">Manual</v-btn>
    <v-btn value="Auto" :prepend-icon="modeIcon.Auto" title="Runs automatically">Auto</v-btn>
  </v-btn-toggle>
</template>

<style scoped>
.mode-switch {
  height: 40px !important;
}
</style>
