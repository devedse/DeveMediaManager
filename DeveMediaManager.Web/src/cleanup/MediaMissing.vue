<script setup lang="ts">
import { mdiHarddisk } from '@mdi/js'
import { useRoute } from 'vue-router'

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
      <h2>Your media folder isn't connected</h2>
      <p>{{ text }} Give the container one folder that has both your library and your downloads. They have to be in the same one: a hard link can't go from one volume to another.</p>
      <pre>{{ compose }}</pre>
      <p class="small soft">The app finds out by itself what each service calls its folders. To use the same path here as in your other containers, mount it there and set <code>MediaDirectory</code> to that path.<template v-if="!isOnFolders"> See <router-link to="/settings/folders">Settings, Folders</router-link>.</template></p>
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

pre {
  background: var(--background);
  border: 1px solid var(--line);
  border-radius: 10px;
  font-family: ui-monospace, 'Cascadia Mono', Consolas, monospace;
  font-size: 0.8125rem;
  line-height: 1.55;
  margin: 14px 0;
  overflow-x: auto;
  padding: 12px 16px;
}
</style>
