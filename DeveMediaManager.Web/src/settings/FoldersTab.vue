<script setup lang="ts">
import { mdiAlert, mdiCheckCircle, mdiClose, mdiFolderCogOutline, mdiFolderRemoveOutline, mdiPlus } from '@mdi/js'
import { computed, reactive, ref, shallowRef } from 'vue'
import { api, type Folders } from '@/api'
import MediaMissing from '@/cleanup/MediaMissing.vue'
import ConfirmButton from '@/components/ConfirmButton.vue'
import PlaceHolder from '@/components/PlaceHolder.vue'
import ServiceLogo from '@/components/ServiceLogo.vue'
import { formatSize, plural } from '@/format'
import { notify, notifyError, services } from '@/state'
import HiddenFolders from './HiddenFolders.vue'

/** Every service has its own name for the same folder. Here you see which folder is which, and you can correct it. */
type Service = Folders['services'][number]
const folders = shallowRef<Folders | null>(null)
const isSaving = ref(false)
const editing = reactive({ isOpen: false, service: null as Service | null, rows: [] as { service: string; here: string }[], problem: '' })

/** Where someone can leave out a library that has one of the folders that can't be seen. */
const librariesPage = computed(() => {
  const server = services.value?.connections.find((connection) => services.value?.definitions.some((definition) => definition.key === connection.type && definition.hasLibraries) && folders.value?.hidden.some((folder) => folder.services.includes(connection.name)))
  return server ? `/services/${server.type}#libraries` : undefined
})

/** What can't be seen has a link that depends on the services. Showing that later would move the rest, so it waits for both. */
const complete = computed(() => (services.value || !folders.value?.hidden.length ? folders.value : null))

const load = () => api.folders().then((value) => (folders.value = value), notifyError)
load()

function edit(service: Service) {
  const rows = service.folders.map(({ service, here }) => ({ service, here }))
  Object.assign(editing, { isOpen: true, service, rows: rows.length ? rows : [{ service: '', here: `${folders.value!.root}/` }], problem: '' })
}

async function forget() {
  isSaving.value = true
  try {
    await api.forgetMedia()
    await load()
    notify('Rules no longer wait for the media folder')
  } catch (error) {
    notifyError(error)
  } finally {
    isSaving.value = false
  }
}

async function save(rows: { service: string; here: string }[]) {
  isSaving.value = true
  editing.problem = ''
  try {
    await api.saveFolders(editing.service!.id, rows)
    await load()
    editing.isOpen = false
    notify(rows.length ? 'Folder mappings saved' : `The folder mappings of ${editing.service!.name} are detected automatically during the next sync`)
  } catch (error) {
    editing.problem = (error as Error).message
  } finally {
    isSaving.value = false
  }
}
</script>

