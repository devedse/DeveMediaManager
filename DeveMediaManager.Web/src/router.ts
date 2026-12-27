import { createRouter, createWebHistory } from 'vue-router'
import { whenLoggedOut } from './api'
import { loadSession, notifyError, session } from './state'

export const router = createRouter({
  history: createWebHistory(),
  routes: [
    { path: '/', component: () => import('./views/OverviewView.vue'), meta: { title: 'Overview' } },
    { path: '/movies', component: () => import('./views/LibraryView.vue'), props: { kind: 'Movie' }, meta: { title: 'Movies' } },
    { path: '/series', component: () => import('./views/LibraryView.vue'), props: { kind: 'Series' }, meta: { title: 'Series' } },
    { path: '/downloads', component: () => import('./views/DownloadsView.vue'), meta: { title: 'Downloads' } },
    { path: '/torrents', component: () => import('./views/TorrentsView.vue'), meta: { title: 'Torrents' } },
    { path: '/leftovers', component: () => import('./views/LeftoversView.vue'), meta: { title: 'Leftovers' } },
    { path: '/duplicates', component: () => import('./views/DuplicatesView.vue'), meta: { title: 'Duplicates' } },
    { path: '/activity', component: () => import('./views/ActivityView.vue'), meta: { title: 'Activity' } },
    { path: '/services', component: () => import('./views/ServicesView.vue'), meta: { title: 'Services' } },
    { path: '/services/:type', component: () => import('./views/ServiceView.vue'), props: true, meta: { title: 'Services' } },
    { path: '/settings/:tab(folders|accounts|about)?', component: () => import('./views/SettingsView.vue'), props: true, meta: { title: 'Settings' } },
    { path: '/login', component: () => import('./views/LoginView.vue'), meta: { title: 'Log in' } },
    { path: '/:rest(.*)*', redirect: '/' },
  ],
  // Another tab of the same page keeps its place.
  // A part of a page is only there once it is loaded, so that part scrolls to itself.
  scrollBehavior: (to, from, saved) => saved ?? (to.path === from.path || to.hash ? undefined : { top: 0 }),
})

router.beforeEach(async (to) => {
  if (!session.loaded) await loadSession().catch(() => {})
  if (!session.username && to.path !== '/login') return { path: '/login', query: to.path === '/' ? {} : { to: to.fullPath } }
  if (session.username && to.path === '/login') return '/'
})

router.afterEach((to) => {
  document.title = `${to.meta.title} · DeveMediaManager`
})

/**
 * After an update of the app, a tab that was still open asks for the files of the old version, which are gone. A phone that
 * goes from wifi to mobile also drops what it was loading. The whole page is loaded again then, once: when that doesn't
 * help, it says what is wrong.
 */
const RELOADED = 'reloaded-at'
router.onError(async (error, to) => {
  const isThere = await fetch('/health').then((response) => response.ok, () => false)
  if (!isThere) return notifyError(new Error('Unable to connect to DeveMediaManager. Check that it is running.'))
  if (Date.now() - Number(sessionStorage.getItem(RELOADED)) < 30_000) return notifyError(error)
  sessionStorage.setItem(RELOADED, String(Date.now()))
  location.assign(to.fullPath)
})

whenLoggedOut(() => {
  if (!session.username) return
  session.username = null
  router.push({ path: '/login', query: { to: router.currentRoute.value.fullPath } })
})
