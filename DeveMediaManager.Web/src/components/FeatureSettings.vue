<script setup lang="ts">
import { mdiCogOutline } from '@mdi/js'
import { computed, ref, watch } from 'vue'
import { features, notify, notifyError, saveFeature } from '@/state'

/** The settings of one page, behind the gear at the top of it. */
const props = defineProps<{ feature: string; offText: string }>()

const isOpen = ref(false)
const isSaving = ref(false)
const feature = computed(() => features[props.feature]!)
const percent = ref(0)
watch(isOpen, (open) => open && (percent.value = feature.value.minimumPercent ?? 0))

async function save(enabled: boolean, minimumPercent: number | null, done: string) {
  isSaving.value = true
  try {
    await saveFeature(props.feature, enabled, minimumPercent)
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
        <div class="d-flex justify-space-between mt-4"><span class="font-weight-medium">What counts as watched</span><span class="num chosen">{{ percent === 0 ? 'Everything' : `From ${percent}%` }}</span></div>
        <v-slider v-model="percent" :min="0" :max="90" :step="5" color="accent" hide-details thumb-size="16" track-size="3" aria-label="What counts as watched" />
        <p class="small soft">{{ percent === 0 ? 'Also when someone stopped right away.' : `Someone who stopped before ${percent}% has not watched it.` }}</p>
        <div class="text-end mt-2"><v-btn color="primary" size="small" height="34" :loading="isSaving" :disabled="percent === feature.minimumPercent" @click="save(true, percent, 'Saved')">Save</v-btn></div>
        <v-divider class="my-4" />
      </template>
      <v-switch :model-value="feature.enabled" :label="`Use ${feature.name}`" :disabled="isSaving" :class="{ 'mt-3': feature.minimumPercent === null }" @update:model-value="save(false, feature.minimumPercent, `${feature.name} is off`)" />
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
