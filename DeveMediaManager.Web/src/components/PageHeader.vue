<script setup lang="ts">
defineProps<{ title: string; subtitle?: string }>()
</script>

<template>
  <header class="d-flex align-center flex-wrap ga-3 mb-5">
    <div class="flex-grow-1">
      <h1>{{ title }}</h1>
      <p v-if="subtitle" class="soft">{{ subtitle }}</p>
    </div>
    <slot />
  </header>
</template>

<style scoped>
h1 {
  font-size: 1.6rem;
  font-weight: 650;
  letter-spacing: -0.02em;
  line-height: 1.25;
}

p {
  font-size: 0.9rem;
  margin: 2px 0 0;
}
</style>
