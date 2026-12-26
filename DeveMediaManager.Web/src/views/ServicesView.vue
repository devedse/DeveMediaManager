<script setup lang="ts">
import { mdiAlertCircle, mdiCheckCircle, mdiPlus } from '@mdi/js'
import { computed, ref, shallowRef } from 'vue'
import { api, type Connection, type ServiceDefinition } from '@/api'
import PageHeader from '@/components/PageHeader.vue'
import ServiceDialog from '@/components/ServiceDialog.vue'
import ServiceIcon from '@/components/ServiceIcon.vue'
import { notifyError } from '@/state'

const definitions = shallowRef<ServiceDefinition[]>([])
const connections = shallowRef<Connection[]>([])
const editing = ref<{ definition: ServiceDefinition; connection: Connection | null } | null>(null)

const groups = computed(() =>
  [...new Set(definitions.value.map((definition) => definition.group))].map((group) => ({
    name: group,
    services: definitions.value
      .filter((definition) => definition.group === group)
      .map((definition) => ({ definition, connections: connections.value.filter((connection) => connection.type === definition.key) })),
  })),
)

async function load() {
  try {
    const result = await api.services()
    definitions.value = result.definitions
    connections.value = result.connections
  } catch (error) {
    notifyError(error)
  }
}

load()
</script>

<template>
  <div class="page">
    <PageHeader title="Services" subtitle="The apps that DeveMediaManager works with." />
    <div class="groups">
      <section v-for="group in groups" :key="group.name" :class="{ wide: group.services.length > 1 }">
        <div class="d-flex align-center">
          <h2 class="flex-grow-1">{{ group.name }}</h2>
          <template v-for="{ definition, connections: connected } in group.services" :key="definition.key">
            <v-btn v-if="connected.length > 0" :prepend-icon="mdiPlus" size="small" variant="text" class="soft" @click="editing = { definition, connection: null }">{{ definition.name }}</v-btn>
          </template>
        </div>
        <div class="grid">
          <template v-for="{ definition, connections: connected } in group.services" :key="definition.key">
            <button v-for="connection in connected" :key="connection.id" type="button" class="panel tile" @click="editing = { definition, connection }">
              <ServiceIcon :type="definition.key" />
              <span class="text">
                <span class="name">{{ connection.name }}</span>
                <span class="small soft truncate d-block">{{ connection.url }}</span>
                <span class="small status">
                  <v-icon :icon="connection.checkSucceeded ? mdiCheckCircle : mdiAlertCircle" :color="connection.checkSucceeded ? 'success' : 'error'" size="16" />
                  {{ connection.checkMessage }}
                </span>
              </span>
            </button>
            <button v-if="connected.length === 0" type="button" class="panel tile another" @click="editing = { definition, connection: null }">
              <ServiceIcon :type="definition.key" muted />
              <span class="text">
                <span class="name">{{ definition.name }}</span>
                <span class="small soft d-block">{{ definition.description }}</span>
              </span>
              <v-icon :icon="mdiPlus" class="soft" />
            </button>
          </template>
        </div>
      </section>
    </div>
    <ServiceDialog v-if="editing" :definition="editing.definition" :connection="editing.connection" @close="editing = null" @changed="load" />
  </div>
</template>

<style scoped>
h2 {
  color: var(--ink-soft);
  font-size: 0.875rem;
  font-weight: 600;
  margin-left: 4px;
}

.groups {
  display: grid;
  gap: 22px 28px;
}

.grid {
  margin-top: 8px;
}

@media (min-width: 1145px) {
  .groups {
    grid-auto-flow: dense;
    grid-template-columns: repeat(3, minmax(0, 1fr));
  }

  .wide {
    grid-column: span 2;
  }

  .wide .grid {
    gap: 28px;
  }
}

.grid {
  display: grid;
  gap: 14px;
  grid-template-columns: repeat(auto-fit, minmax(min(100%, 280px), 1fr));
}

.tile {
  align-items: center;
  display: flex;
  gap: 16px;
  text-align: start;
  transition: background-color 0.15s ease, border-color 0.15s ease;
}

.tile:hover,
.tile:focus-visible {
  background: var(--surface-raised);
  border-color: rgba(255, 255, 255, 0.2);
  outline: none;
}

.another {
  background: transparent;
  border-style: dashed;
}

.text {
  flex: 1 1 0;
  min-width: 0;
}

.name {
  display: block;
  font-weight: 600;
}

.status {
  align-items: start;
  display: flex;
  gap: 6px;
  margin-top: 6px;
}

.status .v-icon {
  flex: none;
  margin-top: 2px;
}
</style>
