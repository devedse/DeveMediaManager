<script setup lang="ts">
import { mdiPlus } from '@mdi/js'
import type { RouteLocationRaw } from 'vue-router'
import type { TitleRule } from '@/api'
import ModeBadge from '@/components/ModeBadge.vue'
import PlaceHolder from '@/components/PlaceHolder.vue'
import { formatNumber } from '@/format'
import { vMore } from '@/more'

/** Everything, then a tab per rule that shows whether it is automatic, and what is excluded at the end. */
defineProps<{ rules: TitleRule[] | null; current: number | 'all' | 'excluded'; changed: (rule: TitleRule) => boolean; allText: string; excluded: number }>()
defineEmits<{ add: [] }>()
const to = (query: Record<string, string>): RouteLocationRaw => ({ query })
</script>

<template>
  <div v-more class="tabs" role="navigation" aria-label="Rules">
    <router-link :to="to({})" :class="{ active: current === 'all' }" :aria-current="current === 'all' ? 'page' : undefined">{{ allText }}</router-link>
    <template v-if="rules">
      <router-link v-for="rule in rules" :key="rule.id" :to="to({ rule: String(rule.id) })" :class="{ active: current === rule.id }" :aria-current="current === rule.id ? 'page' : undefined">
        <span class="truncate">{{ rule.name }}</span><span v-if="changed(rule)" class="dot" title="Unsaved changes" /><ModeBadge :mode="rule.mode" :is-paused="rule.pausedBecause !== null" />
      </router-link>
      <button type="button" @click="$emit('add')"><v-icon :icon="mdiPlus" size="19" />New rule</button>
      <router-link :to="to({ tab: 'excluded' })" class="last" :class="{ active: current === 'excluded' }" :aria-current="current === 'excluded' ? 'page' : undefined">Excluded<span class="num count">{{ formatNumber(excluded) }}</span></router-link>
    </template>
    <span v-else class="loading"><PlaceHolder :width="220" /></span>
  </div>
</template>

<style scoped>
.tabs {
  border-bottom: 1px solid var(--line-strong);
  display: flex;
  flex: none;
  gap: 4px;
  height: 46px;
  overflow: auto hidden;
  scrollbar-width: none;
}

.tabs > * {
  align-items: center;
  border-bottom: 3px solid transparent;
  color: var(--ink-soft);
  display: flex;
  flex: none;
  font-weight: 600;
  gap: 9px;
  max-width: 340px;
  padding: 0 14px;
  text-decoration: none;
  white-space: nowrap;
}

.tabs > *:not(.loading):hover,
.tabs > *:focus-visible {
  background: var(--raised);
  border-radius: 9px 9px 0 0;
  color: var(--ink);
  outline: none;
}

.tabs > *:focus-visible {
  box-shadow: 0 0 0 2px var(--accent) inset;
}

.tabs > .active {
  border-color: var(--accent);
  color: var(--ink);
}

.last {
  margin-left: auto;
}

.count {
  background: var(--raised);
  border-radius: 20px;
  font-size: 0.75rem;
  padding: 1px 8px;
}

.dot {
  background: var(--accent);
  border-radius: 50%;
  height: 8px;
  width: 8px;
}
</style>
