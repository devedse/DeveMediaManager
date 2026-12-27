<script setup lang="ts">
import { mdiClose } from '@mdi/js'
import ScrollBars from '@/components/ScrollBars.vue'

/** Everything about one row, next to the list. */
defineProps<{ title: string; facts: [string, string | null | undefined][] }>()
const isOpen = defineModel<boolean>({ required: true })
</script>

<template>
  <v-navigation-drawer v-model="isOpen" location="right" temporary width="680" class="detail-drawer">
    <div v-if="isOpen" class="whole">
      <div class="body">
        <div class="d-flex ga-3">
          <h2>{{ title }}</h2>
          <v-btn :icon="mdiClose" variant="text" size="small" aria-label="Close" @click="isOpen = false" />
        </div>
        <dl class="facts">
          <template v-for="[label, text] in facts" :key="label"><div v-if="text"><dt>{{ label }}</dt><dd>{{ text }}</dd></div></template>
        </dl>
        <slot />
      </div>
      <ScrollBars />
    </div>
  </v-navigation-drawer>
</template>

<style scoped>
.detail-drawer {
  background: var(--panel) !important;
  max-width: 100%;
}

.whole {
  height: 100%;
  position: relative;
}

.body {
  align-content: start;
  display: grid;
  gap: 22px;
  grid-template-columns: minmax(0, 1fr);
  height: 100%;
  overflow-y: auto;
  padding: 28px;
}

h2 {
  flex-grow: 1;
  font-size: 1.25rem;
  font-weight: 700;
  line-height: 1.35;
  min-width: 0;
  overflow-wrap: anywhere;
}

.body :deep(h3) {
  font-size: 1.0625rem;
  font-weight: 650;
  margin-bottom: 8px;
}

@media (max-width: 700px) {
  .body {
    padding: 18px;
  }
}
</style>
