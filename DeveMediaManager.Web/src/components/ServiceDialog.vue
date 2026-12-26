<script setup lang="ts">
import { reactive, ref, watch } from 'vue'
import { api, type Connection, type ServiceDefinition } from '@/api'
import { notify, notifyError } from '@/state'
import ServiceIcon from './ServiceIcon.vue'

const props = defineProps<{ definition: ServiceDefinition; connection: Connection | null }>()
const emit = defineEmits<{ close: []; changed: [] }>()

const input = reactive({ type: props.definition.key, name: props.connection?.name ?? props.definition.name, url: props.connection?.url ?? '', apiKey: '', username: props.connection?.username ?? '', password: '' })
const result = ref<{ succeeded: boolean; message: string } | null>(null)
const busy = ref<'test' | 'save' | 'remove' | null>(null)
const isRemoving = ref(false)
const secretLabel = props.definition.credentials === 'Token' ? 'Token' : 'API key'

watch(input, () => (result.value = null))

async function run(action: 'test' | 'save' | 'remove', work: () => Promise<void>) {
  busy.value = action
  try {
    await work()
  } catch (error) {
    if (action === 'remove') notifyError(error)
    else result.value = { succeeded: false, message: (error as Error).message }
  } finally {
    busy.value = null
  }
}

const test = () =>
  run('test', async () => {
    result.value = await api.testService(input, props.connection?.id)
  })

const save = () =>
  run('save', async () => {
    const saved = await api.saveService(input, props.connection?.id)
    emit('changed')
    notify(saved.checkSucceeded ? `Connected to ${saved.checkMessage}` : `${saved.name} is saved, but it doesn't work yet`)
    emit('close')
  })

const remove = () =>
  run('remove', async () => {
    await api.removeService(props.connection!.id)
    emit('changed')
    emit('close')
  })
</script>

<template>
  <v-dialog :model-value="true" max-width="520" @update:model-value="$emit('close')">
    <v-card class="pa-6">
      <form @submit.prevent="save">
        <div class="d-flex align-center ga-4 mb-6">
          <ServiceIcon :type="definition.key" />
          <div>
            <h2>{{ connection ? connection.name : `Connect ${definition.name}` }}</h2>
            <div class="small soft">{{ definition.description }}</div>
          </div>
        </div>
        <v-text-field v-model="input.url" label="Address" :placeholder="definition.urlExample" persistent-placeholder :hint="`For example ${definition.urlExample}`" persistent-hint autofocus required class="mb-3" />
        <v-text-field
          v-if="definition.credentials !== 'Login'"
          v-model="input.apiKey"
          :label="secretLabel"
          type="password"
          autocomplete="off"
          :placeholder="connection?.hasApiKey ? 'Unchanged' : ''"
          :persistent-placeholder="connection?.hasApiKey"
          :hint="definition.keyHelp ?? undefined"
          persistent-hint
          class="mb-3"
        />
        <template v-else>
          <v-text-field v-model="input.username" label="Username" autocomplete="off" hide-details class="mb-4" />
          <v-text-field v-model="input.password" label="Password" type="password" autocomplete="new-password" :placeholder="connection?.hasPassword ? 'Unchanged' : ''" :persistent-placeholder="connection?.hasPassword" hide-details class="mb-4" />
        </template>
        <v-text-field v-model="input.name" label="Name" hint="How it is called in this app" class="mb-1" />

        <v-alert v-if="result" :type="result.succeeded ? 'success' : 'error'" variant="tonal" density="compact" class="mb-4">{{ result.succeeded ? `It works: ${result.message}` : result.message }}</v-alert>
        <v-alert v-if="isRemoving" type="warning" variant="tonal" density="compact" class="mb-4">
          Its titles and watch history disappear from this app. Nothing changes in {{ connection?.name }} itself.
          <div class="mt-3 d-flex ga-2">
            <v-btn size="small" color="error" :loading="busy === 'remove'" @click="remove">Disconnect</v-btn>
            <v-btn size="small" variant="text" @click="isRemoving = false">Keep it</v-btn>
          </div>
        </v-alert>

        <div class="d-flex flex-wrap ga-2">
          <v-btn v-if="connection && !isRemoving" variant="text" color="error" @click="isRemoving = true">Disconnect</v-btn>
          <v-spacer />
          <v-btn variant="text" @click="$emit('close')">Cancel</v-btn>
          <v-btn variant="tonal" :loading="busy === 'test'" :disabled="!input.url" @click="test">Test</v-btn>
          <v-btn type="submit" color="primary" :loading="busy === 'save'" :disabled="!input.url">Save</v-btn>
        </div>
      </form>
    </v-card>
  </v-dialog>
</template>

<style scoped>
h2 {
  font-size: 1.15rem;
  font-weight: 650;
  line-height: 1.3;
}
</style>
