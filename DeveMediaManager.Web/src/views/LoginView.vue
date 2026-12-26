<script setup lang="ts">
import { mdiAlertCircle } from '@mdi/js'
import { onMounted, ref } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { api } from '@/api'
import FormField from '@/components/FormField.vue'
import { loadSession, session } from '@/state'

const route = useRoute()
const router = useRouter()
const isNew = session.setupRequired
const username = ref('')
const password = ref('')
const repeated = ref('')
const problem = ref('')
const busy = ref(false)
const isHelpOpen = ref(false)

// The autofocus of the text field does it again a moment later, and then what someone types ends up in the wrong field.
const first = ref<{ focus: () => void }>()
onMounted(() => first.value?.focus())

async function submit() {
  problem.value = ''
  if (isNew && password.value !== repeated.value) {
    problem.value = 'The passwords are not the same.'
    return
  }

  busy.value = true
  try {
    await (isNew ? api.setup(username.value, password.value) : api.login(username.value, password.value))
    await loadSession()
    const target = String(route.query.to ?? '/')
    await router.push(isNew ? '/services' : target.startsWith('/') && !target.startsWith('//') ? target : '/')
  } catch (error) {
    problem.value = (error as Error).message
  } finally {
    busy.value = false
  }
}
</script>

<template>
  <div class="login">
    <img src="/logo.svg" alt="" width="190" height="177" />
    <h1>{{ isNew ? 'Welcome to DeveMediaManager' : 'DeveMediaManager' }}</h1>
    <p class="soft">{{ isNew ? 'Choose a username and password. You need them to log in from now on.' : 'Log in to continue.' }}</p>
    <form class="panel" @submit.prevent="submit">
      <FormField v-slot="{ id }" label="Username"><v-text-field :id="id" ref="first" v-model="username" autocomplete="username" required /></FormField>
      <FormField label="Password">
        <template #default="{ id }"><v-text-field :id="id" v-model="password" type="password" :autocomplete="isNew ? 'new-password' : 'current-password'" required /></template>
        <template v-if="isNew" #help>At least 8 characters.</template>
      </FormField>
      <FormField v-if="isNew" v-slot="{ id }" label="Password again"><v-text-field :id="id" v-model="repeated" type="password" autocomplete="new-password" required /></FormField>
      <p class="problem" role="alert"><template v-if="problem"><v-icon :icon="mdiAlertCircle" size="18" />{{ problem }}</template></p>
      <v-btn type="submit" color="primary" size="large" block :loading="busy">{{ isNew ? 'Create account' : 'Log in' }}</v-btn>
    </form>
    <template v-if="!isNew">
      <button type="button" class="small soft help" :aria-expanded="isHelpOpen" @click="isHelpOpen = !isHelpOpen">Forgot your password?</button>
      <p class="small soft answer"><template v-if="isHelpOpen">Someone else with an account can remove yours and add it again. Otherwise, run this where Docker runs:<code>docker exec devemediamanager reset-password</code></template></p>
    </template>
  </div>
</template>

<style scoped>
.login {
  align-items: center;
  display: flex;
  flex-direction: column;
  min-height: 100dvh;
  padding: max(24px, 9vh) 20px 24px;
  text-align: center;
}

h1 {
  font-size: 1.75rem;
  font-weight: 700;
  letter-spacing: -0.02em;
  margin: 14px 0 4px;
}

form {
  display: grid;
  gap: 18px;
  margin-top: 26px;
  max-width: 400px;
  padding: 28px;
  text-align: start;
  width: 100%;
}

.problem {
  color: rgb(var(--v-theme-error));
  display: flex;
  font-size: 0.875rem;
  gap: 8px;
  line-height: 1.4;
  margin: -6px 0;
  min-height: 1.4em;
}

.help {
  margin-top: 18px;
}

.help:hover,
.help:focus-visible {
  text-decoration: underline;
}

.answer {
  margin-top: 8px;
  max-width: 460px;
  min-height: 90px;
}

code {
  background: var(--raised);
  border-radius: 8px;
  color: var(--ink);
  display: block;
  margin-top: 8px;
  overflow-wrap: anywhere;
  padding: 8px 12px;
}
</style>
