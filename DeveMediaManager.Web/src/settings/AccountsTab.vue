<script setup lang="ts">
import { mdiAccountOutline, mdiAccountPlusOutline, mdiDeleteOutline, mdiLockOutline } from '@mdi/js'
import { ref } from 'vue'
import { api, type User } from '@/api'
import ConfirmButton from '@/components/ConfirmButton.vue'
import FormField from '@/components/FormField.vue'
import PlaceHolder from '@/components/PlaceHolder.vue'
import { notify, notifyError, useRowCount } from '@/state'

const users = ref<User[] | null>(null)
const rows = useRowCount('users', 1)
const password = ref({ current: '', new: '', repeated: '' })
const added = ref({ username: '', password: '' })
const busy = ref<string | null>(null)

async function load() {
  users.value = await api.users()
  rows.remember(users.value.length)
}

async function run(action: string, work: () => Promise<void>, done: string) {
  busy.value = action
  try {
    await work()
    notify(done)
  } catch (error) {
    notifyError(error)
  } finally {
    busy.value = null
  }
}

function changePassword() {
  if (password.value.new !== password.value.repeated) return notifyError('The new passwords are not the same.')
  return run(
    'password',
    async () => {
      await api.changePassword(password.value.current, password.value.new)
      password.value = { current: '', new: '', repeated: '' }
    },
    'Your password was changed',
  )
}

const add = () =>
  run(
    'add',
    async () => {
      await api.addUser(added.value.username, added.value.password)
      added.value = { username: '', password: '' }
      await load()
    },
    'The account was added',
  )

const remove = (user: User) => run(`remove-${user.id}`, () => api.removeUser(user.id).then(load), `The account ${user.username} was removed`)

load().catch(notifyError)
</script>

<template>
  <div class="columns">
    <form class="panel" @submit.prevent="changePassword">
      <h2>Your password</h2>
      <FormField v-slot="{ id }" label="Current password"><v-text-field :id="id" v-model="password.current" type="password" autocomplete="current-password" required /></FormField>
      <FormField label="New password">
        <template #default="{ id }"><v-text-field :id="id" v-model="password.new" type="password" autocomplete="new-password" required /></template>
        <template #help>At least 8 characters.</template>
      </FormField>
      <FormField v-slot="{ id }" label="New password again"><v-text-field :id="id" v-model="password.repeated" type="password" autocomplete="new-password" required /></FormField>
      <v-btn type="submit" :prepend-icon="mdiLockOutline" color="primary" height="40" class="justify-self-end" :loading="busy === 'password'">Change password</v-btn>
    </form>

    <div class="stack">
      <form class="panel" @submit.prevent="add">
        <div>
          <h2>Add an account</h2>
          <p class="small soft">Everyone with an account can see and change everything.</p>
        </div>
        <FormField v-slot="{ id }" label="Username"><v-text-field :id="id" v-model="added.username" autocomplete="off" required /></FormField>
        <FormField label="Password">
          <template #default="{ id }"><v-text-field :id="id" v-model="added.password" type="password" autocomplete="new-password" required /></template>
          <template #help>At least 8 characters.</template>
        </FormField>
        <v-btn type="submit" :prepend-icon="mdiAccountPlusOutline" color="primary" height="40" class="justify-self-end" :loading="busy === 'add'">Add account</v-btn>
      </form>

      <section class="panel">
        <h2>Accounts</h2>
        <ul>
          <template v-if="users">
            <li v-for="user in users" :key="user.id">
              <v-icon :icon="mdiAccountOutline" class="soft" />
              <span class="flex-grow-1 truncate font-weight-medium">{{ user.username }}</span>
              <span v-if="user.isYou" class="small soft">This is you</span>
              <ConfirmButton v-else :icon="mdiDeleteOutline" label="Remove" :loading="busy === `remove-${user.id}`" @confirm="remove(user)" />
            </li>
          </template>
          <template v-else><li v-for="i in rows.expected" :key="i"><PlaceHolder :width="24" :height="24" /><PlaceHolder :width="140" /></li></template>
        </ul>
      </section>
    </div>
  </div>
</template>

<style scoped>
.columns {
  align-items: start;
  display: grid;
  gap: 22px;
  grid-template-columns: repeat(auto-fit, minmax(min(100%, 380px), 1fr));
  max-width: 1080px;
}

.stack {
  display: grid;
  gap: 22px;
}

form {
  display: grid;
  gap: 18px;
}

h2 {
  font-size: 1.125rem;
  font-weight: 650;
}

.justify-self-end {
  justify-self: end;
}

ul {
  list-style: none;
  margin-top: 8px;
}

li {
  align-items: center;
  display: flex;
  gap: 12px;
  height: 52px;
}

li + li {
  border-top: 1px solid var(--line);
}
</style>
