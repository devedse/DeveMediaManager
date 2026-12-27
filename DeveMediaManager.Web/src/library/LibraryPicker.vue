<script setup lang="ts">
import { mdiCogOutline } from '@mdi/js'
import { computed } from 'vue'
import type { LibraryItem } from '@/api'
import { formatNumber } from '@/format'
import { vMore } from '@/more'
import { services } from '@/state'
import { distinct, libraryOf, libraryText } from './filters'

/** Switches between the libraries of Plex with one press. A combination of several can be made under "More filters". */
const props = defineProps<{ items: LibraryItem[] }>()
const model = defineModel<string[] | undefined>({ required: true })

const counts = computed(() => {
  const map = new Map<string, number>()
  for (const item of props.items) map.set(libraryOf(item), (map.get(libraryOf(item)) ?? 0) + 1)
  return map
})
const names = computed(() => distinct([...counts.value.keys(), ...(model.value ?? [])]).sort((a, b) => Number(a.startsWith('(')) - Number(b.startsWith('('))))
/** Where someone can leave out a library for good. */
const page = computed(() => {
  const server = services.value?.definitions.find((definition) => definition.hasLibraries && services.value!.connections.some((connection) => connection.type === definition.key))
  return server && `/services/${server.key}#libraries`
})
const isChosen = (name: string) => model.value?.includes(name) ?? false
</script>

<template>
  <div v-if="names.length > 1" v-more class="libraries" role="group" aria-label="Plex library">
    <button type="button" :aria-pressed="!model?.length" @click="model = undefined">All libraries</button>
    <button v-for="name in names" :key="name" type="button" :aria-pressed="isChosen(name)" @click="model = model?.length === 1 && isChosen(name) ? undefined : [name]">{{ libraryText(name) }} <span class="num">{{ formatNumber(counts.get(name) ?? 0) }}</span></button>
    <router-link v-if="page" :to="page" aria-label="Choose Plex libraries" title="Choose Plex libraries"><v-icon :icon="mdiCogOutline" size="18" /></router-link>
  </div>
</template>

<style scoped>
.libraries {
  display: flex;
  gap: 8px;
  overflow-x: auto;
  scrollbar-width: none;
}

button,
a {
  background: var(--panel);
  border: 1px solid var(--line);
  border-radius: 20px;
  flex: none;
  font-size: 0.875rem;
  font-weight: 600;
  height: 36px;
  padding: 0 16px;
  white-space: nowrap;
}

a {
  color: var(--ink-soft);
  display: grid;
  padding: 0;
  place-items: center;
  width: 36px;
}

button:hover,
a:hover,
button:focus-visible,
a:focus-visible {
  background: var(--raised);
  border-color: var(--line-strong);
  outline: none;
}

button:focus-visible,
a:focus-visible {
  box-shadow: 0 0 0 2px var(--accent) inset;
}

button[aria-pressed='true'] {
  background: var(--chosen);
  border-color: var(--accent);
}

.num {
  color: var(--ink-soft);
  font-weight: 400;
  margin-left: 5px;
}
</style>
