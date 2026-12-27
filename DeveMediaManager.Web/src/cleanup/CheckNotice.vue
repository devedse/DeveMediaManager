<script setup lang="ts">
import { mdiAlert } from '@mdi/js'
import { computed } from 'vue'
import { splitProblem } from './problems'

/** The last check couldn't find out everything, so something that could go may be missing from the list. */
const props = defineProps<{ problem: string; effect?: string }>()
const found = computed(() => splitProblem(props.problem))
</script>

<template>
  <section class="panel notice" role="status">
    <v-icon :icon="mdiAlert" size="26" color="warning" />
    <p><template v-for="(part, i) in found.parts" :key="i"><span v-if="i % 2" class="path-part">{{ part }}</span><template v-else>{{ part }}</template></template> {{ effect }}</p>
    <v-btn v-if="found.isAboutFolders" color="primary" height="40" to="/settings/folders">Look at the folders</v-btn>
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

.path-part {
  display: inline-block;
  max-width: 100%;
}

p {
  flex: 1 1 200px;
  min-width: 0;
  overflow-wrap: anywhere;
}
</style>
