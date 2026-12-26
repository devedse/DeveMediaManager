<script setup lang="ts">
import { useId } from 'vue'

/** A setting with what it does on the left and the input on the right. */
defineProps<{ label: string; help: string }>()
const id = useId()
</script>

<template>
  <div class="setting">
    <div>
      <label :for="id">{{ label }}</label>
      <p class="small soft">{{ help }}</p>
    </div>
    <div class="input"><slot :id="id" /></div>
  </div>
</template>

<style scoped>
.setting {
  align-items: center;
  display: grid;
  gap: 8px 32px;
  grid-template-columns: minmax(0, 1fr) minmax(0, 340px);
  padding: 18px 0;
}

.setting + .setting {
  border-top: 1px solid var(--line);
}

label {
  font-weight: 600;
}

.input {
  min-height: 40px;
}

@media (max-width: 700px) {
  .setting {
    grid-template-columns: minmax(0, 1fr);
  }
}
</style>
