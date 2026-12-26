<script setup lang="ts">
import { ref } from 'vue'
import { api, type AppSettings } from '@/api'
import PageHeader from '@/components/PageHeader.vue'
import { notify, notifyError } from '@/state'

const settings = ref<AppSettings | null>(null)
const version = ref('')
const password = ref({ current: '', new: '', repeated: '' })
const busy = ref<'settings' | 'password' | null>(null)

const intervals = [1, 2, 3, 6, 12, 24, 168].map((hours) => ({ title: hours === 1 ? 'Every hour' : hours === 24 ? 'Every day' : hours === 168 ? 'Every week' : `Every ${hours} hours`, value: hours }))
const periods = [30, 90, 365, 1095, 3650].map((days) => ({ title: days < 365 ? `${days} days` : days === 365 ? '1 year' : `${days / 365} years`, value: days }))

async function run(action: 'settings' | 'password', work: () => Promise<void>, done: string) {
  busy.value = action
  try {
    await work()
    notify(done)
  } catch (error) {
    notifyError(error)
  } finally {
    busy.value = null
  }
}

const save = () => run('settings', () => api.saveSettings(settings.value!), 'Settings saved')

function changePassword() {
  if (password.value.new !== password.value.repeated) return notifyError('The new passwords are not the same.')
  return run(
    'password',
    async () => {
      await api.changePassword(password.value.current, password.value.new)
      password.value = { current: '', new: '', repeated: '' }
    },
    'Password changed',
  )
}

api.settings().then((value) => (settings.value = value), notifyError)
api.version().then((value) => (version.value = value.version), notifyError)
</script>

<template>
  <div class="page narrow">
    <PageHeader title="Settings" subtitle="For the app as a whole. Every page has its own settings as well." />
    <section v-if="settings" class="panel mb-4">
      <h2>Library</h2>
      <v-select v-model="settings.syncIntervalHours" :items="intervals" label="Sync with your services" density="comfortable" class="mb-4" />
      <v-select v-model="settings.keepActivityDays" :items="periods" label="Keep the activity for" density="comfortable" class="mb-5" />
      <v-btn color="primary" :loading="busy === 'settings'" @click="save">Save</v-btn>
    </section>
    <section class="panel mb-4">
      <h2>Password</h2>
      <form @submit.prevent="changePassword">
        <v-text-field v-model="password.current" label="Current password" type="password" autocomplete="current-password" required hide-details class="mb-4" />
        <v-text-field v-model="password.new" label="New password" type="password" autocomplete="new-password" required hint="At least 8 characters" persistent-hint class="mb-4" />
        <v-text-field v-model="password.repeated" label="New password again" type="password" autocomplete="new-password" required hide-details class="mb-5" />
        <v-btn type="submit" color="primary" :loading="busy === 'password'">Change password</v-btn>
      </form>
    </section>
    <p class="small soft">DeveMediaManager {{ version }} · <a href="https://github.com/devedse/DeveMediaManager" target="_blank" rel="noopener">GitHub</a></p>
  </div>
</template>

<style scoped>
.narrow {
  max-width: 640px;
}

h2 {
  font-size: 1rem;
  font-weight: 600;
  margin-bottom: 18px;
}

a {
  color: inherit;
}
</style>
