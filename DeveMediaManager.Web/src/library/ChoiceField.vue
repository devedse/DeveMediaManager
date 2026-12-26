<script setup lang="ts">
import { computed } from 'vue'
import FormField from '@/components/FormField.vue'

/** Several values of a list. A long list can be searched. */
const props = defineProps<{ title: string; options: string[]; label?: (value: string) => string }>()
const model = defineModel<string[] | undefined>({ required: true })

// A value that isn't in the library anymore stays in the list while it is chosen. Otherwise you can't see or remove it.
const items = computed(() => [...props.options, ...(model.value ?? []).filter((value) => !props.options.includes(value))].map((value) => ({ value, title: props.label?.(value) ?? value })))
</script>

<template>
  <FormField v-slot="{ id }" :label="title">
    <v-autocomplete :id="id" :model-value="model ?? []" :items="items" multiple clearable placeholder="Any" persistent-placeholder autocomplete="off" @update:model-value="(value: string[]) => (model = value.length > 0 ? value : undefined)">
      <template #selection="{ item, index }">
        <span v-if="index === 0" class="truncate first">{{ item.title }}</span>
        <span v-else-if="index === 1" class="soft">+{{ model!.length - 1 }}</span>
      </template>
    </v-autocomplete>
  </FormField>
</template>

<style scoped>
.first {
  max-width: 130px;
}

:deep(.v-field__input) {
  flex-wrap: nowrap;
}

:deep(.v-field--dirty input::placeholder) {
  color: transparent;
}
</style>
