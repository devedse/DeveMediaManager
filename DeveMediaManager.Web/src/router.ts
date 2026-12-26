import { createRouter, createWebHistory } from 'vue-router'
import { whenLoggedOut } from './api'
import { loadSession, session } from './state'

export const router = createRouter({
  history: createWebHistory(),
  routes: [
    { path: '/', component: () => import('./views/OverviewView.vue'), meta: { title: 'Overview' } },
    { path: '/movies', component: () => import('./views/LibraryView.vue'), props: { kind: 'Movie' }, meta: { title: 'Movies' } },
    { path: '/series', component: () => import('./views/LibraryView.vue'), props: { kind: 'Series' }, meta: { title: 'Series' } },
    { path: '/activity', component: () => import('./views/ActivityView.vue'), meta: { title: 'Activity' } },
    { path: '/services', component: () => import('./views/ServicesView.vue'), meta: { title: 'Services' } },
    { path: '/settings', component: () => import('./views/SettingsView.vue'), meta: { title: 'Settings' } },
    { path: '/login', component: () => import('./views/LoginView.vue'), meta: { title: 'Log in' } },
    { path: '/:rest(.*)*', redirect: '/' },
  ],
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
  router.push('/login')
})
