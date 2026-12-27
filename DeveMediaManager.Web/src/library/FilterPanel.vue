<script setup lang="ts">
import { mdiChevronDown, mdiFilterRemoveOutline, mdiMagnify } from '@mdi/js'
import { computed, ref } from 'vue'
import FormField from '@/components/FormField.vue'
import HistogramSlider from '@/charts/HistogramSlider.vue'
import ChoiceField from './ChoiceField.vue'
import { countActive, noFilters, type ChoiceDefinition, type FilterResult, type Filters, type Prepared } from './filters'

const props = defineProps<{ prepared: Prepared; histograms: FilterResult['histograms']; /** Only on the tab with everything: a rule always skips what is excluded. */ canHideExcluded?: boolean }>()
const filters = defineModel<Filters>({ required: true })
const hideExcluded = defineModel<boolean>('hideExcluded', { default: false })

const active = computed(() => countActive(filters.value) + Number(props.canHideExcluded && hideExcluded.value))
const activeMore = computed(() => countActive(filters.value, false))
const isMoreOpen = ref(activeMore.value > 0)

const isUseful = (choice: ChoiceDefinition & { options: string[] }) => choice.options.length > 1 || (choice.isExclusion && choice.options.length > 0) || (filters.value.choices[choice.key]?.length ?? 0) > 0
const groups = computed(() =>
  [true, false].map((isMain) => ({
    isMain,
    sliders: props.prepared.sliders.filter((slider) => (slider.isMain ?? false) === isMain),
    choices: props.prepared.choices.filter((choice) => (choice.isMain ?? false) === isMain && (isMain || isUseful(choice))),
  })),
)

const requesters = [
  { title: 'Any', value: 'any' },
  { title: 'Has watched it', value: 'watched' },
  { title: 'Has not watched it', value: 'not-watched' },
]

function clear() {
  filters.value = noFilters()
  if (props.canHideExcluded) hideExcluded.value = false
}

function set<T extends 'ranges' | 'choices'>(part: T, key: keyof Filters[T], value: Filters[T][keyof Filters[T]] | undefined) {
  const next = { ...filters.value[part] }
  if (value === undefined) delete next[key]
  else next[key] = value
  filters.value = { ...filters.value, [part]: next }
}
</script>

<template>
  <div class="filters">
    <div class="head">
      <h2>Filters</h2>
      <v-btn variant="text" size="small" :prepend-icon="mdiFilterRemoveOutline" :disabled="active === 0" @click="clear">Clear{{ active ? ` ${active}` : '' }}</v-btn>
    </div>
    <v-text-field :model-value="filters.search" :prepend-inner-icon="mdiMagnify" placeholder="Search titles" aria-label="Search titles" clearable @update:model-value="(value: string | null) => (filters = { ...filters, search: value ?? '' })" />
    <v-checkbox v-if="canHideExcluded" v-model="hideExcluded" label="Hide excluded titles" class="hide-excluded" />

    <template v-for="group in groups" :key="String(group.isMain)">
      <button v-if="!group.isMain" type="button" class="more" :aria-expanded="isMoreOpen" @click="isMoreOpen = !isMoreOpen">
        <v-icon :icon="mdiChevronDown" size="20" :class="{ open: isMoreOpen }" />{{ isMoreOpen ? 'Fewer filters' : 'More filters' }}<span v-if="activeMore" class="count">{{ activeMore }}</span>
      </button>
      <template v-if="group.isMain || isMoreOpen">
        <HistogramSlider v-for="slider in group.sliders" :key="slider.key" :slider="slider" :counts="histograms[slider.key]!" :model-value="filters.ranges[slider.key]" @update:model-value="(value) => set('ranges', slider.key, value)" />
        <template v-for="choice in group.choices" :key="choice.key">
          <ChoiceField :title="choice.title" :options="choice.options" :label="choice.label" :model-value="filters.choices[choice.key]" @update:model-value="(value) => set('choices', choice.key, value)" />
          <FormField v-if="choice.key === 'requestedBy'" v-slot="{ id }" label="Requester">
            <v-select :id="id" :model-value="filters.requester" :items="requesters" @update:model-value="(value: Filters['requester']) => (filters = { ...filters, requester: value })" />
          </FormField>
        </template>
      </template>
    </template>
  </div>
</template>

<style scoped>
.filters {
  display: grid;
  gap: 18px;
}

.head {
  align-items: center;
  display: flex;
  height: 28px;
  justify-content: space-between;
}

.hide-excluded {
  height: 28px;
  margin: -8px 0 2px -6px;
}

h2 {
  font-size: 1.0625rem;
  font-weight: 650;
}

.more {
  align-items: center;
  border-top: 1px solid var(--line);
  color: var(--accent);
  display: flex;
  font-size: 0.875rem;
  font-weight: 600;
  gap: 6px;
  padding-top: 16px;
}

.more .v-icon {
  transition: transform 0.2s ease;
}

.more .open {
  transform: rotate(180deg);
}

.count {
  background: var(--raised);
  border-radius: 20px;
  font-size: 0.75rem;
  padding: 1px 8px;
}
</style>
