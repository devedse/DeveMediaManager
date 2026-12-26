import { createRouter, createWebHistory } from 'vue-router'
import { whenLoggedOut } from './api'
import { loadSession, session } from './state'

export const router = createRouter({
  history: createWebHistory(),
  routes: [
    { path: '/', component: () => import('./views/OverviewView.vue'), meta: { title: 'Overview' } },
    { path: '/movies', component: () => import('./views/LibraryView.vue'), props: { kind: 'Movie' }, meta: { title: 'Movies' } },
    { path: '/series', component: () => import('./views/LibraryView.vue'), props: { kind: 'Series' }, meta: { title: 'Series' } },
    { path: '/downloads', component: () => import('./views/DownloadsView.vue'), meta: { title: 'Downloads' } },
    { path: '/activity', component: () => import('./views/ActivityView.vue'), meta: { title: 'Activity' } },
    { path: '/services', component: () => import('./views/ServicesView.vue'), meta: { title: 'Services' } },
    { path: '/services/:type', component: () => import('./views/ServiceView.vue'), props: true, meta: { title: 'Services' } },
    { path: '/settings/:tab(accounts|about)?', component: () => import('./views/SettingsView.vue'), props: true, meta: { title: 'Settings' } },
    { path: '/login', component: () => import('./views/LoginView.vue'), meta: { title: 'Log in' } },
    { path: '/:rest(.*)*', redirect: '/' },
  ],
  scrollBehavior: (_to, _from, saved) => saved ?? { top: 0 },
})

router.beforeEach(async (to) => {
  if (!session.loaded) await loadSession().catch(() => {})
  if (!session.username && to.path !== '/login') return { path: '/login', query: to.path === '/' ? {} : { to: to.fullPath } }
  if (session.username && to.path === '/login') return '/'
})

router.afterEach((to) => {
  document.title = `${to.meta.title} · DeveMediaManager`
})

whenLoggedOut(() => {
  if (!session.username) return
  session.username = null
  router.push({ path: '/login', query: { to: router.currentRoute.value.fullPath } })
})
