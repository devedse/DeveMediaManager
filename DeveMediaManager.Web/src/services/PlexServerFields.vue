<script setup lang="ts">
import { mdiOpenInNew } from '@mdi/js'
import { computed, onBeforeUnmount, ref } from 'vue'
import { api, ApiError, type Connection, type PlexServer } from '@/api'
import FormField from '@/components/FormField.vue'
import ServiceLogo from '@/components/ServiceLogo.vue'
import { formatAgo } from '@/format'

/** Which Plex server to use: chosen from the account of the user, or entered by hand. */
const props = defineProps<{ connection: Connection | null }>()
const url = defineModel<string>('url', { required: true })
const serverId = defineModel<string | undefined>('serverId', { required: true })
const signIn = defineModel<string | undefined>('signIn', { required: true })
const token = defineModel<string>('token', { required: true })

const isManual = ref(props.connection !== null && !props.connection.followsServer)
const servers = ref<PlexServer[] | null>(null)
const step = ref<'idle' | 'waiting' | 'loading'>('idle')
const signInUrl = ref('')
const problem = ref('')
const isBlocked = ref(false)
let popup: Window | null = null
let timer = 0
let attempt = 0

const kinds = { Local: 'Local network', LocalSecure: 'Local network, encrypted', Remote: 'Internet', Relay: 'Plex relay, slow' }
// Servers can have the same name: Plex keeps an old installation in the account after it was replaced.
const choices = computed(() => servers.value?.map((item) => ({ value: item.id, title: item.name, subtitle: describe(item) })) ?? [])
const server = computed(() => servers.value?.find((item) => item.id === serverId.value))
const addresses = computed(() => server.value?.addresses.map((address) => ({ value: address.url, title: address.url, subtitle: `${kinds[address.kind]}, responds in ${address.milliseconds} ms` })) ?? [])

function stop() {
  attempt++
  clearTimeout(timer)
  step.value = 'idle'
}

async function start() {
  stop()
  const current = attempt
  problem.value = ''
  step.value = 'waiting'
  // Opened right away and filled later: browsers block a window that doesn't open directly after a click.
  popup = window.open('', 'plex-sign-in', 'width=620,height=780')
  isBlocked.value = popup === null
  try {
    const started = await api.startPlexSignIn()
    if (current !== attempt) return
    signInUrl.value = started.url
    if (popup) popup.location.href = started.url
    poll(started.id, current)
  } catch (error) {
    fail(error)
  }
}

/** Asks until you signed in. Plex being away for a moment doesn't end it. */
async function poll(id: string, current: number, failures = 0) {
  try {
    const { signedIn } = await api.plexSignIn(id)
    if (current !== attempt) return
    if (!signedIn) {
      timer = window.setTimeout(() => poll(id, current), 2000)
      return
    }
    popup?.close()
    signIn.value = id
    await find(() => api.plexServers(id))
  } catch (error) {
    if (current !== attempt) return
    if (error instanceof ApiError && error.status === 502 && !signIn.value && failures < 5) timer = window.setTimeout(() => poll(id, current, failures + 1), 2000)
    else fail(error)
  }
}

async function find(load: () => Promise<PlexServer[]>) {
  step.value = 'loading'
  problem.value = ''
  try {
    servers.value = await load()
    if (servers.value.length === 0) problem.value = "This account doesn't own a Plex server. Sign in with the account of the server owner."
    else choose(servers.value.find((item) => item.id === serverId.value) ?? servers.value[0]!)
    step.value = 'idle'
  } catch (error) {
    fail(error)
  }
}

function describe(item: PlexServer) {
  const version = item.version ? `Plex ${item.version}` : 'Plex'
  if (item.addresses.length) return `${version}, available`
  return `${version}, unavailable${item.lastSeenAt ? `, last seen ${formatAgo(item.lastSeenAt)}` : ''}`
}

function choose(value: PlexServer) {
  problem.value = ''
  serverId.value = value.id
  if (value.addresses.some((address) => address.url === url.value)) return
  // Not read back from the model: that keeps its old value until the parent has updated.
  const best = value.addresses[0]?.url ?? ''
  url.value = best
  if (!best) problem.value = `Unable to connect to ${value.name} at any of its addresses. Check that it is running.`
}

function fail(error: unknown) {
  popup?.close()
  step.value = 'idle'
  problem.value = (error as Error).message
}

