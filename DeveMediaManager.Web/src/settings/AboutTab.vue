<script setup lang="ts">
import { mdiBugOutline, mdiGithub, mdiNewBox } from '@mdi/js'
import { version } from '@/state'

const project = 'https://github.com/devedse/DeveMediaManager'
</script>

<template>
  <section class="panel about">
    <img src="/logo.svg" alt="" width="180" height="168" />
    <div>
      <h2>DeveMediaManager</h2>
      <p class="soft">Shows how much space your media takes up, who requested it and who watched it, and helps you clean up the rest.</p>
      <dl class="facts">
        <div><dt>Version</dt><dd>{{ version }}</dd></div>
        <div><dt>License</dt><dd>MIT</dd></div>
      </dl>
      <div class="d-flex flex-wrap ga-3">
        <v-btn :href="project" target="_blank" rel="noopener" :prepend-icon="mdiGithub" variant="tonal" height="40">Source and docs</v-btn>
        <v-btn :href="`${project}/releases`" target="_blank" rel="noopener" :prepend-icon="mdiNewBox" variant="tonal" height="40">What's new</v-btn>
        <v-btn :href="`${project}/issues`" target="_blank" rel="noopener" :prepend-icon="mdiBugOutline" variant="tonal" height="40">Report an issue</v-btn>
      </div>
      <p class="small soft">The logos of the services belong to those projects. The files come from <a href="https://github.com/homarr-labs/dashboard-icons" target="_blank" rel="noopener">Dashboard Icons</a>.</p>
    </div>
  </section>
</template>

<style scoped>
.about {
  align-items: center;
  display: flex;
  flex-wrap: wrap;
  gap: 24px 36px;
  max-width: 900px;
  padding: 32px;
}

.about > div {
  display: grid;
  flex: 1 1 340px;
  gap: 18px;
}

h2 {
  font-size: 1.375rem;
  font-weight: 700;
  margin-bottom: -12px;
}
</style>