<template>
  <template v-if="folders && !folders.isThere">
    <section v-if="folders.wasThere" class="panel status mb-6" aria-label="Media folder">
      <v-icon :icon="mdiAlert" color="warning" size="26" />
      <div class="flex-grow-1">
        <strong>The media folder is missing or empty</strong>
        <p class="small soft">It was available before, so automatic rules for movies and series are on hold. Check that the disk is mounted, then restart the container.</p>
      </div>
      <ConfirmButton :icon="mdiFolderRemoveOutline" label="Continue without it" :loading="isSaving" @confirm="forget" />
    </section>
    <MediaMissing text="DeveMediaManager needs it to see which files are in use, and to find leftovers and duplicates." />
  </template>
  <template v-else>
    <section class="panel status mb-6">
      <template v-if="complete">
        <v-icon :icon="complete.canWrite ? mdiCheckCircle : mdiAlert" :color="complete.canWrite ? 'success' : 'warning'" size="26" />
        <div>
          <strong>{{ complete.canWrite ? 'Media folder mounted' : 'The media folder is read-only' }}</strong>
          <p class="small soft">{{ complete.canWrite ? `${complete.root}, ${formatSize(complete.freeBytes)} free of ${formatSize(complete.totalBytes)}` : `Leftovers can't be removed and duplicates can't be hardlinked in ${complete.root}. Remove :ro from the volume, or set PUID and PGID to a user that can write there.` }}</p>
        </div>
      </template>
      <PlaceHolder v-else height="46px" />
    </section>

    <div :key="String(complete !== null)">
    <HiddenFolders v-if="complete?.hidden.length" :folders="complete.hidden" :libraries-page="librariesPage" class="mb-6" />
    <h2 class="panel-title mb-1">Folder mappings</h2>
    <p class="soft mb-4">The same folder can have a different path in every container. DeveMediaManager detects this by comparing files. Only change a mapping if it is wrong.</p>
    <template v-if="complete">
      <section v-for="service in complete.services" :key="service.id" class="panel service">
        <div class="head">
          <ServiceLogo :type="service.type" :size="28" />
          <h3>{{ service.name }}</h3>
          <v-btn :prepend-icon="mdiFolderCogOutline" variant="tonal" size="small" height="34" :aria-label="`Edit the folder mappings of ${service.name}`" @click="edit(service)">Edit</v-btn>
        </div>
        <p v-if="service.folders.length === 0" class="soft small">{{ service.wasLookedFor ? 'None of its files were found in the media folder. If they are there, set the mapping with Edit.' : 'Not detected yet. This happens during a sync.' }}</p>
        <ul v-else>
          <li v-for="folder in service.folders" :key="folder.service">
            <span class="path from">{{ folder.service }}</span><span class="soft">→</span><span class="path here">{{ folder.here }}</span>
            <span class="small" :class="folder.isCertain ? 'soft' : 'uncertain'">{{ folder.isChosen ? 'Set manually' : folder.isCertain ? `Detected, ${plural(folder.matches, 'file matches', 'files match')}` : 'Uncertain, not used' }}</span>
          </li>
        </ul>
      </section>
      <p v-if="complete.services.length === 0" class="soft">None of the connected services use folders.</p>
    </template>
    <template v-else><section v-for="i in 4" :key="i" class="panel service"><PlaceHolder height="58px" /></section></template>
    </div>
  </template>

  <v-dialog v-model="editing.isOpen" max-width="720">
    <v-card v-if="editing.service" class="pa-6" :aria-label="`Folder mappings of ${editing.service.name}`">
      <form @submit.prevent="save(editing.rows)">
        <h2 class="panel-title mb-1">Folder mappings of {{ editing.service.name }}</h2>
        <p class="soft mb-4">Left: the path in {{ editing.service.name }}. Right: the path of the same folder in DeveMediaManager.</p>
        <div v-for="(row, i) in editing.rows" :key="i" class="edit-row">
          <v-text-field v-model="row.service" :aria-label="`Folder ${i + 1} in ${editing.service.name}`" placeholder="/data/movies" autocomplete="off" />
          <span class="soft">→</span>
          <v-text-field v-model="row.here" :aria-label="`Folder ${i + 1} in DeveMediaManager`" :placeholder="`${folders?.root}/movies`" autocomplete="off" />
          <v-btn :icon="mdiClose" variant="text" size="small" :aria-label="`Remove folder ${i + 1}`" @click="editing.rows.splice(i, 1)" />
        </div>
        <v-btn :prepend-icon="mdiPlus" variant="text" size="small" height="34" @click="editing.rows.push({ service: '', here: `${folders?.root}/` })">Add folder</v-btn>
        <p v-if="editing.problem" class="uncertain mt-3" role="alert">{{ editing.problem }}</p>
        <div class="buttons">
          <v-btn variant="text" height="42" class="mr-auto" :disabled="isSaving || !editing.service.folders.some((folder) => folder.isChosen)" @click="save([])">Detect automatically</v-btn>
          <v-btn variant="tonal" height="42" @click="editing.isOpen = false">Cancel</v-btn>
          <v-btn type="submit" color="primary" height="42" :loading="isSaving" :disabled="editing.rows.length === 0">Save mappings</v-btn>
        </div>
      </form>
    </v-card>
  </v-dialog>
</template>

<style scoped>
.status {
  align-items: center;
  display: flex;
  flex-wrap: wrap;
  gap: 16px;
  min-height: 86px;
}

.service {
  margin-bottom: 14px;
  padding: 16px 20px;
}

.head {
  align-items: center;
  display: flex;
  gap: 12px;
}

h3 {
  flex-grow: 1;
  font-size: 1rem;
  font-weight: 650;
}

ul {
  display: grid;
  gap: 8px;
  list-style: none;
  margin-top: 12px;
}

li {
  align-items: baseline;
  display: grid;
  gap: 2px 14px;
  grid-template-columns: minmax(0, 1fr) auto minmax(0, 1fr) minmax(0, 200px);
}

.from,
.here {
  color: var(--ink);
}

.uncertain {
  color: rgb(var(--v-theme-warning));
}

.edit-row {
  align-items: center;
  display: flex;
  gap: 12px;
  margin-bottom: 10px;
}

.buttons {
  display: flex;
  flex-wrap: wrap;
  gap: 12px;
  justify-content: end;
  margin-top: 24px;
}

@media (max-width: 700px) {
  li {
    border-top: 1px solid var(--line);
    grid-template-columns: auto minmax(0, 1fr);
    padding-top: 8px;
  }

  .from,
  li .small {
    grid-column: 1 / -1;
  }

  .edit-row {
    flex-wrap: wrap;
    gap: 6px;
  }

  .edit-row > .v-input {
    flex: 1 1 100%;
  }
}
</style>
