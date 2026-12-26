<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { jobs, jobsTotal, stopJobs } from '@/state'

/** What the app is working on, above every page. It lies on top, so nothing has to move for it. */
const isStopping = ref(false)
const current = computed(() => jobs.value[0])
const number = computed(() => Math.max(1, jobsTotal.value - jobs.value.length + 1))
watch(() => jobs.value.length, () => (isStopping.value = false))

async function stop() {
  isStopping.value = true
  await stopJobs()
}
</script>

<template>
  <div v-if="current" class="job-status" role="status">
    <v-progress-circular :model-value="((number - 1) / Math.max(1, jobsTotal)) * 100" :indeterminate="jobsTotal < 2" size="34" width="3" color="accent" />
    <div class="text">
      <div class="truncate font-weight-bold" :title="current.title">{{ current.title }}</div>
      <div class="small soft"><template v-if="jobsTotal > 1">{{ number }} of {{ jobsTotal }} · </template><router-link to="/activity">See what happens</router-link></div>
    </div>
    <v-btn v-if="jobs.length > 1" variant="tonal" size="small" height="34" :loading="isStopping" title="Finishes what is busy, and does nothing after that" @click="stop">Stop</v-btn>
  </div>
</template>

<style scoped>
.job-status {
  align-items: center;
  background: var(--tip);
  border: 1px solid var(--line-strong);
  border-radius: 14px;
  bottom: 20px;
  box-shadow: var(--shadow);
  display: flex;
  gap: 14px;
  max-width: calc(100vw - 28px);
  padding: 12px 16px;
  position: fixed;
  right: 20px;
  width: 400px;
  z-index: 1500;
}

.text {
  flex: 1 1 0;
  min-width: 0;
}

/* On a phone the bottom is for what you selected. */
@media (max-width: 839px) {
  .job-status {
    bottom: auto;
    left: 14px;
    max-width: none;
    right: 14px;
    top: 58px;
    width: auto;
  }
}
</style>
