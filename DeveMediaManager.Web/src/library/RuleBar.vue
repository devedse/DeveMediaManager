<script setup lang="ts">
import { mdiAlert, mdiContentSaveOutline, mdiPencilOutline, mdiTrashCanOutline, mdiUndo } from '@mdi/js'
import { computed } from 'vue'
import type { RemovalMode, TitleRule } from '@/api'
import ConfirmButton from '@/components/ConfirmButton.vue'
import ModeSwitch from '@/components/ModeSwitch.vue'
import { formatAgoWithTime, plural } from '@/format'

/** What a rule does, and everything that you can do with it. */
const props = defineProps<{ rule: TitleRule; count: number; uncertain: string[]; excluded: number; isChanged: boolean; isSaving: boolean; titles: string }>()
defineEmits<{ mode: [mode: RemovalMode]; save: []; undo: []; rename: []; delete: []; removeAll: [] }>()

const status = computed(() => {
  const { rule } = props
  if (props.isChanged) return rule.mode === 'Auto' ? 'You changed the filters. Until you save them, the rule works with the old ones.' : 'You changed the filters. Save them to keep them in this rule.'
  if (rule.mode === 'Manual') return 'These filters stay here, and nothing is removed until you do it yourself.'
  const last = rule.lastRunAt ? ` ${formatAgoWithTime(rule.lastRunAt).replace(/^./, (letter) => letter.toUpperCase())}: ${rule.lastResult}` : ''
  return `Removes what it finds by itself, after every sync.${last}`
})
const notes = computed(() =>
  [
    props.excluded > 0 && `${plural(props.excluded, 'title')} that it would find ${props.excluded === 1 ? 'is' : 'are'} excluded.`,
    ...props.uncertain,
    props.uncertain.length > 0 && 'You can remove those by hand, but it never happens by itself.',
  ].filter((note) => !!note),
)
</script>

<template>
  <section class="panel rule-bar" :aria-label="`The rule ${rule.name}`">
    <ModeSwitch :mode="rule.mode" :disabled="isSaving" @choose="$emit('mode', $event)" />
    <div class="text">
      <p v-if="rule.pausedBecause" class="paused"><v-icon :icon="mdiAlert" size="18" color="warning" /><span><strong>Paused.</strong> {{ rule.pausedBecause }} <button type="button" class="link" @click="$emit('mode', 'Auto')">Look at the list</button></span></p>
      <p v-else>{{ status }}</p>
      <p v-for="note in notes" :key="String(note)" class="small soft">{{ note }}</p>
    </div>
    <div class="buttons">
      <template v-if="isChanged">
        <v-btn :prepend-icon="mdiContentSaveOutline" color="primary" height="40" :loading="isSaving" @click="$emit('save')">Save filters</v-btn>
        <v-btn :prepend-icon="mdiUndo" variant="tonal" height="40" :disabled="isSaving" @click="$emit('undo')">Undo</v-btn>
      </template>
      <v-btn v-else-if="rule.mode === 'Manual'" :prepend-icon="mdiTrashCanOutline" variant="tonal" height="40" :disabled="count === 0" @click="$emit('removeAll')">Remove all {{ titles === 'series' ? plural(count, 'series', 'series') : plural(count, 'movie') }}</v-btn>
      <v-btn :icon="mdiPencilOutline" variant="text" size="small" aria-label="Rename the rule" title="Rename the rule" @click="$emit('rename')" />
      <ConfirmButton :icon="mdiTrashCanOutline" label="Delete rule" title="Only the rule. The titles stay." @confirm="$emit('delete')" />
    </div>
  </section>
</template>

<style scoped>
.rule-bar {
  align-items: center;
  display: flex;
  flex: none;
  flex-wrap: wrap;
  gap: 12px 20px;
  min-height: 72px;
  padding: 12px 16px;
}

.text {
  flex: 1 1 320px;
  font-size: 0.9375rem;
}

.paused {
  display: flex;
  gap: 9px;
}

.link {
  color: var(--accent);
}

.buttons {
  align-items: center;
  display: flex;
  flex-wrap: wrap;
  gap: 10px;
}
</style>
