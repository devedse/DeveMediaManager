<script setup lang="ts">
import { mdiTrashCanOutline } from '@mdi/js'
import { computed, reactive, watch } from 'vue'
import { api } from '@/api'
import ConfirmButton from '@/components/ConfirmButton.vue'
import FormField from '@/components/FormField.vue'
import { formatSize, plural } from '@/format'
import { notify } from '@/state'
import type { TrackerRow } from './torrents'
import { useAction } from './usePageData'

/** When the torrents of one tracker may go. */
const props = defineProps<{ row: TrackerRow | null }>()
const isOpen = defineModel<boolean>({ required: true })
const { isSaving, run } = useAction()
const form = reactive({ when: 'after' as 'at-once' | 'after', days: '14', ratio: '' })

watch(isOpen, (open) => {
  const rule = props.row?.rule
  if (open) Object.assign(form, { when: rule && rule.minimumDays <= 0 ? 'at-once' : 'after', days: String(rule && rule.minimumDays > 0 ? rule.minimumDays : 14), ratio: rule?.minimumRatio ? String(rule.minimumRatio) : '' })
})

const read = (text: string) => (text.trim() === '' ? null : Number(text.replace(',', '.')))
const days = computed(() => (form.when === 'at-once' ? 0 : read(form.days)))
const ratio = computed(() => (form.when === 'at-once' ? null : read(form.ratio)))
const mistake = computed(() => {
  if (days.value === null || Number.isNaN(days.value) || days.value < 0 || days.value > 3650 || (form.when === 'after' && days.value === 0)) return 'Enter a seeding time of up to 3,650 days.'
  if (ratio.value !== null && (Number.isNaN(ratio.value) || ratio.value <= 0 || ratio.value > 1000)) return 'Enter a ratio of up to 1,000, or leave it empty.'
  return null
})

async function removeRule() {
  const { tracker } = props.row!
  if (await run(() => api.removeTrackerRule(tracker!), () => notify(`Rule deleted. Torrents from ${tracker} are no longer removed automatically`))) isOpen.value = false
}

async function save() {
  const { tracker, rule } = props.row!
  const isSame = rule !== null && rule.minimumDays === days.value && rule.minimumRatio === ratio.value
  if (isSame) return (isOpen.value = false)
  // Another rule can let other torrents go, so it is on Manual until you have seen those.
  if (await run(() => api.saveTrackerRule({ tracker: tracker!, mode: 'Manual', minimumDays: days.value!, minimumRatio: ratio.value }), () => notify('Rule saved. Checking your torrents'))) isOpen.value = false
}
</script>

<template>
  <v-dialog v-model="isOpen" max-width="520">
    <v-card v-if="row" class="pa-6" :aria-label="`Rule for ${row.tracker}`">
      <form @submit.prevent="save">
        <h2>{{ row.tracker }}</h2>
        <p class="soft mb-5">{{ plural(row.count, 'torrent') }}, {{ formatSize(row.sizeBytes) }}. When can torrents be removed that your library no longer uses?</p>
        <fieldset>
          <label :class="{ chosen: form.when === 'at-once' }"><input v-model="form.when" type="radio" value="at-once" /><span><strong>Immediately</strong><span class="small soft d-block">For trackers without seeding requirements.</span></span></label>
          <label :class="{ chosen: form.when === 'after' }"><input v-model="form.when" type="radio" value="after" /><span><strong>After seeding</strong><span class="small soft d-block">For trackers with seeding requirements. Choose slightly more than they require.</span></span></label>
        </fieldset>
        <div v-if="form.when === 'after'" class="numbers">
          <FormField v-slot="{ id }" label="Seeding time"><v-text-field :id="id" v-model="form.days" inputmode="decimal" autocomplete="off" suffix="days" /></FormField>
          <FormField v-slot="{ id }" label="Or as soon as the ratio is"><v-text-field :id="id" v-model="form.ratio" inputmode="decimal" autocomplete="off" placeholder="Optional" persistent-placeholder /></FormField>
        </div>
        <p v-if="mistake" class="mistake small" role="alert">{{ mistake }}</p>
        <p v-if="row.rule?.mode === 'Auto'" class="small soft mt-4">Changing this rule sets it back to Manual, so you can review what it would remove first.</p>
        <div class="d-flex flex-wrap align-center justify-end ga-3 mt-6">
          <ConfirmButton v-if="row.rule" :icon="mdiTrashCanOutline" label="Delete rule" class="mr-auto" @confirm="removeRule" />
          <v-btn variant="tonal" height="42" @click="isOpen = false">Cancel</v-btn>
          <v-btn type="submit" color="primary" height="42" :loading="isSaving" :disabled="mistake !== null">Save rule</v-btn>
        </div>
      </form>
    </v-card>
  </v-dialog>
</template>

<style scoped>
h2 {
  font-size: 1.25rem;
  font-weight: 700;
  margin-bottom: 4px;
  overflow-wrap: anywhere;
}

fieldset {
  border: 0;
  display: grid;
  gap: 8px;
  margin: 0;
  min-width: 0;
  padding: 0;
}

fieldset label {
  align-items: start;
  border: 1px solid var(--line);
  border-radius: 10px;
  cursor: pointer;
  display: flex;
  gap: 12px;
  padding: 11px 14px;
}

fieldset label:hover {
  background: var(--raised);
}

fieldset label.chosen {
  background: var(--chosen);
  border-color: var(--accent);
}

input[type='radio'] {
  accent-color: var(--accent);
  flex: none;
  height: 18px;
  margin-top: 3px;
  width: 18px;
}

.numbers {
  display: grid;
  gap: 16px;
  grid-template-columns: 1fr 1fr;
  margin-top: 18px;
}

.mistake {
  color: rgb(var(--v-theme-error));
  margin-top: 10px;
}
</style>
