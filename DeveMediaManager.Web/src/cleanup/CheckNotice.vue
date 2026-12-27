<script setup lang="ts">
import { mdiAlert } from '@mdi/js'
import { computed } from 'vue'
import { splitProblem } from './problems'

/** The last check couldn't find out everything, so something that could go may be missing from the list. */
const props = defineProps<{ problem: string; effect?: string }>()
const parts = computed(() => splitProblem(props.problem))
</script>

<template>
  <section class="panel notice" role="status">
    <v-icon :icon="mdiAlert" size="26" color="warning" />
    <p>{{ parts.text }} {{ effect }}</p>
    <v-btn v-if="parts.isAboutFolders" color="primary" height="40" to="/settings/folders">Look at the folders</v-btn>
  </section>
</template>

<style scoped>
.notice {
  align-items: center;
  display: flex;
  flex-wrap: wrap;
  gap: 12px 16px;
  padding: 14px 18px;
}

p {
  flex: 1 1 200px;
  min-width: 0;
  overflow-wrap: anywhere;
}
</style>
