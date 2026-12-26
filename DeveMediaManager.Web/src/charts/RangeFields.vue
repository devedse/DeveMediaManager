<script setup lang="ts">
import { reactive, ref, watch } from 'vue'
import { monthsToDays } from '@/format'
import type { Range, Slider } from '@/library/filters'

/** The two ends of a range as numbers to type. Time has a unit that can be chosen. */
const props = defineProps<{ slider: Slider }>()
const model = defineModel<Range | undefined>({ required: true })
const emit = defineEmits<{ close: [] }>()

const units = { days: 1, weeks: 7, months: monthsToDays(1), years: 365 }
type Unit = keyof typeof units
const toDays = (value: number, unit: Unit) => (unit === 'months' ? monthsToDays(value) : unit === 'years' ? monthsToDays(value * 12) : Math.round(value * units[unit]))
const isTime = props.slider.unit === 'days'
const labels = isTime ? ['At least', 'At most'] : ['From', 'To']

const unit = ref<Unit>(isTime ? bestUnit() : 'days')
const text = reactive(['', ''])
fill()
watch(unit, fill)

function bestUnit(): Unit {
  const values = [...(model.value ?? [])].filter((value): value is number => value !== null)
  if (values.length === 0) return 'months'
  return (['years', 'months', 'weeks'] as const).find((name) => values.every((value) => [0.5, 1].some((part) => toDays(Math.round(value / units[name] / part) * part, name) === value))) ?? 'days'
}

function fill() {
  ;(model.value ?? [null, null]).forEach((value, i) => (text[i] = value === null ? '' : String(isTime ? Math.round((value / units[unit.value]) * 10) / 10 : value)))
}

function apply() {
  const values = text.map((value) => {
    const number = Number.parseFloat(String(value ?? '').replace(',', '.'))
    return Number.isFinite(number) && number >= 0 ? (isTime ? toDays(number, unit.value) : number) : null
  })
  const [from, to] = values as Range
  model.value = from === null && to === null ? undefined : from !== null && to !== null && from > to ? [to, from] : [from, to]
  emit('close')
}
</script>

<template>
  <form class="fields" @submit.prevent="apply">
    <v-text-field v-for="(label, i) in labels" :key="label" v-model="text[i]" :label="label" :suffix="isTime ? undefined : slider.unit" inputmode="decimal" :autofocus="i === 0" />
    <v-select v-if="isTime" v-model="unit" :items="Object.keys(units)" aria-label="Unit" class="wide" />
    <v-btn variant="tonal" @click="((model = undefined), emit('close'))">Any</v-btn>
    <v-btn type="submit" color="primary">Use this</v-btn>
  </form>
</template>

<style scoped>
.fields {
  display: grid;
  gap: 12px;
  grid-template-columns: 1fr 1fr;
}

.wide {
  grid-column: span 2;
}
</style>
