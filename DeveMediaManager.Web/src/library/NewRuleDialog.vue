<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import type { Kind } from '@/api'
import FormField from '@/components/FormField.vue'
import ScrollBars from '@/components/ScrollBars.vue'
import { plural } from '@/format'
import { countActive, noFilters, type Filters } from './filters'
import { suggestions } from './rules'

/** A new rule starts with the filters that are set now, or with a suggestion. It never removes anything by itself until you say so. */
const props = defineProps<{ kind: Kind; filters: Filters; isSaving: boolean }>()
const isOpen = defineModel<boolean>({ required: true })
const emit = defineEmits<{ save: [name: string, filters: Filters] }>()

const name = ref('')
const isNameTyped = ref(false)
const choice = ref('current')
const active = computed(() => countActive(props.filters))
const options = computed(() => [
  ...(active.value > 0 ? [{ key: 'current', name: 'Current filters', text: `Use the ${plural(active.value, 'filter')} that ${active.value === 1 ? 'is' : 'are'} set on the page now.` }] : []),
  ...suggestions.map((suggestion) => ({ key: suggestion.name, name: suggestion.name, text: suggestion.text })),
  { key: 'empty', name: 'No filters', text: 'Choose the filters yourself after adding the rule.' },
])

watch(isOpen, (open) => {
  if (!open) return
  isNameTyped.value = false
  name.value = ''
  choose(active.value > 0 ? 'current' : suggestions[0]!.name)
})

function choose(key: string) {
  choice.value = key
  if (!isNameTyped.value) name.value = suggestions.some((suggestion) => suggestion.name === key) ? key : ''
}

function save() {
  const suggestion = suggestions.find((option) => option.name === choice.value)
  // A library that is chosen now counts for the new rule as well: that is what is on the screen.
  const library = props.filters.choices.library
  const filters = suggestion ? { ...noFilters(), ...suggestion.filters, choices: library ? { library } : {} } : choice.value === 'current' ? props.filters : noFilters()
  emit('save', name.value.trim(), filters)
}
</script>

<template>
  <v-dialog v-model="isOpen" max-width="560" scrollable>
    <v-card aria-label="New rule">
      <form class="pa-6" @submit.prevent="save">
        <h2>New rule</h2>
        <p class="soft mb-5">A rule is a saved set of filters with its own tab. It starts on Manual, so nothing is removed automatically. You can change the filters later.</p>
        <fieldset>
          <legend>Which titles should it match?</legend>
          <label v-for="option in options" :key="option.key" :class="{ chosen: choice === option.key }">
            <input type="radio" name="start" :value="option.key" :checked="choice === option.key" @change="choose(option.key)" />
            <span><strong>{{ option.name }}</strong><span class="small soft d-block">{{ option.text }}</span></span>
          </label>
        </fieldset>
        <FormField v-slot="{ id }" label="Rule name" class="mt-5"><v-text-field :id="id" v-model="name" maxlength="60" autocomplete="off" placeholder="For example: Old movies" @input="isNameTyped = true" /></FormField>
        <div class="d-flex justify-end ga-3 mt-6">
          <v-btn variant="tonal" height="42" @click="isOpen = false">Cancel</v-btn>
          <v-btn type="submit" color="primary" height="42" :loading="isSaving" :disabled="!name.trim()">Add rule</v-btn>
        </div>
      </form>
      <ScrollBars />
    </v-card>
  </v-dialog>
</template>

<style scoped>
form {
  overflow-y: auto;
}

h2 {
  font-size: 1.25rem;
  font-weight: 700;
  margin-bottom: 6px;
}

fieldset {
  border: 0;
  display: grid;
  gap: 8px;
  margin: 0;
  min-width: 0;
  padding: 0;
}

legend {
  font-size: 0.875rem;
  font-weight: 600;
  margin-bottom: 8px;
}

label {
  align-items: start;
  border: 1px solid var(--line);
  border-radius: 10px;
  cursor: pointer;
  display: flex;
  gap: 12px;
  padding: 11px 14px;
}

label:hover {
  background: var(--raised);
}

label.chosen {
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
</style>
