<script setup lang="ts">
import { mdiContentSaveOutline, mdiRefresh } from '@mdi/js'
import { computed, onMounted, ref, shallowRef, useTemplateRef, watch } from 'vue'
import { useRoute } from 'vue-router'
import { api, type Connection, type ServerLibrary } from '@/api'
import PlaceHolder from '@/components/PlaceHolder.vue'
import { formatSize, plural } from '@/format'
import { notify, sync, useRowCount, watchServer } from '@/state'

/** The libraries of a media server. What someone leaves out is on no page, and nothing removes it. */
const props = defineProps<{ connection: Connection }>()
/** How high this panel is, is known. What comes below it can be drawn now without moving later. */
const emit = defineEmits<{ sized: [] }>()
const libraries = shallowRef<ServerLibrary[] | null>(null)
const used = ref<string[]>([])
const problem = ref('')
const isSaving = ref(false)
const rows = useRowCount(`libraries.${props.connection.id}`, 3)

const usedOf = (list: ServerLibrary[]) => list.filter((library) => !library.isLeftOut).map((library) => library.id)
const isChanged = computed(() => libraries.value !== null && libraries.value.some((library) => library.isLeftOut === used.value.includes(library.id)))

async function load() {
  // What someone is choosing right now stays.
  const wasChanged = isChanged.value
  try {
    const loaded = await api.libraries(props.connection.id)
    libraries.value = loaded
    if (!wasChanged) used.value = usedOf(loaded)
    problem.value = ''
    rows.remember(loaded.length)
  } catch (error) {
    problem.value = (error as Error).message
  }
  emit('sized')
}

async function save() {
  isSaving.value = true
  try {
    await api.leaveOut(props.connection.id, libraries.value!.filter((library) => !used.value.includes(library.id)).map((library) => library.id))
    libraries.value = libraries.value!.map((library) => ({ ...library, isLeftOut: !used.value.includes(library.id) }))
    problem.value = ''
    notify('The libraries are saved. The app looks at everything again now')
    watchServer()
  } catch (error) {
    problem.value = (error as Error).message
  } finally {
    isSaving.value = false
  }
}

const route = useRoute()
const panel = useTemplateRef('panel')
onMounted(() => {
  if (rows.isKnown) emit('sized')
  if (route.hash === '#libraries') panel.value?.scrollIntoView()
})

watch(() => [sync.version, props.connection.url, props.connection.checkSucceeded], load, { immediate: true })
</script>

<template>
  <form ref="panel" class="panel libraries" :aria-label="`Libraries of ${connection.name}`" @submit.prevent="save">
    <div>
      <h2 class="truncate">Libraries of {{ connection.name }}</h2>
      <p class="soft">Take away the check from what this app doesn't have to look at, such as recordings. It is then on no page, and no rule finds it. Its files stay in use, so no download that it needs is called unneeded.</p>
    </div>
    <ul v-if="libraries" :key="'libraries'">
      <li v-for="library in libraries" :key="library.id">
        <v-checkbox v-model="used" :value="library.id" :label="library.name" />
        <span class="small soft num">{{ library.titles === null ? (library.kind === 'Movie' ? 'Movies' : 'Series') : `${plural(library.titles, library.kind === 'Movie' ? 'movie' : 'series', library.kind === 'Movie' ? 'movies' : 'series')}, ${formatSize(library.sizeBytes)}` }}</span>
      </li>
      <li v-if="libraries.length === 0" class="soft">There are no libraries with movies or series in it.</li>
    </ul>
    <ul v-else :key="'loading'"><li v-for="i in Math.max(1, rows.expected)" :key="i"><PlaceHolder v-if="!problem" height="24px" /></li></ul>
    <p v-if="problem" class="problem" role="alert">{{ problem }}</p>
    <div v-if="libraries || problem || rows.isKnown" class="buttons">
      <v-btn v-if="!libraries && problem" :prepend-icon="mdiRefresh" variant="tonal" height="40" @click="load">Try again</v-btn>
      <v-btn type="submit" :prepend-icon="mdiContentSaveOutline" color="primary" height="40" :loading="isSaving" :disabled="!isChanged">Save libraries</v-btn>
    </div>
  </form>
</template>

<style scoped>
.libraries {
  display: flex;
  flex-direction: column;
  gap: 14px;
  min-width: 0;
  scroll-margin-top: 80px; /* Below the bar at the top. */
}

h2 {
  font-size: 1.1875rem;
  font-weight: 650;
  margin-bottom: 6px;
}

ul {
  list-style: none;
}

li {
  align-items: center;
  border-top: 1px solid var(--line);
  display: flex;
  gap: 12px;
  justify-content: space-between;
  min-height: 46px;
}

li .v-checkbox {
  margin-left: -8px;
  min-width: 0;
}

li .num {
  flex: none;
}

.problem {
  color: rgb(var(--v-theme-error));
  overflow-wrap: anywhere;
}

.buttons {
  display: flex;
  flex-wrap: wrap;
  gap: 12px;
  justify-content: end;
  margin-top: auto;
}
</style>
