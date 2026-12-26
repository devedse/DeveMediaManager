<script setup lang="ts">
import { useId } from 'vue'

/** A label above an input and a line of help below it. The input gets its id from the slot. */
defineProps<{ label: string }>()
const id = useId()
</script>

<template>
  <div class="form-field">
    <label :for="id">{{ label }}</label>
    <slot :id="id" />
    <div v-if="$slots.help" class="small soft help"><slot name="help" /></div>
  </div>
</template>

<style scoped>
.form-field {
  min-width: 0;
}

label {
  display: block;
  font-size: 0.875rem;
  font-weight: 600;
  margin-bottom: 6px;
}

.help {
  margin-top: 5px;
}
</style>
