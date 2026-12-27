<script setup lang="ts">
import { mdiAlertCircle, mdiCheckCircle, mdiClose, mdiUploadOutline } from '@mdi/js'
import { computed, ref, watch } from 'vue'
import { api, type FoundSettings } from '@/api'
import FormField from '@/components/FormField.vue'
import ServiceLogo from '@/components/ServiceLogo.vue'
import { plural } from '@/format'
import { loadServices, watchServer } from '@/state'

/** Copies the services of Maintainerr, with their keys. The keys go from server to server and never come here. */
const isOpen = defineModel<boolean>({ required: true })

const url = ref('')
const found = ref<FoundSettings | null>(null)
const chosen = ref<number[]>([])
const results = ref<Map<number, { succeeded: boolean; message: string }> | null>(null)
const problem = ref('')
const busy = ref<'read' | 'import' | null>(null)
const picker = ref<HTMLInputElement>()

const title = computed(() => (results.value ? 'Import finished' : found.value ? 'Select services to import' : 'Import from Maintainerr'))

watch(isOpen, (open) => {
  if (!open) return
  found.value = null
  results.value = null
  problem.value = ''
})

async function run(action: 'read' | 'import', work: () => Promise<void>) {
  busy.value = action
  problem.value = ''
  try {
    await work()
  } catch (error) {
    problem.value = (error as Error).message
  } finally {
    busy.value = null
  }
}

const read = (source: string | File) =>
  run('read', async () => {
    found.value = await api.readMaintainerr(source)
    chosen.value = found.value.services.filter((service) => !service.connectedAs).map((service) => service.index)
  })

function upload(event: Event) {
  const input = event.target as HTMLInputElement
  const file = input.files?.[0]
  input.value = ''
  if (file) read(file)
}

const start = () =>
  run('import', async () => {
    const list = await api.importMaintainerr(found.value!.id, chosen.value)
    results.value = new Map(list.map((result) => [result.index, result]))
    await loadServices()
    watchServer()
  })
</script>

<template>
  <v-dialog v-model="isOpen" max-width="640" :persistent="busy !== null">
    <v-card class="dialog">
      <header>
        <h2>{{ title }}</h2>
        <v-btn :icon="mdiClose" variant="text" size="small" aria-label="Close" @click="isOpen = false" />
      </header>

      <div v-if="!found" class="body">
        <p class="soft">This copies the addresses and API keys of your services, so you don't have to enter them again. Maintainerr itself isn't changed.</p>
        <form @submit.prevent="read(url)">
          <FormField label="Address of Maintainerr">
            <template #default="{ id }"><v-text-field :id="id" v-model="url" placeholder="http://192.168.1.10:6246" autocomplete="off" inputmode="url" spellcheck="false" autofocus /></template>
            <template #help>DeveMediaManager reads the settings directly from Maintainerr.</template>
          </FormField>
          <v-btn type="submit" color="primary" height="40" class="mt-4" :loading="busy === 'read'" :disabled="!url.trim()">Read settings</v-btn>
        </form>
        <div class="or soft small"><span>or</span></div>
        <div class="d-flex flex-wrap align-center ga-4">
          <v-btn :prepend-icon="mdiUploadOutline" variant="tonal" height="40" :disabled="busy !== null" @click="picker?.click()">Upload a backup</v-btn>
          <span class="small soft upload">In Maintainerr: Settings → Backup Database.<br />Or the file maintainerr.sqlite from its data folder.</span>
          <input ref="picker" type="file" accept=".sqlite,.sqlite3,.db" hidden aria-label="Backup of Maintainerr" @change="upload" />
        </div>
      </div>

      <div v-else class="body">
        <p v-if="found.services.length === 0" class="soft">No services are configured in this Maintainerr.</p>
        <ul>
          <li v-for="service in found.services" :key="service.index">
            <v-checkbox v-if="!results" v-model="chosen" :value="service.index" :disabled="service.connectedAs !== null" :aria-label="service.name" class="flex-grow-0" />
            <v-icon v-else-if="results.has(service.index)" :icon="results.get(service.index)!.succeeded ? mdiCheckCircle : mdiAlertCircle" :color="results.get(service.index)!.succeeded ? 'success' : 'error'" class="mx-2" />
            <span v-else class="mx-5" />
            <ServiceLogo :type="service.type" :size="32" />
            <span class="service">
              <strong>{{ service.name }}</strong>
              <span class="small soft">{{ results?.get(service.index)?.message ?? (service.connectedAs ? `Already connected as ${service.connectedAs}` : service.url) }}</span>
            </span>
          </li>
        </ul>
        <p v-if="!results" class="small soft">Plex is not listed. Sign in with your Plex account on the Plex page instead, so your server is found again when its address changes.</p>
        <p v-else class="small soft">A sync has started. Services that failed were saved as well, so you can fix them on their own page.</p>
      </div>

      <p v-if="problem" class="problem" role="alert"><v-icon :icon="mdiAlertCircle" size="18" /> {{ problem }}</p>

      <footer>
        <template v-if="found && !results">
          <v-btn variant="tonal" height="40" :disabled="busy !== null" @click="found = null">Back</v-btn>
          <v-btn color="primary" height="40" :loading="busy === 'import'" :disabled="chosen.length === 0" @click="start">Import {{ plural(chosen.length, 'service') }}</v-btn>
        </template>
        <template v-else-if="results">
          <v-btn variant="tonal" height="40" to="/services/plex">Set up Plex</v-btn>
          <v-btn color="primary" height="40" @click="isOpen = false">Done</v-btn>
        </template>
      </footer>
    </v-card>
  </v-dialog>
</template>

<style scoped>
.dialog {
  display: flex;
  flex-direction: column;
  min-height: 470px;
  padding: 24px;
}

header {
  align-items: center;
  display: flex;
  justify-content: space-between;
  margin-bottom: 8px;
}

h2 {
  font-size: 1.375rem;
  font-weight: 700;
}

.body {
  display: grid;
  flex: 1 0 auto;
  align-content: start;
  gap: 20px;
}

.or {
  align-items: center;
  display: flex;
  gap: 14px;
}

.or::before,
.or::after {
  background: var(--line);
  content: '';
  flex: 1;
  height: 1px;
}

.upload {
  flex: 1 1 240px;
}

ul {
  list-style: none;
}

li {
  align-items: center;
  display: flex;
  gap: 12px;
  min-height: 62px;
  padding: 6px 0;
}

li + li {
  border-top: 1px solid var(--line);
}

.service {
  display: flex;
  flex: 1 1 0;
  flex-direction: column;
  min-width: 0;
  overflow-wrap: anywhere;
}

.problem {
  color: rgb(var(--v-theme-error));
  font-size: 0.9375rem;
  margin-top: 14px;
}

footer {
  display: flex;
  gap: 12px;
  justify-content: end;
  margin-top: 18px;
  min-height: 40px;
}
</style>
