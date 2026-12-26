<script setup lang="ts">
import { mdiPowerStandby } from '@mdi/js'
import { ref } from 'vue'
import { expectSync, features, notifyError, saveFeature } from '@/state'
import EmptyState from './EmptyState.vue'

/** What a page shows while it is turned off. */
const props = defineProps<{ feature: string; text: string }>()
const isSaving = ref(false)

async function turnOn() {
  isSaving.value = true
  try {
    await saveFeature(props.feature, { enabled: true })
    // Turning on one that needs the services starts a sync.
    if (props.feature !== 'downloads' && props.feature !== 'duplicates') expectSync()
  } catch (error) {
    notifyError(error)
  } finally {
    isSaving.value = false
  }
}
</script>

<template>
  <EmptyState :icon="mdiPowerStandby" :title="`${features[feature]!.name} is turned off`" :text="text">
    <v-btn color="primary" size="large" :loading="isSaving" @click="turnOn">Turn on {{ features[feature]!.name }}</v-btn>
  </EmptyState>
</template>
