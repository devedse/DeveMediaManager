<script setup lang="ts">
import { mdiAlertCircle, mdiCheckCircle, mdiContentSaveOutline, mdiDeleteOutline, mdiEyeOffOutline, mdiEyeOutline, mdiFlaskOutline, mdiInformationOutline } from '@mdi/js'
import { computed, reactive, ref, watch } from 'vue'
import { api, type Connection, type ConnectionInput, type ServiceDefinition } from '@/api'
import ConfirmButton from '@/components/ConfirmButton.vue'
import FormField from '@/components/FormField.vue'
import { formatAgoWithTime, formatDate, formatTime } from '@/format'
import { loadServices, notify, notifyError, watchServer } from '@/state'
import PlexServerFields from './PlexServerFields.vue'

/** The form of one server. Without a connection it adds a new one. */
const props = defineProps<{ definition: ServiceDefinition; connection: Connection | null }>()
const emit = defineEmits<{ close: [] }>()

const read = () => ({
  name: props.connection?.name ?? '',
  url: props.connection?.url ?? '',
  apiKey: '',
  username: props.connection?.username ?? '',
  password: '',
  acceptAnyCertificate: props.connection?.acceptAnyCertificate ?? false,
  usesKey: props.definition.credentials === 'LoginOrApiKey' ? (props.connection?.hasApiKey ?? false) : props.definition.credentials !== 'Login',
  plexSignIn: undefined as string | undefined,
  serverId: props.connection?.followsServer ? (props.connection.serverId ?? undefined) : undefined,
})
const form = reactive(read())
const saved = ref(JSON.stringify(form))
const isChanged = computed(() => JSON.stringify(form) !== saved.value)

const busy = ref<'test' | 'save' | 'remove' | null>(null)
const result = ref<{ succeeded: boolean; message: string; suggestedUrl: string | null } | null>(null)
const isKeyVisible = ref(false)
const isPlex = computed(() => props.definition.credentials === 'PlexSignIn')
const isHttps = computed(() => /^https:/i.test(form.url.trim()))
const host = computed(() => props.definition.key)

// What a test said is about what was filled in at that moment.
watch(form, () => (result.value = null))

const keyPage = computed(() => {
  if (!props.definition.keyPath) return undefined
  const url = form.url.trim().replace(/\/+$/, '')
  if (!url) return undefined
  return (url.includes('://') ? url : `http://${url}`) + props.definition.keyPath
})

const status = computed(() => {
  if (result.value) return { ...result.value, note: result.value.succeeded ? 'The test succeeded.' : 'The test failed.' }
  const connection = props.connection
  if (!connection?.checkedAt) return null
  const checked = `Checked ${formatAgoWithTime(connection.checkedAt)}.`
  if (connection.checkSucceeded === false) return { succeeded: false, message: connection.checkMessage ?? 'It does not work.', suggestedUrl: null, note: connection.downSince ? `Not working since ${formatDate(connection.downSince)} ${formatTime(connection.downSince)}. ${checked}` : checked }
  if (connection.syncProblem) return { succeeded: false, message: connection.syncProblem, suggestedUrl: null, note: 'This happened during the last sync.' }
  return { succeeded: true, message: connection.checkMessage ?? 'Connected', suggestedUrl: null, note: checked }
})

function toInput(): ConnectionInput {
  const isLogin = !form.usesKey
  return {
    type: props.definition.key,
    name: form.name,
    url: form.url,
    acceptAnyCertificate: form.acceptAnyCertificate && isHttps.value,
    ...(isLogin ? { username: form.username, password: form.password } : { apiKey: form.apiKey }),
    ...(isPlex.value ? { plexSignIn: form.plexSignIn, serverId: form.serverId } : {}),
  }
}

async function run(action: 'test' | 'save' | 'remove', work: () => Promise<void>) {
  busy.value = action
  try {
    await work()
  } catch (error) {
    result.value = { succeeded: false, message: (error as Error).message, suggestedUrl: null }
  } finally {
    busy.value = null
  }
}

const test = () => run('test', async () => void (result.value = await api.testService(toInput(), props.connection?.id)))

const save = () =>
  run('save', async () => {
    const connection = await api.saveService(toInput(), props.connection?.id)
    result.value = null
    await loadServices()
    notify(connection.checkSucceeded ? `${connection.name} is connected` : `${connection.name} was saved, but it does not work yet`)
    if (connection.checkSucceeded) watchServer()
    if (!props.connection) return emit('close')
    Object.assign(form, read())
    saved.value = JSON.stringify(form)
  })

const remove = () =>
  run('remove', async () => {
    await api.removeService(props.connection!.id)
    notify(`${props.connection!.name} is no longer connected`)
    await loadServices().catch(notifyError)
    watchServer()
  })
</script>

