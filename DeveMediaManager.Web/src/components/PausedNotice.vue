<script setup lang="ts">
import { mdiPauseCircleOutline } from '@mdi/js'

/** Something automatic stopped by itself, and waits until someone looked at it. */
defineProps<{ reason: string }>()
defineEmits<{ look: [] }>()
</script>

<template>
  <section class="panel paused" role="status">
    <v-icon :icon="mdiPauseCircleOutline" size="26" color="warning" />
    <p><strong>Paused.</strong> {{ reason }}</p>
    <v-btn color="primary" height="40" @click="$emit('look')">Look at the list</v-btn>
  </section>
</template>

<style scoped>
.paused {
  align-items: center;
  display: flex;
  flex-wrap: wrap;
  gap: 12px 16px;
  padding: 14px 18px;
}

p {
  flex: 1 1 320px;
}
</style>
