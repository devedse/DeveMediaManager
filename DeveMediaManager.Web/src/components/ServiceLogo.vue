<script setup lang="ts">
import { mdiPuzzleOutline } from '@mdi/js'
import { computed } from 'vue'

/** The logo of a service. One without a logo in the assets gets a general icon. */
const props = withDefaults(defineProps<{ type: string; size?: number }>(), { size: 40 })
const logos = import.meta.glob<string>('../assets/logos/*.svg', { eager: true, query: '?url', import: 'default' })
const logo = computed(() => logos[`../assets/logos/${props.type}.svg`])
</script>

<template>
  <img v-if="logo" :src="logo" alt="" :width="size" :height="size" class="service-logo" />
  <v-icon v-else :icon="mdiPuzzleOutline" :size="size" class="soft" />
</template>

<style scoped>
.service-logo {
  flex: none;
  object-fit: contain;
}

/* Some logos are nearly black. A thin light edge keeps them visible on a dark page. */
:root[data-theme='dark'] .service-logo {
  filter: drop-shadow(0 0 0.7px rgba(255, 255, 255, 0.75));
}
</style>
