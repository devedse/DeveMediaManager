<script setup lang="ts">
import { mdiAlert, mdiClose } from '@mdi/js'
import { computed, ref, watch } from 'vue'
import { formatSize } from '@/format'
import FormField from './FormField.vue'
import PlaceHolder from './PlaceHolder.vue'
import ScrollBars from './ScrollBars.vue'

export interface ConfirmItem {
  key: string | number
  title: string
  note?: string | null
  bytes: number
}

/** Shows everything that is about to happen, before it happens. A long list also asks for the number, so nobody presses the button without looking. */
const props = defineProps<{
  title: string
  items: ConfirmItem[] | null
  confirmText: string
  warnings?: (string | null | undefined | false)[]
  isSaving?: boolean
  isBlocked?: boolean
  /** For what can be undone, or removes nothing. */
  isHarmless?: boolean
}>()
const isOpen = defineModel<boolean>({ required: true })
const emit = defineEmits<{ confirm: [] }>()

const MANY = 20
const typed = ref('')
const needsNumber = computed(() => !props.isHarmless && !props.isBlocked && (props.items?.length ?? 0) > MANY)
const isAgreed = computed(() => !needsNumber.value || typed.value.replace(/[^\d]/g, '') === String(props.items!.length))
/** The biggest ones first: those matter most. */
const sorted = computed(() => props.items?.toSorted((a, b) => b.bytes - a.bytes) ?? [])
const shownWarnings = computed(() => props.warnings?.filter((warning): warning is string => !!warning) ?? [])
watch(isOpen, () => (typed.value = ''))
</script>

<template>
  <v-dialog v-model="isOpen" max-width="640" scrollable :persistent="isSaving">
    <v-card :aria-label="title" class="dialog">
      <form class="form" @submit.prevent="isAgreed && !isBlocked && items && emit('confirm')">
        <header>
          <h2>{{ title }}</h2>
          <v-btn :icon="mdiClose" variant="text" size="small" aria-label="Close" :disabled="isSaving" @click="isOpen = false" />
        </header>
        <div class="text"><slot /></div>
        <p v-for="warning in shownWarnings" :key="warning" class="warning"><v-icon :icon="mdiAlert" color="warning" size="20" /><span>{{ warning }}</span></p>
        <div v-if="items?.length !== 0" class="list" :style="{ height: `${items ? Math.min(7, items.length) * 52 : 156}px` }">
          <template v-if="!items"><div v-for="i in 3" :key="i" class="row"><PlaceHolder width="60%" /></div></template>
          <template v-else>
            <v-virtual-scroll :items="sorted" :item-height="52" height="100%">
              <template #default="{ item }">
                <div class="row">
                  <span class="name"><span class="truncate font-weight-medium d-block" :title="item.title">{{ item.title }}</span><span v-if="item.note" class="small soft truncate d-block" :title="item.note">{{ item.note }}</span></span>
                  <span class="num small">{{ formatSize(item.bytes) }}</span>
                </div>
              </template>
            </v-virtual-scroll>
            <ScrollBars />
          </template>
        </div>
        <FormField v-if="needsNumber && items" v-slot="{ id }" :label="`Type ${items.length} to confirm`"><v-text-field :id="id" v-model="typed" inputmode="numeric" autocomplete="off" class="number" /></FormField>
        <footer>
          <slot name="actions" />
          <v-btn variant="tonal" height="42" :disabled="isSaving" @click="isOpen = false">Cancel</v-btn>
          <v-btn type="submit" :color="isHarmless ? 'primary' : 'danger'" height="42" :loading="isSaving" :disabled="!items || !isAgreed || isBlocked">{{ confirmText }}</v-btn>
        </footer>
      </form>
      <ScrollBars />
    </v-card>
  </v-dialog>
</template>

<style scoped>
form {
  display: flex;
  flex-direction: column;
  gap: 16px;
  max-height: calc(100dvh - 60px);
  overflow-y: auto;
  padding: 24px;
}

header {
  align-items: start;
  display: flex;
  gap: 12px;
  justify-content: space-between;
}

h2 {
  font-size: 1.25rem;
  font-weight: 700;
  letter-spacing: -0.01em;
  line-height: 1.35;
}

.text:empty {
  display: none;
}

.warning {
  align-items: start;
  background: var(--raised);
  border-radius: 10px;
  display: flex;
  font-size: 0.9375rem;
  gap: 12px;
  padding: 12px 14px;
}

.list {
  background: var(--background);
  border: 1px solid var(--line);
  border-radius: 10px;
  box-sizing: content-box;
  flex: none;
  position: relative;
}

.row {
  align-items: center;
  border-bottom: 1px solid var(--line);
  display: flex;
  gap: 16px;
  height: 52px;
  padding: 0 18px 0 14px;
}

.name {
  flex: 1 1 0;
  line-height: 1.35;
  min-width: 0;
}

.number {
  max-width: 180px;
}

footer {
  display: flex;
  flex-wrap: wrap;
  gap: 12px;
  justify-content: end;
}
</style>
