<script setup lang="ts">
import { mdiArrowLeft, mdiFileDocumentOutline, mdiPlus } from '@mdi/js'
import { computed, reactive, ref, watch } from 'vue'
import type { Connection } from '@/api'
import PlaceHolder from '@/components/PlaceHolder.vue'
import ServiceLogo from '@/components/ServiceLogo.vue'
import { router } from '@/router'
import LibrariesPanel from '@/services/LibrariesPanel.vue'
import ServerCard from '@/services/ServerCard.vue'
import { problemOf } from '@/services/status'
import { loadServices, notifyError, services, useRowCount } from '@/state'

/** Everything about one kind of service: a card for every server of it, and a place to add another one. */
const props = defineProps<{ type: string }>()

const isAdding = ref(false)
const definition = computed(() => services.value?.definitions.find((item) => item.key === props.type))
const servers = computed(() => services.value?.connections.filter((connection) => connection.type === props.type) ?? [])
const hasProblem = (type: string) => services.value!.connections.some((connection) => connection.type === type && problemOf(connection) !== null)
const isConnected = (type: string) => services.value!.connections.some((connection) => connection.type === type)
const rows = computed(() => useRowCount(`servers.${props.type}`, 1))

watch(() => props.type, () => (isAdding.value = false))

/** The servers of which it is known how many libraries they have. What is below another one waits, or it would move. */
const sized = reactive(new Set<number>())
const waitsFor = (server?: Connection) => !!server && !!definition.value?.hasLibraries && !sized.has(server.id)
const drawn = computed(() => {
  const first = servers.value.findIndex(waitsFor)
  return first < 0 ? servers.value : servers.value.slice(0, first + 1)
})

watch(
  () => [services.value, props.type],
  () => {
    if (!services.value) return
    if (!definition.value) router.replace('/services')
    else {
      rows.value.remember(servers.value.length)
      document.title = `${definition.value.name} · DeveMediaManager`
    }
  },
  { immediate: true },
)
loadServices().catch(notifyError)
</script>

<template>
  <div class="page">
    <nav class="bar" aria-label="Services">
      <router-link to="/services" class="logo" aria-label="All services" title="All services"><v-icon :icon="mdiArrowLeft" /></router-link>
      <template v-if="services">
        <router-link v-for="item in services.definitions" :key="item.key" :to="`/services/${item.key}`" class="logo" :aria-label="item.name" :title="item.name">
          <ServiceLogo :type="item.key" :size="26" />
          <span v-if="isConnected(item.key)" class="dot" :class="{ problem: hasProblem(item.key) }" />
        </router-link>
      </template>
      <template v-else><span v-for="i in 7" :key="i" class="logo"><PlaceHolder :width="26" :height="26" /></span></template>
    </nav>

    <header>
      <h1><template v-if="definition">{{ definition.name }}</template><PlaceHolder v-else :width="140" /></h1>
      <p class="soft"><template v-if="definition">{{ definition.purpose }}</template><PlaceHolder v-else :width="420" /></p>
      <v-btn :href="definition?.docsUrl" target="_blank" rel="noopener" :prepend-icon="mdiFileDocumentOutline" variant="tonal" height="40" :disabled="!definition">Docs</v-btn>
    </header>

    <div class="cards">
      <template v-if="definition">
        <template v-for="server in drawn" :key="server.id">
          <ServerCard :definition="definition" :connection="server" />
          <LibrariesPanel v-if="definition.hasLibraries" :connection="server" @sized="sized.add(server.id)" />
        </template>
        <ServerCard v-if="isAdding" :key="`new-${type}`" :definition="definition" :connection="null" @close="isAdding = false" />
        <button v-else-if="drawn.length === servers.length && !waitsFor(servers.at(-1))" type="button" class="add" @click="isAdding = true"><v-icon :icon="mdiPlus" size="26" />Add {{ definition.name }} server</button>
      </template>
      <template v-else>
        <section v-for="i in rows.expected" :key="i" class="panel loading"><PlaceHolder :width="160" height="1.4em" /><PlaceHolder v-for="field in 3" :key="field" height="40px" /></section>
        <div class="add"><PlaceHolder :width="180" /></div>
      </template>
    </div>
  </div>
</template>

<style scoped>
.bar {
  display: flex;
  flex-wrap: wrap;
  gap: 12px;
}

.logo {
  align-items: center;
  background: var(--panel);
  border: 1px solid var(--line);
  border-radius: 9px;
  color: var(--ink-soft);
  display: flex;
  height: 46px;
  justify-content: center;
  position: relative;
  transition: background-color 0.15s ease;
  width: 56px;
}

a.logo:hover,
a.logo:focus-visible {
  background: var(--raised);
  border-color: var(--line-strong);
  outline: none;
}

.logo.router-link-exact-active {
  background: var(--mark-muted);
  border-color: var(--line-strong);
}

.dot {
  background: rgb(var(--v-theme-success));
  border: 2px solid var(--panel);
  border-radius: 50%;
  height: 11px;
  position: absolute;
  right: 4px;
  top: 4px;
  width: 11px;
}

.dot.problem {
  background: rgb(var(--v-theme-error));
}

header {
  margin: 34px 0 24px;
}

h1 {
  font-size: 1.75rem;
  font-weight: 700;
  letter-spacing: -0.02em;
  line-height: 1.25;
}

p {
  margin: 4px 0 14px;
}

@media (max-width: 700px) {
  p {
    min-height: 3em;
  }
}

.cards {
  display: grid;
  gap: 22px;
  grid-template-columns: repeat(auto-fill, minmax(min(100%, 460px), 1fr));
  max-width: 1180px;
}

.add {
  align-items: center;
  border: 2px dashed var(--line-strong);
  border-radius: 14px;
  color: var(--ink-soft);
  display: flex;
  font-size: 1.0625rem;
  font-weight: 600;
  gap: 10px;
  justify-content: center;
  min-height: 200px;
  transition: background-color 0.15s ease, color 0.15s ease;
}

button.add:hover,
button.add:focus-visible {
  background: var(--panel);
  color: var(--ink);
  outline: none;
}

.loading {
  display: grid;
  gap: 34px;
  height: 480px;
}
</style>
