<script setup lang="ts">
import { mdiClose } from '@mdi/js'
import { formatNumber, formatSize } from '@/format'

/** What can be done with the selected rows. It lies on top of the table, so the rows stay where they are while you select. */
defineProps<{ count: number; bytes: number; bytesText?: string }>()
defineEmits<{ clear: [] }>()
</script>

<template>
  <div class="selection-bar" role="toolbar" aria-label="Selected">
    <v-btn :icon="mdiClose" variant="text" size="small" aria-label="Clear selection" title="Clear selection" @click="$emit('clear')" />
    <span class="num what"><strong>{{ formatNumber(count) }} selected</strong><span class="soft">{{ formatSize(bytes) }}<span v-if="bytesText" class="more">{{ bytesText }}</span></span></span>
    <slot />
  </div>
</template>

<style scoped>
.selection-bar {
  align-items: center;
  background: var(--tip);
  border: 1px solid var(--line-strong);
  border-radius: 14px;
  bottom: 14px;
  box-shadow: var(--shadow);
  display: flex;
  flex-wrap: wrap;
  gap: 8px 12px;
  height: auto;
  left: 14px;
  max-width: calc(100% - 28px);
  padding: 9px 12px 9px 8px;
  position: absolute;
  width: max-content;
  z-index: 5;
}

.what {
  display: flex;
  flex-direction: column;
  font-size: 0.875rem;
  line-height: 1.35;
  margin-right: 14px;
}

@media (max-width: 700px) {
  .selection-bar {
    flex-wrap: nowrap;
    gap: 6px;
    left: 8px;
    max-width: calc(100% - 16px);
    padding-left: 4px;
  }

  .what {
    margin-right: 4px;
  }

  .more,
  .selection-bar :deep(.v-btn__prepend) {
    display: none;
  }
}
</style>
