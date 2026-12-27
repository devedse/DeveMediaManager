<script setup lang="ts">
import { mdiCogOutline } from '@mdi/js'
import { computed, ref, watch } from 'vue'
import type { Feature, FeatureUpdate } from '@/api'
import { features, notify, notifyError, saveFeature } from '@/state'

/** The settings of one page, behind the gear at the top of it. What only that page has comes in the slot. */
const props = defineProps<{ feature: string; offText: string }>()
defineSlots<{ default?: (props: { save: (options: Feature['options']) => Promise<void>; isSaving: boolean }) => unknown }>()

const isOpen = ref(false)
const isSaving = ref(false)
const feature = computed(() => features[props.feature]!)
const percent = ref(0)
watch(isOpen, (open) => open && (percent.value = feature.value.minimumPercent ?? 0))

async function save(update: FeatureUpdate, done: string) {
  isSaving.value = true
  try {
    await saveFeature(props.feature, update)
    notify(done)
    isOpen.value = false
  } catch (error) {
    notifyError(error)
  } finally {
    isSaving.value = false
  }
}
</script>

<template>
  <v-menu v-model="isOpen" :close-on-content-click="false" location="bottom end">
    <template #activator="{ props: activator }"><v-btn v-bind="activator" :icon="mdiCogOutline" variant="tonal" width="40" height="40" :aria-label="`${feature.name} settings`" :title="`${feature.name} settings`" /></template>
    <v-card width="380" class="pa-5">
      <h2>{{ feature.name }} settings</h2>
      <template v-if="feature.minimumPercent !== null">
        <div class="d-flex justify-space-between mt-4"><span class="font-weight-medium">What counts as watched</span><span class="num chosen">{{ percent === 0 ? 'Every play' : `From ${percent}%` }}</span></div>
        <v-slider v-model="percent" :min="0" :max="90" :step="5" color="accent" hide-details thumb-size="16" track-size="3" aria-label="What counts as watched" />
        <p class="small soft">{{ percent === 0 ? 'Every play counts, even when someone stopped right away.' : `Plays that stopped before ${percent}% don\'t count as watched.` }} Changing this pauses automatic rules that use watch history until you review their list.</p>
        <div class="text-end mt-2"><v-btn color="primary" size="small" height="34" :loading="isSaving" :disabled="percent === feature.minimumPercent" @click="save({ minimumPercent: percent }, 'Settings saved')">Save</v-btn></div>
        <v-divider class="my-4" />
      </template>
      <template v-if="$slots.default">
        <slot :save="(options: Feature['options']) => save({ options }, 'Settings saved')" :is-saving="isSaving" />
        <v-divider class="my-4" />
      </template>
      <v-switch :model-value="feature.enabled" :label="`Enable ${feature.name}`" :disabled="isSaving" :class="{ 'mt-3': feature.minimumPercent === null && !$slots.default }" @update:model-value="save({ enabled: false }, `${feature.name} was turned off`)" />
      <p class="small soft mt-1">{{ offText }}</p>
    </v-card>
  </v-menu>
</template>

<style scoped>
h2 {
  font-size: 1.125rem;
  font-weight: 650;
}

.chosen {
  color: var(--accent);
  font-weight: 600;
}
</style>
