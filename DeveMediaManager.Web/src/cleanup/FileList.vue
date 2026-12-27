<script setup lang="ts">
import { mdiFileOutline, mdiLinkVariant } from '@mdi/js'
import type { FileUse } from '@/api'
import PlaceHolder from '@/components/PlaceHolder.vue'
import { formatSize, plural } from '@/format'

/** Files with where else the same file is used. */
defineProps<{ files: FileUse[] | null; expected: number }>()
const MOST = 100
</script>

<template>
  <ul class="files">
    <template v-if="files">
      <li v-for="file in files.slice(0, MOST)" :key="file.path">
        <v-icon :icon="file.usedAt ? mdiLinkVariant : mdiFileOutline" size="17" :color="file.usedAt ? 'accent' : undefined" class="mt-1" />
        <span class="names"><span class="path">{{ file.path }}</span><span v-if="file.usedAt" class="path used">In use: {{ file.usedAt }}</span></span>
        <span class="num small text-no-wrap">{{ formatSize(file.sizeBytes) }}</span>
      </li>
      <li v-if="files.length > MOST" class="small soft">and {{ plural(files.length - MOST, 'more file', 'more files') }}</li>
    </template>
    <template v-else><li v-for="i in Math.min(expected, 8)" :key="i"><PlaceHolder width="70%" /></li></template>
  </ul>
</template>

<style scoped>
.files {
  display: grid;
  gap: 4px;
  list-style: none;
}

li {
  align-items: start;
  display: flex;
  gap: 10px;
  min-height: 24px;
}

.names {
  display: flex;
  flex: 1 1 0;
  flex-direction: column;
  min-width: 0;
}

.used {
  color: var(--accent);
}
</style>
