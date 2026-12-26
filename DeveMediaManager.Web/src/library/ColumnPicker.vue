<script setup lang="ts">
import { mdiViewColumnOutline } from '@mdi/js'
import { computed } from 'vue'
import type { Kind } from '@/api'
import { columnsOf, defaultColumns } from './columns'

const props = defineProps<{ kind: Kind; disabled?: boolean }>()
const model = defineModel<string[]>({ required: true })
const columns = computed(() => columnsOf(props.kind))
</script>

<template>
  <v-menu :close-on-content-click="false" location="bottom end">
    <template #activator="{ props: activator }">
      <v-btn v-bind="activator" :prepend-icon="mdiViewColumnOutline" variant="tonal" height="40" :disabled="disabled">Columns</v-btn>
    </template>
    <v-card width="430" class="pa-4">
      <div class="list"><v-checkbox v-for="column in columns" :key="column.key" v-model="model" :label="column.title" :value="column.key" /></div>
      <v-btn variant="text" size="small" color="accent" class="mt-2" @click="model = defaultColumns(kind)">Back to the standard columns</v-btn>
    </v-card>
  </v-menu>
</template>

<style scoped>
.list {
  columns: 190px 2;
}
</style>
