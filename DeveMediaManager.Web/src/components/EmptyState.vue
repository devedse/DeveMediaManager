<script setup lang="ts">
defineProps<{ icon: string; title: string; text: string }>()
</script>

<template>
  <div class="empty">
    <v-icon :icon="icon" size="44" color="primary" />
    <h2>{{ title }}</h2>
    <p class="soft">{{ text }}</p>
    <slot />
  </div>
</template>

<style scoped>
.empty {
  align-items: center;
  display: flex;
  flex-direction: column;
  padding: 56px 20px;
  text-align: center;
}

h2 {
  font-size: 1.15rem;
  font-weight: 600;
  margin: 14px 0 6px;
}

p {
  margin: 0 0 20px;
  max-width: 460px;
}
</style>
