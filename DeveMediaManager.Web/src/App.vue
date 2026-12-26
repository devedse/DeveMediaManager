<script setup lang="ts">
import { mdiConnection, mdiCogOutline, mdiHistory, mdiLogout, mdiMenu, mdiMovieOpenOutline, mdiTelevisionClassic, mdiViewDashboardOutline } from '@mdi/js'
import { ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { useDisplay } from 'vuetify'
import { api } from './api'
import { features, message, notifyError, session, sync, watchSync } from './state'

const { mdAndUp } = useDisplay()
const route = useRoute()
const router = useRouter()
const drawer = ref(mdAndUp.value)
const isMessageOpen = ref(false)
const version = ref('')

const pages = [
  { to: '/', title: 'Overview', icon: mdiViewDashboardOutline },
  { to: '/movies', title: 'Movies', icon: mdiMovieOpenOutline, feature: 'movies' },
  { to: '/series', title: 'Series', icon: mdiTelevisionClassic, feature: 'series' },
  { to: '/activity', title: 'Activity', icon: mdiHistory },
]
const setup = [
  { to: '/services', title: 'Services', icon: mdiConnection },
  { to: '/settings', title: 'Settings', icon: mdiCogOutline },
]

watch(mdAndUp, (isWide) => (drawer.value = isWide))
watch(message, (value) => (isMessageOpen.value = value !== null))
watch(() => session.username, watchSync, { immediate: true })
watch(
  () => session.username,
  (username) => username && !version.value && api.version().then((value) => (version.value = value.version), notifyError),
  { immediate: true },
)

async function logout() {
  try {
    await api.logout()
    session.username = null
    await router.push('/login')
  } catch (error) {
    notifyError(error)
  }
}
</script>

<template>
  <v-app>
    <template v-if="session.username && route.path !== '/login'">
      <v-app-bar v-if="!mdAndUp" flat color="background" density="compact">
        <v-app-bar-nav-icon :icon="mdiMenu" aria-label="Menu" @click="drawer = !drawer" />
        <v-app-bar-title class="font-weight-bold">DeveMediaManager</v-app-bar-title>
      </v-app-bar>
      <v-navigation-drawer v-model="drawer" width="232" color="background" class="menu">
        <router-link to="/" class="brand"><img src="/favicon.svg" alt="" width="30" height="30" />DeveMediaManager</router-link>
        <v-list nav density="comfortable" color="primary" bg-color="transparent">
          <v-list-item v-for="page in pages" :key="page.to" :to="page.to" :prepend-icon="page.icon" :title="page.title" rounded="lg">
            <template #append>
              <v-chip v-if="page.feature && !features[page.feature]" size="x-small">Off</v-chip>
              <v-progress-circular v-else-if="page.to === '/activity' && sync.busy" indeterminate size="16" width="2" aria-label="Syncing" />
            </template>
          </v-list-item>
          <v-divider class="my-3" />
          <v-list-item v-for="page in setup" :key="page.to" :to="page.to" :prepend-icon="page.icon" :title="page.title" rounded="lg" />
        </v-list>
        <template #append>
          <v-list nav density="comfortable" bg-color="transparent">
            <v-list-item :prepend-icon="mdiLogout" title="Log out" :subtitle="session.username" rounded="lg" @click="logout" />
          </v-list>
          <a v-if="version" :href="`https://github.com/devedse/DeveMediaManager/releases/tag/${version}`" target="_blank" rel="noopener" class="version small soft">Version {{ version }}</a>
        </template>
      </v-navigation-drawer>
    </template>
    <v-main>
      <router-view v-slot="{ Component }">
        <component :is="Component" :key="route.path" />
      </router-view>
    </v-main>
    <v-snackbar v-model="isMessageOpen" :color="message?.isError ? 'error' : 'surface-variant'" :timeout="message?.isError ? 8000 : 3500" location="bottom right">{{ message?.text }}</v-snackbar>
  </v-app>
</template>

<style scoped>
.menu {
  border-right: 1px solid var(--line) !important;
}

.brand {
  align-items: center;
  color: inherit;
  display: flex;
  font-weight: 650;
  gap: 11px;
  padding: 20px 18px 12px;
  text-decoration: none;
}

.version {
  display: block;
  padding: 0 24px 14px;
  text-decoration: none;
}

.version:hover,
.version:focus-visible {
  text-decoration: underline;
  text-underline-offset: 3px;
}
</style>
