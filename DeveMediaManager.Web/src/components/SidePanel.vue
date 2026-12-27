<script setup lang="ts">
import { mdiChevronDown } from '@mdi/js'
import { ref } from 'vue'
import { useDisplay } from 'vuetify'
import ScrollBars from './ScrollBars.vue'

/** What is next to a list. On a small screen it is above it, and folded, so the list comes first. */
defineProps<{ title: string; text: string; /** What it says while it is folded. */ summary?: string }>()
const { lgAndUp } = useDisplay()
const isOpen = ref(false)
</script>

<template>
  <section class="panel side-panel">
    <template v-if="lgAndUp">
      <div class="body"><h2 class="panel-title">{{ title }}</h2><p class="small soft mb-3">{{ text }}</p><slot /></div>
      <ScrollBars />
    </template>
    <template v-else>
      <button type="button" class="head" :aria-expanded="isOpen" @click="isOpen = !isOpen">
        <span class="panel-title">{{ title }}</span><span class="small soft truncate summary">{{ summary }}</span><v-icon :icon="mdiChevronDown" size="22" class="chevron soft" :class="{ open: isOpen }" />
      </button>
      <div v-if="isOpen" class="content"><p class="small soft mb-3">{{ text }}</p><slot /></div>
    </template>
  </section>
</template>

<style scoped>
.side-panel {
  max-height: 100%;
  overflow: hidden;
  padding: 0;
  position: relative;
}

@media (min-width: 1145px) {
  .side-panel {
    display: flex;
    flex-direction: column;
  }
}

.body {
  min-height: 0;
  overflow-y: auto;
  padding: 20px 22px;
}

.head {
  align-items: center;
  display: flex;
  gap: 14px;
  height: 54px;
  padding: 0 16px;
  text-align: start;
  width: 100%;
}

.head:hover,
.head:focus-visible {
  background: var(--raised);
  outline: none;
}

.summary {
  flex: 1 1 0;
  text-align: end;
}

.chevron {
  transition: transform 0.2s ease;
}

.chevron.open {
  transform: rotate(180deg);
}

.content {
  padding: 4px 16px 16px;
}
</style>
