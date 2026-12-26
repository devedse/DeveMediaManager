<script setup lang="ts">
import { mdiSync } from '@mdi/js'
import { formatAgoWithTime } from '@/format'
import { startSync, sync } from '@/state'
</script>

<template>
  <span v-if="sync.syncedAt && !sync.busy" class="small soft">Synced {{ formatAgoWithTime(sync.syncedAt) }}</span>
  <v-btn :prepend-icon="mdiSync" variant="tonal" :loading="sync.busy" @click="startSync">
    Sync now
    <template #loader><v-progress-circular indeterminate size="18" width="2" class="mr-2" />Syncing</template>
  </v-btn>
</template>
