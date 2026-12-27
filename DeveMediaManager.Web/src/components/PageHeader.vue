<script setup lang="ts">
/** All buttons stay together. On a phone the corner is next to the title, so what every page has doesn't take a row of its own. */
defineProps<{ title: string; subtitle: string }>()
</script>

<template>
  <header>
    <div class="text">
      <h1>{{ title }}</h1>
      <p class="soft">{{ subtitle }}</p>
    </div>
    <div v-if="$slots.default || $slots.corner" class="side">
      <div v-if="$slots.default" class="actions"><slot /></div>
      <div v-if="$slots.corner" class="actions corner"><slot name="corner" /></div>
    </div>
  </header>
</template>

<style scoped>
header {
  align-items: center;
  display: flex;
  flex-wrap: wrap;
  gap: 14px 24px;
  margin-bottom: 24px;
  position: relative;
}

.text {
  flex: 1 1 320px;
}

.side,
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

@media (max-width: 700px) {
  .side {
    display: contents;
  }

  .actions:not(.corner) {
    width: 100%;
  }

  .corner {
    gap: 8px;
    position: absolute;
    right: 0;
    top: -2px;
  }
}
</style>
