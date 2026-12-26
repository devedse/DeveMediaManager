<script setup lang="ts">
import { mdiAlert, mdiSync } from '@mdi/js'
import { computed } from 'vue'
import { formatAgoWithTime } from '@/format'
import { startSync, sync } from '@/state'

/** When the last sync was and whether everything could be read, with a button to start one. */
const text = computed(() => (sync.busy ? 'Syncing with your services' : sync.syncedAt ? `Synced ${formatAgoWithTime(sync.syncedAt)}` : sync.attemptedAt ? 'Not synced yet' : 'Never synced'))
</script>

<template>
  <div class="sync-status">
    <router-link v-if="sync.problems.length > 0 && !sync.busy" to="/services" class="small text">
      <v-icon :icon="mdiAlert" size="16" color="warning" />
      <span>{{ text }}<br />{{ sync.problems.length === 1 ? `${sync.problems[0]} could not be read` : `${sync.problems.length} services could not be read` }}</span>
    </router-link>
    <span v-else class="small soft text">{{ text }}</span>
    <v-btn :prepend-icon="mdiSync" variant="tonal" height="40" width="132" :disabled="sync.busy" @click="startSync">
      <template #prepend><v-icon :class="{ spin: sync.busy }" /></template>
      {{ sync.busy ? 'Syncing' : 'Sync now' }}
    </v-btn>
  </div>
</template>

<style scoped>
.sync-status {
  align-items: center;
  display: flex;
  gap: 14px;
}

.text {
  align-items: center;
  color: var(--ink-soft);
  display: flex;
  gap: 8px;
  justify-content: end;
  min-height: 40px;
  text-align: start;
  text-decoration: none;
}

a.text:hover {
  text-decoration: underline;
}

.spin {
  animation: spin 1.2s linear infinite;
}

@keyframes spin {
  to {
    transform: rotate(-360deg);
  }
}
</style>
