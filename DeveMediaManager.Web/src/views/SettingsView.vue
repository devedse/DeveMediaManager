<script setup lang="ts">
import { computed } from 'vue'
import PageHeader from '@/components/PageHeader.vue'
import AboutTab from '@/settings/AboutTab.vue'
import AccountsTab from '@/settings/AccountsTab.vue'
import GeneralTab from '@/settings/GeneralTab.vue'

const props = defineProps<{ tab?: string }>()

const tabs = [
  { key: '', title: 'General', to: '/settings' },
  { key: 'accounts', title: 'Accounts', to: '/settings/accounts' },
  { key: 'about', title: 'About', to: '/settings/about' },
]
const view = computed(() => ({ accounts: AccountsTab, about: AboutTab })[props.tab ?? ''] ?? GeneralTab)
</script>

<template>
  <div class="page">
    <PageHeader title="Settings" subtitle="For the app as a whole. Movies, Series and Downloads have their own settings on their page." />
    <nav aria-label="Settings">
      <router-link v-for="item in tabs" :key="item.key" :to="item.to" :class="{ active: item.key === (tab ?? '') }">{{ item.title }}</router-link>
    </nav>
    <component :is="view" />
  </div>
</template>

<style scoped>
nav {
  border-bottom: 1px solid var(--line-strong);
  display: flex;
  gap: 32px;
  margin-bottom: 28px;
}

nav a {
  border-bottom: 3px solid transparent;
  color: var(--ink-soft);
  font-weight: 600;
  margin-bottom: -1px;
  padding: 6px 4px 12px;
  text-decoration: none;
}

nav a:hover,
nav a:focus-visible {
  color: var(--ink);
}

nav a.active {
  border-color: var(--accent);
  color: var(--accent);
}
</style>
