<script setup lang="ts" generic="T extends object">
import { computed, reactive, watch } from 'vue'

/** The fields of the settings of a page, with a button that only works when something changed. */
const props = defineProps<{ options: T; isSaving: boolean }>()
const emit = defineEmits<{ save: [options: T] }>()
const copy = (value: T) => JSON.parse(JSON.stringify(value)) as T
const form = reactive(copy(props.options)) as T
watch(() => props.options, (value) => Object.assign(form, copy(value)))
const isChanged = computed(() => JSON.stringify(form) !== JSON.stringify(props.options))
</script>

<template>
  <form class="options" @submit.prevent="emit('save', copy(form as T))">
    <slot :form="form" />
    <div class="text-end"><v-btn type="submit" color="primary" size="small" height="34" :loading="isSaving" :disabled="!isChanged">Save</v-btn></div>
  </form>
</template>

<style scoped>
.options {
  display: grid;
  gap: 16px;
  margin-top: 16px;
}
</style>
