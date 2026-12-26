<script setup lang="ts">
defineProps<{ title: string; subtitle: string }>()
</script>

<template>
  <header>
    <div class="text">
      <h1>{{ title }}</h1>
      <p class="soft">{{ subtitle }}</p>
    </div>
    <div v-if="$slots.default" class="actions"><slot /></div>
  </header>
</template>

<style scoped>
header {
  align-items: center;
  display: flex;
  flex-wrap: wrap;
  gap: 14px 24px;
  margin-bottom: 24px;
}

.text {
  flex: 1 1 320px;
}

.actions {
  align-items: center;
  display: flex;
  flex-wrap: wrap;
  gap: 12px;
}

h1 {
  font-size: 1.75rem;
  font-weight: 700;
  letter-spacing: -0.02em;
  line-height: 1.25;
}

p {
  font-size: 1rem;
  margin-top: 4px;
}
</style>
