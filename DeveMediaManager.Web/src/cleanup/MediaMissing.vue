<script setup lang="ts">
import { mdiHarddisk } from '@mdi/js'
import { useRoute } from 'vue-router'
import ScrollBars from '@/components/ScrollBars.vue'

/** The app needs to see the files themselves for this. Says what to add to the container. */
defineProps<{ text: string; isSmall?: boolean }>()
const isOnFolders = useRoute().path === '/settings/folders'
const compose = `services:
  devemediamanager:
    volumes:
      - ./config:/config
      - /path/to/your/data:/media`
</script>

<template>
  <section class="panel missing" :class="{ slim: isSmall }">
    <v-icon :icon="mdiHarddisk" size="34" color="accent" />
    <div class="text">
      <h2>Media folder not mounted</h2>
      <p>{{ text }} Mount one folder that contains both your library and your downloads. Don't mount them separately, because hardlinks don't work across volumes.</p>
      <div class="code"><pre>{{ compose }}</pre><ScrollBars /></div>
      <p class="small soft">DeveMediaManager detects automatically which paths your services use. To use the same path as in your other containers, mount it there and set <code>MediaDirectory</code> to that path.<template v-if="!isOnFolders"> See <router-link to="/settings/folders">Settings &gt; Folders</router-link>.</template></p>
    </div>
  </section>
</template>

<style scoped>
.missing {
  align-items: start;
  display: flex;
  gap: 20px;
}

.missing:not(.slim) {
  padding: 32px;
}

.text {
  flex: 1 1 0;
  max-width: 760px;
  min-width: 0;
}

h2 {
  font-size: 1.125rem;
  font-weight: 650;
  margin-bottom: 6px;
}

.code {
  margin: 14px 0;
  position: relative;
}

pre {
  background: var(--background);
  border: 1px solid var(--line);
  border-radius: 10px;
  font-family: ui-monospace, 'Cascadia Mono', Consolas, monospace;
  font-size: 0.8125rem;
  line-height: 1.55;
  overflow-x: auto;
  padding: 12px 16px;
}
</style>
