<script setup lang="ts">
import { mdiHistory } from '@mdi/js'
import type { ActivityKind } from '@/api'

/** From a page to what was done there, and why. */
defineProps<{ kind: ActivityKind; label: string }>()
</script>

<template>
  <v-btn :icon="mdiHistory" variant="tonal" width="40" height="40" :to="{ path: '/activity', query: { kind } }" :active="false" :aria-label="label" :title="label" />
</template>
