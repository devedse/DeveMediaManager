<script setup lang="ts">
import { mdiChevronRight, mdiDatabaseImportOutline, mdiRefresh } from '@mdi/js'
import { computed, ref } from 'vue'
import { api } from '@/api'
import PageHeader from '@/components/PageHeader.vue'
import PlaceHolder from '@/components/PlaceHolder.vue'
import ServiceLogo from '@/components/ServiceLogo.vue'
import ImportDialog from '@/services/ImportDialog.vue'
import { describeServers } from '@/services/status'
import { loadServices, notify, notifyError, services } from '@/state'

const isImporting = ref(false)
const isChecking = ref(false)

const groups = computed(() => {
  const { definitions, connections } = services.value ?? { definitions: [], connections: [] }
  return [...new Set(definitions.map((definition) => definition.group))].map((name) => ({
    name,
    services: definitions.filter((definition) => definition.group === name).map((definition) => ({ definition, status: describeServers(connections.filter((connection) => connection.type === definition.key)) })),
  }))
})

async function check() {
  isChecking.value = true
  try {
    services.value = await api.checkServices()
    notify('All services were checked')
  } catch (error) {
    notifyError(error)
  } finally {
    isChecking.value = false
  }
}

loadServices().catch(notifyError)
</script>

<template>
  <div class="page">
    <PageHeader title="Services" subtitle="Connect DeveMediaManager to your media server and the apps around it.">
      <v-btn :prepend-icon="mdiDatabaseImportOutline" variant="tonal" height="40" @click="isImporting = true">Import from Maintainerr</v-btn>
      <v-btn :prepend-icon="mdiRefresh" variant="tonal" height="40" :loading="isChecking" @click="check">Check all</v-btn>
    </PageHeader>

    <template v-if="services">
      <section v-for="group in groups" :key="group.name">
        <h2>{{ group.name }}</h2>
        <div class="tiles">
          <router-link v-for="{ definition, status } in group.services" :key="definition.key" :to="`/services/${definition.key}`" class="panel tile">
            <ServiceLogo :type="definition.key" />
            <span class="flex-grow-1 truncate">
              <span class="name">{{ definition.name }}</span>
              <span class="status"><v-icon :icon="status.icon" :color="status.color" size="16" />{{ status.text }}</span>
            </span>
            <v-icon :icon="mdiChevronRight" class="soft" />
          </router-link>
        </div>
      </section>
    </template>
    <template v-else>
      <section v-for="(count, i) in [1, 1, 2, 1, 2]" :key="i">
        <h2><PlaceHolder :width="140" /></h2>
        <div class="tiles">
          <div v-for="tile in count" :key="tile" class="panel tile">
            <PlaceHolder :width="40" :height="40" />
            <span><span class="name"><PlaceHolder :width="90" /></span><span class="status"><PlaceHolder :width="120" /></span></span>
          </div>
        </div>
      </section>
    </template>

    <ImportDialog v-model="isImporting" />
  </div>
</template>

<style scoped>
section + section {
  margin-top: 28px;
}

h2 {
  font-size: 1.125rem;
  font-weight: 650;
  line-height: 1.5;
  margin-bottom: 10px;
}

.tiles {
  display: grid;
  gap: 16px;
  grid-template-columns: repeat(auto-fill, minmax(min(100%, 320px), 1fr));
}

.tile {
  align-items: center;
  color: inherit;
  display: flex;
  gap: 18px;
  height: 84px;
  padding: 0 18px;
  text-decoration: none;
  transition: background-color 0.15s ease, border-color 0.15s ease;
}

a.tile:hover,
a.tile:focus-visible {
  background: var(--raised);
  border-color: var(--line-strong);
  outline: none;
}

.name {
  display: block;
  font-size: 1.0625rem;
  font-weight: 650;
  line-height: 1.5;
}

.status {
  align-items: center;
  color: var(--ink-soft);
  display: flex;
  font-size: 0.875rem;
  gap: 6px;
  line-height: 1.5;
}
</style>
