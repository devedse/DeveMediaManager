<script setup lang="ts">
defineProps<{ icon: string; title: string; text: string }>()
</script>

<template>
  <section class="panel empty">
    <span class="circle"><v-icon :icon="icon" size="34" color="accent" /></span>
    <h2>{{ title }}</h2>
    <p class="soft">{{ text }}</p>
    <div class="d-flex flex-wrap justify-center ga-3"><slot /></div>
  </section>
</template>

<style scoped>
.empty {
  align-items: center;
  display: flex;
  flex-direction: column;
  padding: 64px 20px;
  text-align: center;
}

.circle {
  align-items: center;
  background: var(--raised);
  border-radius: 50%;
  display: flex;
  height: 72px;
  justify-content: center;
  width: 72px;
}

h2 {
  font-size: 1.25rem;
  font-weight: 650;
  margin: 18px 0 6px;
}

p {
  margin: 0 0 22px;
  max-width: 480px;
}
</style>
