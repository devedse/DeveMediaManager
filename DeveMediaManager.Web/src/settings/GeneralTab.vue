<script setup lang="ts">
import { mdiContentSaveOutline, mdiMonitor, mdiWeatherNight, mdiWhiteBalanceSunny } from '@mdi/js'
import { computed, ref } from 'vue'
import { api, type AppSettings } from '@/api'
import PlaceHolder from '@/components/PlaceHolder.vue'
import { notify, notifyError } from '@/state'
import { themeChoice } from '@/theme'
import SettingRow from './SettingRow.vue'

const settings = ref<AppSettings | null>(null)
const saved = ref('')
const isSaving = ref(false)
const isChanged = computed(() => settings.value !== null && JSON.stringify(settings.value) !== saved.value)

const intervals = [1, 2, 3, 6, 12, 24, 168].map((hours) => ({ title: hours === 1 ? 'Every hour' : hours === 24 ? 'Every day' : hours === 168 ? 'Every week' : `Every ${hours} hours`, value: hours }))
const periods = [30, 90, 365, 1095, 3650].map((days) => ({ title: days < 365 ? `${days} days` : days === 365 ? '1 year' : `${days / 365} years`, value: days }))

function use(value: AppSettings) {
  settings.value = value
  saved.value = JSON.stringify(value)
}

async function save() {
  isSaving.value = true
  try {
    await api.saveSettings(settings.value!)
    use({ ...settings.value! })
    notify('Settings saved')
  } catch (error) {
    notifyError(error)
  } finally {
    isSaving.value = false
  }
}

api.settings().then(use, notifyError)
</script>

<template>
  <section class="panel mb-6">
    <SettingRow label="Colors" help="Saved in this browser.">
      <v-btn-toggle v-model="themeChoice" mandatory variant="tonal" rounded="lg" class="themes" aria-label="Colors">
        <v-btn value="system" :prepend-icon="mdiMonitor">System</v-btn>
        <v-btn value="light" :prepend-icon="mdiWhiteBalanceSunny">Light</v-btn>
        <v-btn value="dark" :prepend-icon="mdiWeatherNight">Dark</v-btn>
      </v-btn-toggle>
    </SettingRow>
  </section>

  <form class="panel" @submit.prevent="save">
    <SettingRow v-slot="{ id }" label="Sync with your services" help="How often the app reads what is new. After a problem it tries again within an hour.">
      <v-select v-if="settings" :id="id" v-model="settings.syncIntervalHours" :items="intervals" />
      <PlaceHolder v-else height="40px" />
    </SettingRow>
    <SettingRow v-slot="{ id }" label="Keep the activity for" help="Older entries of the Activity page are removed.">
      <v-select v-if="settings" :id="id" v-model="settings.keepActivityDays" :items="periods" />
      <PlaceHolder v-else height="40px" />
    </SettingRow>
    <div class="buttons"><v-btn type="submit" :prepend-icon="mdiContentSaveOutline" color="primary" height="40" :loading="isSaving" :disabled="!isChanged">Save changes</v-btn></div>
  </form>
</template>

<style scoped>
.panel {
  max-width: 900px;
  padding-block: 4px;
}

.themes {
  height: 40px !important;
}

.buttons {
  border-top: 1px solid var(--line);
  display: flex;
  justify-content: end;
  padding: 18px 0;
}
</style>
