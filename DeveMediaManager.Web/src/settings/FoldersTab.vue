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
    notify(rows.length ? 'The folders are saved' : `The folders of ${editing.service!.name} are found by themselves again after the next sync`)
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
        <strong>Your media folder was here before, and now it is gone or empty</strong>
        <p class="small soft">Automatic rules for movies and series wait until it is back. Check that the disk is mounted, and start the container again.</p>
      </div>
      <ConfirmButton :icon="mdiFolderRemoveOutline" label="I took it away" :loading="isSaving" @confirm="forget" />
    </section>
    <MediaMissing text="The app needs it to see which files are still used, and to find leftovers and duplicates." />
  </template>
  <template v-else>
    <section class="panel status mb-6">
      <template v-if="complete">
        <v-icon :icon="complete.canWrite ? mdiCheckCircle : mdiAlert" :color="complete.canWrite ? 'success' : 'warning'" size="26" />
        <div>
          <strong>{{ complete.canWrite ? 'Your media folder is connected' : 'The app can only read your media folder' }}</strong>
          <p class="small soft">{{ complete.canWrite ? `${complete.root}, with ${formatSize(complete.freeBytes)} free of ${formatSize(complete.totalBytes)}.` : `It can't remove leftovers or link duplicates in ${complete.root}. Remove :ro from the volume, or set PUID and PGID to the owner of the files.` }}</p>
        </div>
      </template>
      <PlaceHolder v-else height="46px" />
    </section>

    <div :key="String(complete !== null)">
    <HiddenFolders v-if="complete?.hidden.length" :folders="complete.hidden" :libraries-page="librariesPage" class="mb-6" />
    <h2 class="panel-title mb-1">What your services call their folders</h2>
    <p class="soft mb-4">The same folder can have another name in every container. The app compares the files to find out which is which. Only change this when it is wrong.</p>
    <template v-if="complete">
      <section v-for="service in complete.services" :key="service.id" class="panel service">
        <div class="head">
          <ServiceLogo :type="service.type" :size="28" />
          <h3>{{ service.name }}</h3>
          <v-btn :prepend-icon="mdiFolderCogOutline" variant="tonal" size="small" height="34" :aria-label="`Change the folders of ${service.name}`" @click="edit(service)">Change</v-btn>
        </div>
        <p v-if="service.folders.length === 0" class="soft small">{{ service.wasLookedFor ? `None of its files or folders are in the media folder. Are they? Then choose its folder with Change.` : `The app hasn't looked for its folder yet. That happens during a sync.` }}</p>
        <ul v-else>
          <li v-for="folder in service.folders" :key="folder.service">
            <span class="path from">{{ folder.service }}</span><span class="soft">is</span><span class="path here">{{ folder.here }}</span>
            <span class="small" :class="folder.isCertain ? 'soft' : 'uncertain'">{{ folder.isChosen ? 'Chosen by you' : folder.isCertain ? `Found, ${plural(folder.matches, 'file is', 'files are')} the same` : 'Not certain, so it is not used' }}</span>
          </li>
        </ul>
      </section>
      <p v-if="complete.services.length === 0" class="soft">No service with folders is connected yet.</p>
    </template>
    <template v-else><section v-for="i in 4" :key="i" class="panel service"><PlaceHolder height="58px" /></section></template>
    </div>
  </template>

  <v-dialog v-model="editing.isOpen" max-width="720">
    <v-card v-if="editing.service" class="pa-6" :aria-label="`Folders of ${editing.service.name}`">
      <form @submit.prevent="save(editing.rows)">
        <h2 class="panel-title mb-1">Folders of {{ editing.service.name }}</h2>
        <p class="soft mb-4">On the left the folder as {{ editing.service.name }} calls it, on the right the same folder as this app sees it.</p>
        <div v-for="(row, i) in editing.rows" :key="i" class="edit-row">
          <v-text-field v-model="row.service" :aria-label="`Folder ${i + 1} in ${editing.service.name}`" placeholder="/data/movies" autocomplete="off" />
          <span class="soft">is</span>
          <v-text-field v-model="row.here" :aria-label="`Folder ${i + 1} here`" :placeholder="`${folders?.root}/movies`" autocomplete="off" />
          <v-btn :icon="mdiClose" variant="text" size="small" :aria-label="`Remove folder ${i + 1}`" @click="editing.rows.splice(i, 1)" />
        </div>
        <v-btn :prepend-icon="mdiPlus" variant="text" size="small" height="34" @click="editing.rows.push({ service: '', here: `${folders?.root}/` })">Add a folder</v-btn>
        <p v-if="editing.problem" class="uncertain mt-3" role="alert">{{ editing.problem }}</p>
        <div class="buttons">
          <v-btn variant="text" height="42" class="mr-auto" :disabled="isSaving || !editing.service.folders.some((folder) => folder.isChosen)" @click="save([])">Find them by itself</v-btn>
          <v-btn variant="tonal" height="42" @click="editing.isOpen = false">Cancel</v-btn>
          <v-btn type="submit" color="primary" height="42" :loading="isSaving" :disabled="editing.rows.length === 0">Save folders</v-btn>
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