<template>
  <form class="panel card" :aria-label="connection?.name ?? `New ${definition.name} server`" autocomplete="off" @submit.prevent="save">
    <div class="head">
      <h2 class="truncate">{{ connection?.name ?? `New ${definition.name} server` }}</h2>
      <ConfirmButton v-if="connection" :icon="mdiDeleteOutline" label="Delete" :loading="busy === 'remove'" @confirm="remove" />
      <v-btn v-else variant="tonal" size="small" height="34" @click="emit('close')">Cancel</v-btn>
    </div>

    <FormField v-slot="{ id }" label="Server name"><v-text-field :id="id" v-model="form.name" :placeholder="definition.name" autocomplete="off" maxlength="100" /></FormField>

    <PlexServerFields v-if="isPlex" v-model:url="form.url" v-model:server-id="form.serverId" v-model:sign-in="form.plexSignIn" v-model:token="form.apiKey" :connection="connection" />
    <template v-else>
      <FormField label="Address">
        <template #default="{ id }"><v-text-field :id="id" v-model="form.url" :placeholder="`http://${host}:${definition.defaultPort}`" autocomplete="off" inputmode="url" spellcheck="false" /></template>
        <template #help>For example http://192.168.1.10:{{ definition.defaultPort }} or https://{{ host }}.example.com. If it has a base path, add it at the end.</template>
      </FormField>

      <v-btn-toggle v-if="definition.credentials === 'LoginOrApiKey'" v-model="form.usesKey" mandatory density="compact" variant="tonal" rounded="lg" class="method" aria-label="How to log in">
        <v-btn :value="false">Username and password</v-btn>
        <v-btn :value="true">API key</v-btn>
      </v-btn-toggle>

      <FormField v-if="form.usesKey" label="API key">
        <template #default="{ id }">
          <v-text-field
            :id="id"
            v-model="form.apiKey"
            :type="isKeyVisible ? 'text' : 'password'"
            :placeholder="connection?.hasApiKey ? 'Saved. Leave empty to keep it.' : ''"
            :append-inner-icon="isKeyVisible ? mdiEyeOffOutline : mdiEyeOutline"
            autocomplete="new-password"
            spellcheck="false"
            @click:append-inner="isKeyVisible = !isKeyVisible"
          />
        </template>
        <template #help>
          <a v-if="keyPage" :href="keyPage" target="_blank" rel="noopener noreferrer">Find it here: {{ definition.keyHelp }}</a>
          <template v-else>You find it at {{ definition.keyHelp }}</template>
        </template>
      </FormField>
      <div v-else class="pair">
        <FormField v-slot="{ id }" label="Username"><v-text-field :id="id" v-model="form.username" autocomplete="off" spellcheck="false" /></FormField>
        <FormField v-slot="{ id }" label="Password"><v-text-field :id="id" v-model="form.password" type="password" :placeholder="connection?.hasPassword ? 'Saved. Leave empty to keep it.' : ''" autocomplete="new-password" /></FormField>
      </div>
    </template>

    <v-checkbox v-model="form.acceptAnyCertificate" :disabled="!isHttps" class="certificate" label="Accept a self-signed certificate (only for https)" />

    <div class="status" aria-live="polite">
      <template v-if="status">
        <v-icon :icon="status.succeeded ? mdiCheckCircle : mdiAlertCircle" :color="status.succeeded ? 'success' : 'error'" size="20" />
        <div>
          <div class="message">{{ status.message }}</div>
          <v-btn v-if="status.suggestedUrl" size="small" variant="tonal" class="my-1" @click="form.url = status.suggestedUrl">Use {{ status.suggestedUrl }}</v-btn>
          <div class="small soft">{{ status.note }}</div>
        </div>
      </template>
      <template v-else>
        <v-icon :icon="mdiInformationOutline" size="20" class="soft" />
        <div class="small soft">Your key and password are stored encrypted, and never shown again.</div>
      </template>
    </div>

    <div class="buttons">
      <v-btn :prepend-icon="mdiFlaskOutline" variant="tonal" height="40" :loading="busy === 'test'" :disabled="busy !== null" @click="test">Test connection</v-btn>
      <v-btn type="submit" :prepend-icon="mdiContentSaveOutline" color="primary" height="40" :loading="busy === 'save'" :disabled="busy !== null || !isChanged">Save changes</v-btn>
    </div>
  </form>
</template>

<style scoped>
.card {
  display: flex;
  flex-direction: column;
  gap: 16px;
  min-width: 0;
}

.head {
  align-items: center;
  display: flex;
  gap: 12px;
  justify-content: space-between;
}

h2 {
  font-size: 1.1875rem;
  font-weight: 650;
}

.pair {
  display: grid;
  gap: 16px;
  grid-template-columns: repeat(auto-fit, minmax(180px, 1fr));
}

.method {
  height: 36px !important;
}

.certificate {
  margin: -6px 0 -8px -8px;
}

.certificate :deep(.v-label) {
  font-size: 0.875rem;
}

.status {
  border-top: 1px solid var(--line);
  display: flex;
  flex: 1 0 auto;
  font-size: 0.9375rem;
  gap: 10px;
  line-height: 1.45;
  min-height: 84px;
  padding-top: 14px;
}

.status .v-icon {
  flex: none;
  margin-top: 1px;
}

.message {
  overflow-wrap: anywhere;
}

.buttons {
  display: flex;
  flex-wrap: wrap;
  gap: 12px;
  justify-content: end;
}
</style>