function enterByHand() {
  stop()
  isManual.value = true
  serverId.value = undefined
}

onBeforeUnmount(stop)
</script>

<template>
  <template v-if="isManual">
    <FormField label="Address">
      <template #default="{ id }"><v-text-field :id="id" v-model="url" placeholder="http://192.168.1.10:32400" autocomplete="off" inputmode="url" spellcheck="false" /></template>
      <template #help>With a manual address, DeveMediaManager can't find the server again when the address changes.</template>
    </FormField>
    <FormField label="Token">
      <template #default="{ id }"><v-text-field :id="id" v-model="token" type="password" :placeholder="connection?.hasApiKey ? 'Saved. Leave empty to keep it.' : ''" autocomplete="new-password" spellcheck="false" /></template>
      <template #help><a href="https://support.plex.tv/articles/204059436-finding-an-authentication-token-x-plex-token/" target="_blank" rel="noopener">How to find your token</a></template>
    </FormField>
    <button type="button" class="switch" @click="isManual = false">Sign in with Plex instead</button>
  </template>

  <template v-else>
    <template v-if="servers?.length">
      <FormField v-slot="{ id }" label="Server">
        <v-select :id="id" :model-value="serverId" :items="choices" item-props @update:model-value="(id: string) => choose(servers!.find((item) => item.id === id)!)" />
      </FormField>
      <FormField label="Address">
        <template #default="{ id }"><v-select :id="id" v-model="url" :items="addresses" item-props no-data-text="No working address found" /></template>
        <template #help>Only addresses that DeveMediaManager can reach are listed, best one first. If the address changes, the new one is found automatically.</template>
      </FormField>
    </template>
    <div v-else-if="connection?.followsServer" class="known">
      <div class="small soft">Address</div>
      <div class="address">{{ connection.url }}</div>
      <div class="small soft">If this address changes, the new one is found automatically through your Plex account.</div>
      <v-btn variant="tonal" size="small" height="34" class="mt-3" :loading="step === 'loading'" @click="find(() => api.plexServersOf(connection!.id))">Choose another server or address</v-btn>
    </div>

    <div class="sign-in">
      <template v-if="step === 'waiting'">
        <div class="d-flex align-center ga-3"><v-progress-circular indeterminate size="20" width="2" color="accent" /><span>{{ isBlocked ? 'Your browser blocked the Plex window. Open it below to sign in.' : 'Sign in using the Plex window that just opened.' }}</span></div>
        <div class="d-flex flex-wrap ga-3 mt-3">
          <v-btn :href="signInUrl || undefined" target="plex-sign-in" :prepend-icon="mdiOpenInNew" variant="tonal" size="small" height="34" :disabled="!signInUrl" @click="isBlocked = false">{{ isBlocked ? 'Open Plex' : 'Open it again' }}</v-btn>
          <v-btn variant="text" size="small" height="34" @click="stop">Cancel</v-btn>
        </div>
      </template>
      <div v-else-if="step === 'loading'" class="d-flex align-center ga-3"><v-progress-circular indeterminate size="20" width="2" color="accent" />Looking for your servers</div>
      <template v-else>
        <v-btn :color="connection || servers ? undefined : 'primary'" :variant="connection || servers ? 'tonal' : 'flat'" height="42" @click="start">
          <template #prepend><ServiceLogo type="plex" :size="22" /></template>
          {{ connection || servers ? 'Sign in again' : 'Sign in with Plex' }}
        </v-btn>
        <p class="small soft mt-2">You sign in on plex.tv, so DeveMediaManager never sees your password.</p>
      </template>
      <p v-if="problem" class="problem" role="alert">{{ problem }}</p>
    </div>
    <button type="button" class="switch" @click="enterByHand">Enter address and token manually</button>
  </template>
</template>

<style scoped>
.sign-in {
  background: var(--raised);
  border-radius: 10px;
  min-height: 106px;
  padding: 16px;
}

.address {
  font-weight: 600;
  overflow-wrap: anywhere;
}

.problem {
  color: rgb(var(--v-theme-error));
  font-size: 0.875rem;
  margin-top: 8px;
}

.switch {
  align-self: start;
  color: var(--accent);
  font-size: 0.875rem;
  font-weight: 600;
}

.switch:hover,
.switch:focus-visible {
  text-decoration: underline;
  text-underline-offset: 3px;
}
</style>
