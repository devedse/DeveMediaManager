<script setup lang="ts">
import { mdiEyeOffOutline } from '@mdi/js'
import type { HiddenFolder } from '@/api'
import { explainHidden } from '@/cleanup/problems'

/** The folders of the library that the app can't see, why that is, and what someone can do about it. */
defineProps<{ folders: HiddenFolder[]; librariesPage?: string }>()
</script>

<template>
  <section class="panel hidden" aria-label="Folders that can't be seen">
    <h2 class="panel-title d-flex align-center ga-2"><v-icon :icon="mdiEyeOffOutline" color="warning" size="22" />The app can't see all of your library</h2>
    <p class="soft">What is in {{ folders.length === 1 ? 'this folder' : 'these folders' }} can still use a download. As long as that isn't known, no torrent or leftover is called unneeded.</p>
    <ul>
      <li v-for="folder in folders" :key="`${folder.folder} ${folder.services}`">
        <strong>{{ explainHidden(folder).title }}</strong>
        <span>{{ explainHidden(folder).reason }} {{ explainHidden(folder).what }}</span>
        <span class="small soft">{{ explainHidden(folder).solution }}</span>
      </li>
    </ul>
    <div v-if="librariesPage && folders.some((folder) => folder.libraries.length)" class="leave">
      <p>Are these recordings, or something else that never comes from a download? Then you can leave out the whole library.</p>
      <v-btn color="primary" height="40" :to="librariesPage">Choose libraries</v-btn>
    </div>
  </section>
</template>

<style scoped>
.hidden {
  display: grid;
  gap: 10px;
}

ul {
  display: grid;
  list-style: none;
}

li {
  border-top: 1px solid var(--line);
  display: grid;
  gap: 2px;
  padding: 12px 0;
}

strong {
  font-weight: 650;
  overflow-wrap: anywhere;
}

.leave {
  align-items: center;
  border-top: 1px solid var(--line);
  display: flex;
  flex-wrap: wrap;
  gap: 12px 16px;
  padding-top: 14px;
}

.leave p {
  flex: 1 1 320px;
}
</style>
