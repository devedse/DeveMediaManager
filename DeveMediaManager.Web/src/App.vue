<script setup lang="ts">
import { mdiAccountCircleOutline, mdiAlert, mdiCogOutline, mdiDownloadOutline, mdiHistory, mdiLogout, mdiMenu, mdiMovieOpenOutline, mdiServerNetworkOutline, mdiTagOutline, mdiTelevisionClassic, mdiViewDashboardOutline } from '@mdi/js'
import { ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { useDisplay } from 'vuetify'
import { api } from './api'
import { plural } from './format'
import { brokenServices, isOn, message, notifyError, session, sync, version, watchServer } from './state'

const { mdAndUp } = useDisplay()
const route = useRoute()
const router = useRouter()
const drawer = ref(mdAndUp.value)
const isMessageOpen = ref(false)

const pages = [
  { to: '/', title: 'Overview', icon: mdiViewDashboardOutline },
  { to: '/movies', title: 'Movies', icon: mdiMovieOpenOutline, feature: 'movies' },
  { to: '/series', title: 'Series', icon: mdiTelevisionClassic, feature: 'series' },
  { to: '/downloads', title: 'Downloads', icon: mdiDownloadOutline, feature: 'downloads' },
  { to: '/activity', title: 'Activity', icon: mdiHistory },
  { to: '/services', title: 'Services', icon: mdiServerNetworkOutline },
  { to: '/settings', title: 'Settings', icon: mdiCogOutline },
]
const isActive = (to: string) => (to === '/' ? route.path === '/' : route.path.startsWith(to))

watch(mdAndUp, (isWide) => (drawer.value = isWide))
watch(message, (value) => (isMessageOpen.value = value !== null))
watch(() => session.username, watchServer, { immediate: true })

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
      <v-app-bar v-if="!mdAndUp" flat color="background" density="compact" class="bar">
        <v-app-bar-nav-icon :icon="mdiMenu" aria-label="Menu" @click="drawer = !drawer" />
        <v-app-bar-title class="font-weight-bold">DeveMediaManager</v-app-bar-title>
      </v-app-bar>
      <v-navigation-drawer v-model="drawer" width="256" class="menu">
        <router-link to="/" class="brand"><img src="/logo.svg" alt="" width="54" height="50" />DeveMediaManager</router-link>
        <div class="pages" role="navigation" aria-label="Pages">
          <router-link v-for="page in pages" :key="page.to" :to="page.to" class="page-link" :class="{ active: isActive(page.to) }" :aria-current="isActive(page.to) ? 'page' : undefined">
            <v-icon :icon="page.icon" size="24" />
            <span class="flex-grow-1">{{ page.title }}</span>
            <span v-if="page.feature && !isOn(page.feature)" class="badge">Off</span>
            <v-progress-circular v-else-if="page.to === '/activity' && sync.busy" indeterminate size="18" width="2" aria-label="Syncing" />
            <v-icon v-else-if="page.to === '/services' && brokenServices.length > 0" :icon="mdiAlert" size="20" :color="isActive(page.to) ? undefined : 'warning'" :aria-label="`${plural(brokenServices.length, 'service')} with a problem`" />
          </router-link>
        </div>
        <template #append>
          <div class="box">
            <div class="box-row">
              <v-icon :icon="mdiAccountCircleOutline" size="22" class="soft" />
              <span class="truncate flex-grow-1 font-weight-medium">{{ session.username }}</span>
              <v-btn :icon="mdiLogout" variant="text" size="small" aria-label="Log out" title="Log out" @click="logout" />
            </div>
            <a :href="version ? `https://github.com/devedse/DeveMediaManager/releases/tag/${version}` : undefined" target="_blank" rel="noopener" class="box-row version">
              <v-icon :icon="mdiTagOutline" size="22" />
              <span>Version {{ version }}</span>
            </a>
          </div>
        </template>
      </v-navigation-drawer>
    </template>
    <v-main>
      <router-view v-slot="{ Component }">
        <component :is="Component" :key="route.matched[0]?.path" />
      </router-view>
    </v-main>
    <v-snackbar v-model="isMessageOpen" :color="message?.isError ? 'danger' : 'surface-variant'" :timeout="message?.isError ? 8000 : 3500" location="bottom right" rounded="lg">{{ message?.text }}</v-snackbar>
  </v-app>
</template>

<style scoped>
.menu {
  background: var(--menu) !important;
  border-right: 1px solid var(--line) !important;
}

.bar {
  border-bottom: 1px solid var(--line) !important;
}

.brand {
  align-items: center;
  color: inherit;
  display: flex;
  font-size: 1.0625rem;
  font-weight: 700;
  gap: 9px;
  letter-spacing: -0.02em;
  padding: 20px 12px 20px 16px;
  text-decoration: none;
  white-space: nowrap;
}

.pages {
  display: grid;
  gap: 6px;
  padding: 0 14px;
}

.page-link {
  align-items: center;
  border-radius: 9px;
  color: inherit;
  display: flex;
  font-size: 1.0625rem;
  font-weight: 600;
  gap: 14px;
  height: 46px;
  padding: 0 14px;
  text-decoration: none;
  transition: background-color 0.15s ease;
}

.page-link:hover,
.page-link:focus-visible {
  background: var(--raised);
  outline: none;
}

.page-link:focus-visible {
  box-shadow: 0 0 0 2px var(--accent);
}

.page-link.active {
  background: var(--active);
  color: #fff;
}

.badge {
  border: 1px solid currentcolor;
  border-radius: 20px;
  font-size: 0.6875rem;
  line-height: 1;
  opacity: 0.8;
  padding: 3px 8px;
}

.box {
  border: 1px solid var(--line-strong);
  border-radius: 10px;
  font-size: 0.875rem;
  margin: 14px;
  padding: 4px 4px 4px 12px;
}

.box-row {
  align-items: center;
  display: flex;
  gap: 11px;
  height: 36px;
  min-width: 0;
}

.version {
  color: var(--ink-soft);
  font-size: 0.8125rem;
  text-decoration: none;
}

.version:hover,
.version:focus-visible {
  text-decoration: underline;
}
</style>
