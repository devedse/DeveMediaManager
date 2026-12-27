<script setup lang="ts">
import { mdiArrowDown, mdiArrowUp, mdiSort } from '@mdi/js'
import { computed } from 'vue'
import type { SortItem } from '@/columns'

/** Sorts a list by any of its columns, also by one that is not in the table because the screen is too small for it. */
const props = defineProps<{ columns: { key: string; title: string; align: 'start' | 'end' }[] }>()
const sortBy = defineModel<SortItem[]>({ required: true })
const current = computed(() => props.columns.find((column) => column.key === sortBy.value[0]?.key))

/** Another press turns the order around. Numbers start with the highest one. */
function choose(key: string, align: 'start' | 'end') {
  const [now] = sortBy.value
  sortBy.value = [{ key, order: now?.key === key ? (now.order === 'asc' ? 'desc' : 'asc') : align === 'end' ? 'desc' : 'asc' }]
}
</script>

<template>
  <v-menu :close-on-content-click="false">
    <template #activator="{ props: activator }">
      <v-btn v-bind="activator" :prepend-icon="mdiSort" :append-icon="sortBy[0]?.order === 'asc' ? mdiArrowUp : mdiArrowDown" variant="tonal" height="40" :aria-label="`Sorted by ${current?.title}`">{{ current?.title }}</v-btn>
    </template>
    <v-list rounded="lg" aria-label="Sort by">
      <v-list-item v-for="column in columns" :key="column.key" :title="column.title" :active="column.key === current?.key" :append-icon="column.key !== current?.key ? undefined : sortBy[0]?.order === 'asc' ? mdiArrowUp : mdiArrowDown" @click="choose(column.key, column.align)" />
    </v-list>
  </v-menu>
</template>
