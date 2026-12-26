<script setup lang="ts">
import { onBeforeUnmount, ref } from 'vue'

/** A button for something that can't be undone: the first press asks, the second one does it. */
defineProps<{ icon: string; label: string; loading?: boolean }>()
const emit = defineEmits<{ confirm: [] }>()

const isAsking = ref(false)
let timer = 0

function press() {
  clearTimeout(timer)
  if (isAsking.value) emit('confirm')
  else timer = window.setTimeout(() => (isAsking.value = false), 5000)
  isAsking.value = !isAsking.value
}

onBeforeUnmount(() => clearTimeout(timer))
</script>

<template>
  <v-btn :prepend-icon="icon" :color="isAsking ? 'danger' : undefined" :variant="isAsking ? 'flat' : 'tonal'" size="small" height="34" min-width="128" :loading="loading" @click="press">{{ isAsking ? 'Are you sure?' : label }}</v-btn>
</template>
