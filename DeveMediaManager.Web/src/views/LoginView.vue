<script setup lang="ts">
import { ref } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { api } from '@/api'
import { loadSession, session } from '@/state'

const route = useRoute()
const router = useRouter()
const username = ref('')
const password = ref('')
const repeated = ref('')
const error = ref('')
const busy = ref(false)

async function submit() {
  error.value = ''
  if (session.setupRequired && password.value !== repeated.value) {
    error.value = 'The passwords are not the same.'
    return
  }

  busy.value = true
  try {
    const isNew = session.setupRequired
    await (isNew ? api.setup(username.value, password.value) : api.login(username.value, password.value))
    await loadSession()
    const target = String(route.query.to ?? '/')
    await router.push(isNew ? '/services' : target.startsWith('/') && !target.startsWith('//') ? target : '/')
  } catch (e) {
    error.value = (e as Error).message
  } finally {
    busy.value = false
  }
}
</script>

<template>
  <div class="login">
    <form class="panel" @submit.prevent="submit">
      <img src="/favicon.svg" alt="" width="52" height="52" />
      <h1>{{ session.setupRequired ? 'Welcome' : 'DeveMediaManager' }}</h1>
      <p class="soft">{{ session.setupRequired ? 'Choose a username and password. You need them to log in from now on.' : 'Log in to continue.' }}</p>
      <v-text-field v-model="username" label="Username" autocomplete="username" autofocus required hide-details class="mb-4" />
      <v-text-field v-model="password" label="Password" type="password" :autocomplete="session.setupRequired ? 'new-password' : 'current-password'" required :hint="session.setupRequired ? 'At least 8 characters' : undefined" :persistent-hint="session.setupRequired" :hide-details="!session.setupRequired" class="mb-4" />
      <v-text-field v-if="session.setupRequired" v-model="repeated" label="Password again" type="password" autocomplete="new-password" required hide-details class="mb-4" />
      <v-alert v-if="error" type="error" variant="tonal" density="compact" class="mb-4 text-start">{{ error }}</v-alert>
      <v-btn type="submit" color="primary" size="large" block :loading="busy">{{ session.setupRequired ? 'Create account' : 'Log in' }}</v-btn>
    </form>
  </div>
</template>

<style scoped>
.login {
  align-items: center;
  background: radial-gradient(900px 500px at 50% 0, rgba(51, 140, 237, 0.16), transparent);
  display: flex;
  justify-content: center;
  min-height: 100dvh;
  padding: 20px;
}

form {
  max-width: 400px;
  padding: 36px 32px;
  text-align: center;
  width: 100%;
}

h1 {
  font-size: 1.5rem;
  font-weight: 650;
  margin: 14px 0 4px;
}

p {
  margin: 0 0 24px;
}
</style>
