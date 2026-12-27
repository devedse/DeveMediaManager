<script setup lang="ts">
import { mdiEyeOffOutline } from '@mdi/js'
import { computed } from 'vue'
import type { HiddenFolder } from '@/api'
import { groupHidden, listOf } from '@/cleanup/problems'

/** The folders of the library that the app can't see, why that is, and what someone can do about it. */
const props = defineProps<{ folders: HiddenFolder[]; librariesPage?: string }>()
const groups = computed(() => groupHidden(props.folders))
const libraries = computed(() => [...new Set(props.folders.flatMap((folder) => folder.libraries))].sort())
</script>

<template>
  <section class="panel hidden" aria-label="Folders that can't be seen">
    <div>
      <h2 class="panel-title d-flex align-center ga-2 mb-1"><v-icon :icon="mdiEyeOffOutline" color="warning" size="22" />The app can't see all of your library</h2>
      <p class="soft">What it can't see may still use a download. Until that is known, no torrent or leftover is called unneeded.</p>
    </div>
    <div v-for="group in groups" :key="group.because" class="part">
      <h3>{{ group.title }}</h3>
      <ul>
        <li v-for="folder in group.folders" :key="folder.name + folder.detail"><span class="name">{{ folder.name }}</span><span class="small soft num">{{ folder.detail }}</span></li>
      </ul>
      <p class="small soft">{{ group.solution }}</p>
    </div>
    <div v-if="librariesPage" class="part leave">
      <div>
        <h3>Or leave them out</h3>
        <p class="small soft">For recordings and home videos, which never come from a download. {{ libraries.length ? `These are in ${listOf(libraries)}.` : 'You choose which libraries this app looks at.' }}</p>
      </div>
      <v-btn color="primary" height="40" :to="librariesPage">Choose libraries</v-btn>
    </div>
  </section>
</template>

<style scoped>
.hidden {
  display: grid;
  gap: 16px;
}

.part {
  border-top: 1px solid var(--line);
  display: grid;
  gap: 6px;
  padding-top: 14px;
}

h3 {
  font-size: 1rem;
  font-weight: 650;
}

ul {
  list-style: none;
}

li {
  align-items: baseline;
  display: flex;
  flex-wrap: wrap;
  gap: 0 16px;
  justify-content: space-between;
  padding: 3px 0;
}

.name {
  overflow-wrap: anywhere;
}

.leave {
  align-items: center;
  display: flex;
  flex-wrap: wrap;
  gap: 12px 16px;
}

.leave > div {
  flex: 1 1 300px;
}
</style>
