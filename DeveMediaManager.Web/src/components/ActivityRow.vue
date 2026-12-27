<script setup lang="ts">
import { mdiAccountOutline, mdiAlert, mdiAlertCircle, mdiBroom, mdiCheckCircle, mdiChevronDown, mdiCogOutline, mdiContentDuplicate, mdiFilmstripOff, mdiInformationOutline, mdiPauseCircle, mdiSeedOutline, mdiServerNetworkOutline, mdiSync } from '@mdi/js'
import { computed, onBeforeUnmount, ref, watch } from 'vue'
import { api, type Activity, type ActivityStep } from '@/api'
import { formatAgoWithTime, formatDate, formatSize, formatTime } from '@/format'
import { notifyError } from '@/state'
import PlaceHolder from './PlaceHolder.vue'
import ScrollBars from './ScrollBars.vue'

const props = defineProps<{ activity: Activity }>()

const kindIcons = { Sync: mdiSync, Services: mdiServerNetworkOutline, Settings: mdiCogOutline, Account: mdiAccountOutline, Titles: mdiFilmstripOff, Torrents: mdiSeedOutline, Leftovers: mdiBroom, Duplicates: mdiContentDuplicate }
const statuses = {
  Running: { icon: mdiSync, color: 'accent', label: 'Running' },
  Succeeded: { icon: mdiCheckCircle, color: 'success', label: 'Completed' },
  Warning: { icon: mdiAlert, color: 'warning', label: 'Completed with warnings' },
  Failed: { icon: mdiAlertCircle, color: 'error', label: 'Failed' },
  Interrupted: { icon: mdiPauseCircle, color: 'warning', label: 'Interrupted' },
}
const levels = {
  Info: { icon: mdiInformationOutline, color: undefined },
  Warning: { icon: mdiAlert, color: 'warning' },
  Error: { icon: mdiAlertCircle, color: 'error' },
}

const isOpen = ref(false)
const steps = ref<ActivityStep[] | null>(null)
let timer = 0
const status = computed(() => statuses[props.activity.status])
const seconds = computed(() => (props.activity.finishedAt ? (Date.parse(props.activity.finishedAt) - Date.parse(props.activity.startedAt)) / 1000 : 0))

async function loadSteps() {
  clearTimeout(timer)
  if (!isOpen.value) return
  try {
    steps.value = await api.activitySteps(props.activity.id)
  } catch (error) {
    notifyError(error)
    return
  }
  if (isOpen.value && props.activity.status === 'Running') timer = window.setTimeout(loadSteps, 1500)
}

watch([isOpen, () => props.activity.status], loadSteps)
onBeforeUnmount(() => {
  isOpen.value = false
  clearTimeout(timer)
})
</script>

<template>
  <div class="entry">
    <button type="button" class="head" :aria-expanded="isOpen" @click="isOpen = !isOpen">
      <span class="kind"><v-icon :icon="kindIcons[activity.kind]" size="20" /></span>
      <span class="main">
        <span class="d-flex align-center ga-2">
          <span class="font-weight-bold title">{{ activity.title }}</span>
          <v-progress-circular v-if="activity.status === 'Running'" indeterminate size="15" width="2" color="accent" />
          <v-icon v-else :icon="status.icon" :color="status.color" size="16" :aria-label="status.label" />
          <v-chip v-if="activity.bytesFreed > 0" size="small" color="success" variant="tonal">{{ formatSize(activity.bytesFreed) }} freed</v-chip>
        </span>
        <span class="summary">{{ activity.summary ?? status.label }}</span>
      </span>
      <span class="small soft when" :title="`${formatDate(activity.startedAt)} ${formatTime(activity.startedAt)}`">{{ formatAgoWithTime(activity.startedAt) }}</span>
      <v-icon :icon="mdiChevronDown" size="20" class="chevron" :class="{ open: isOpen }" />
    </button>
    <div v-if="isOpen" class="details">
      <dl class="facts">
        <div><dt>Reason</dt><dd>{{ activity.reason }}</dd></div>
        <div><dt>Started by</dt><dd>{{ activity.triggeredBy }}</dd></div>
        <div><dt>Started</dt><dd>{{ formatDate(activity.startedAt) }}, {{ formatTime(activity.startedAt) }}</dd></div>
        <div v-if="seconds >= 1"><dt>Duration</dt><dd>{{ seconds < 90 ? `${Math.round(seconds)} s` : `${Math.round(seconds / 60)} min` }}</dd></div>
        <div><dt>Status</dt><dd>{{ status.label }}</dd></div>
      </dl>
      <ol v-if="!steps && activity.stepCount > 0" aria-hidden="true">
        <li v-for="i in Math.min(activity.stepCount, 14)" :key="i"><PlaceHolder width="70%" /></li>
      </ol>
      <div v-else-if="steps?.length" class="steps">
        <ol>
          <li v-for="step in steps" :key="step.id">
            <span class="small soft num">{{ formatTime(step.at) }}</span>
            <v-icon :icon="levels[step.level].icon" :color="levels[step.level].color" size="16" :class="{ soft: step.level === 'Info' }" :aria-label="step.level" />
            <span class="step"><span>{{ step.message }}</span><span v-if="step.path" class="path">{{ step.path }}</span></span>
            <span v-if="step.bytes !== null" class="small num text-no-wrap">{{ formatSize(step.bytes) }}</span>
          </li>
        </ol>
        <ScrollBars />
      </div>
    </div>
  </div>
</template>

<style scoped>
.entry + .entry {
  border-top: 1px solid var(--line);
}

.head {
  align-items: center;
  border-radius: 10px;
  display: flex;
  gap: 14px;
  min-height: 68px;
  padding: 10px 4px;
  text-align: start;
  width: 100%;
}

.head:focus-visible {
  outline: 2px solid var(--accent);
}

.kind {
  align-items: center;
  background: var(--raised);
  border-radius: 10px;
  color: var(--ink-soft);
  display: flex;
  flex: none;
  height: 40px;
  justify-content: center;
  width: 40px;
}

.main {
  flex: 1 1 0;
  min-width: 0;
}

.summary {
  color: var(--ink-soft);
  display: block;
  font-size: 0.875rem;
}

.title {
  min-width: 0;
  overflow-wrap: anywhere;
}

.when {
  flex: none;
}

.chevron {
  color: var(--ink-soft);
  transition: transform 0.2s ease;
}

.chevron.open {
  transform: rotate(180deg);
}

.details {
  margin: 0 0 16px 56px;
}

ol {
  background: var(--raised);
  border-radius: 12px;
  list-style: none;
  margin: 14px 0 0;
  max-height: min(420px, 70dvh);
  overflow-y: auto;
  padding: 6px 16px;
}

li {
  align-items: baseline;
  display: flex;
  font-size: 0.875rem;
  gap: 12px;
  min-height: 34px;
  padding: 6px 0;
}

li .v-icon {
  align-self: center;
}

.steps {
  position: relative;
}

.step {
  display: flex;
  flex: 1 1 0;
  flex-direction: column;
  min-width: 0;
}

/* On a phone the time has a line of its own, so the title has all the room. */
@media (max-width: 700px) {
  .details {
    margin-left: 0;
  }

  .head {
    align-items: start;
    display: grid;
    gap: 0 12px;
    grid-template-columns: 40px minmax(0, 1fr) 20px;
  }

  .kind,
  .chevron {
    align-self: center;
    grid-row: 1 / 3;
  }

  .when {
    grid-column: 2;
    grid-row: 2;
  }

  .chevron {
    grid-column: 3;
  }
}
</style>
