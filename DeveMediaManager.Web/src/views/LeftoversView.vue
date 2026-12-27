<script setup lang="ts">
import { mdiCheckCircleOutline, mdiHelpCircleOutline, mdiMagnify, mdiRefresh, mdiServerNetworkOutline, mdiTrashCanOutline } from '@mdi/js'
import { computed, reactive, ref, shallowRef, watch } from 'vue'
import { api, type Leftover, type LeftoverOptions, type RemovalMode } from '@/api'
import '@/cleanup/table.css'
import BarList from '@/charts/BarList.vue'
import { column, selectColumn } from '@/cleanup/columns'
import CheckNotice from '@/cleanup/CheckNotice.vue'
import DetailDrawer from '@/cleanup/DetailDrawer.vue'
import FileList from '@/cleanup/FileList.vue'
import { reasonOf, reasons } from '@/cleanup/leftovers'
import MediaMissing from '@/cleanup/MediaMissing.vue'
import OptionsForm from '@/cleanup/OptionsForm.vue'
import { useAutoQuestion } from '@/cleanup/useAutoQuestion'
import { isWaitingFor, useAction, usePageData } from '@/cleanup/usePageData'
import ConfirmDialog from '@/components/ConfirmDialog.vue'
import EmptyState from '@/components/EmptyState.vue'
import FeatureOff from '@/components/FeatureOff.vue'
import FeatureSettings from '@/components/FeatureSettings.vue'
import FormField from '@/components/FormField.vue'
import ModeSwitch from '@/components/ModeSwitch.vue'
import HistoryButton from '@/components/HistoryButton.vue'
import PageHeader from '@/components/PageHeader.vue'
import PausedNotice from '@/components/PausedNotice.vue'
import PlaceHolder from '@/components/PlaceHolder.vue'
import SelectionBar from '@/components/SelectionBar.vue'
import { formatAgo, formatDate, formatSize, plural } from '@/format'
import { features, isOn, jobs, notify, saveFeature, services, usePreference, useRowCount } from '@/state'

/** What stayed behind in the folders of the download clients. */
const { data, reload } = usePageData('leftovers', api.leftovers)
const { isSaving, run } = useAction()
const search = ref('')
const reason = ref<string | null>(null)
const sortBy = usePreference<{ key: string; order: 'asc' | 'desc' }[]>('sort.leftovers', [{ key: 'size', order: 'desc' }])
const selected = ref<string[]>([])
const opened = shallowRef<Leftover | null>(null)

const feature = computed(() => features.leftovers!)
const options = computed(() => feature.value.options as LeftoverOptions)
const sum = (list: Leftover[], value: (leftover: Leftover) => number = (leftover) => leftover.sizeBytes) => list.reduce((total, leftover) => total + value(leftover), 0)
const all = computed(() => data.value?.items ?? [])
const ready = computed(() => all.value.filter((leftover) => leftover.canGo))
const hasClient = computed(() => services.value?.connections.some((connection) => ['qbittorrent', 'nzbget'].includes(connection.type)) ?? true)
const isChecking = computed(() => isWaitingFor('CheckLeftovers'))
const going = computed(() => new Set(jobs.value.filter((job) => job.kind === 'RemoveLeftover').map((job) => job.payload.path)))
const bars = computed(() =>
  reasons.map(({ key, title }) => ({ key, title, list: all.value.filter((leftover) => leftover.reason === key) })).filter(({ list }) => list.length > 0)
    .map(({ key, title, list }) => ({ key, label: title, value: sum(list), text: formatSize(sum(list)), note: plural(list.length, 'item'), isLink: true, isMuted: reason.value !== null && reason.value !== key })),
)
const shown = computed(() => all.value.filter((leftover) => (reason.value === null || leftover.reason === reason.value) && leftover.name.toLowerCase().includes(search.value.trim().toLowerCase())))
const reasonCount = useRowCount('reasons', 5)
watch(data, (value) => value && reasonCount.remember(bars.value.length), { immediate: true })
const visibleSelection = computed({ get: () => shown.value.filter((leftover) => selected.value.includes(leftover.path)).map((leftover) => leftover.path), set: (value) => (selected.value = value) })
const selectedLeftovers = computed(() => shown.value.filter((leftover) => selected.value.includes(leftover.path)))

const headers = [
  selectColumn,
  column<Leftover>('name', 'What', null, (l) => l.name.toLowerCase()),
  column<Leftover>('reason', 'Why it is here', 180, (l) => reasons.findIndex((entry) => entry.key === l.reason)),
  column<Leftover>('size', 'Size', 90, (l) => l.sizeBytes, 'end'),
  column<Leftover>('canGo', 'Can go', 100, (l) => (l.canGo ? 0 : 1)),
  column<Leftover>('client', 'Client', 130, (l) => l.client),
  column<Leftover>('changed', 'Last changed', 140, (l) => -Date.parse(l.changedAt)),
]

const removal = reactive({ isOpen: false, items: [] as Leftover[] })
const askToRemove = (items: Leftover[]) => Object.assign(removal, { isOpen: true, items: items.filter((leftover) => leftover.reason !== 'Busy') })
const toRows = (items: Leftover[]) => items.map((leftover) => ({ key: leftover.path, title: leftover.name, note: leftover.explanation, bytes: leftover.freesBytes }))

async function remove() {
  const isAccepted = await run(() => api.removeLeftovers(removal.items))
  removal.isOpen = false
  if (!isAccepted) return reload() // One of them is something else by now.
  opened.value = null
  selected.value = []
}

const { isOpen: isAskingAuto, items: autoList, ask, agree, isOld, warning: oldList } = useAutoQuestion(data, reload, () => ready.value)

async function chooseMode(mode: RemovalMode) {
  if (mode === 'Auto') ask()
  else await run(() => saveFeature('leftovers', { mode }), () => notify('Leftovers is on Manual now, and removes nothing by itself'))
}

async function turnOnAuto() {
  await agree((confirmed) => run(() => saveFeature('leftovers', { mode: 'Auto', confirmed }), () => notify('Leftovers is on Auto now')))
}

const removable = reasons.filter((entry) => entry.key !== 'Busy')
</script>

<template>
  <div class="page">
    <PageHeader title="Leftovers" subtitle="What stayed behind in your download folders, and downloads that can't be trusted.">
      <template v-if="isOn('leftovers')">
        <ModeSwitch v-if="data?.hasMedia !== false" :mode="feature.pausedBecause ? 'Manual' : feature.mode!" :disabled="isSaving || !data" @choose="chooseMode" />
        <v-btn :prepend-icon="mdiRefresh" variant="tonal" height="40" width="132" :disabled="isChecking || !hasClient" @click="run(api.checkLeftovers)">{{ isChecking ? 'Checking' : 'Check now' }}</v-btn>
      </template>
      <template v-if="isOn('leftovers')" #corner>
        <HistoryButton kind="Leftovers" label="What happened to leftovers" />
        <FeatureSettings feature="leftovers" off-text="When this is off, the app doesn't look in your download folders.">
          <template #default="{ save, isSaving: isSavingOptions }">
            <OptionsForm v-slot="{ form }" :options="options" :is-saving="isSavingOptions" @save="save">
              <FormField v-slot="{ id }" label="Can go when nothing changed in it for"><v-text-field :id="id" v-model.number="form.minimumDays" type="number" min="1" max="365" suffix="days" /></FormField>
              <div>
                <div class="small font-weight-bold mb-1">What can go</div>
                <v-checkbox v-for="entry in removable" :key="entry.key" v-model="form.reasons" :value="entry.key" :label="entry.title" />
              </div>
              <p class="small soft">You can always remove the others by hand. Something suspicious doesn't have to wait.</p>
            </OptionsForm>
          </template>
        </FeatureSettings>
      </template>
    </PageHeader>

    <FeatureOff v-if="!isOn('leftovers')" feature="leftovers" text="Turn it on to find failed downloads, fakes, and files that nothing needs anymore." />
    <EmptyState v-else-if="data && !hasClient" :icon="mdiServerNetworkOutline" title="No download client yet" text="Connect NZBGet or qBittorrent, so the app knows which downloads are still busy.">
      <v-btn color="primary" size="large" to="/services">Go to Services</v-btn>
    </EmptyState>
    <MediaMissing v-else-if="data && !data.hasMedia" text="The app has to look in your download folders to see what stayed behind." />

    <template v-else>
      <PausedNotice v-if="feature.pausedBecause" :reason="feature.pausedBecause" class="mb-5" @look="chooseMode('Auto')" />
      <CheckNotice v-if="data?.problem" :problem="data.problem" :effect="all.length ? 'This is still the list of the time before.' : undefined" class="mb-5" />
      <EmptyState v-if="data && all.length === 0 && (data.problem || !data.isCurrent)" :icon="mdiHelpCircleOutline" title="Not known yet" :text="data.problem ? 'The app looks for leftovers again after every sync, or when you press Check now.' : 'The app has to look in your download folders first. It does that after every sync.'" />
      <EmptyState v-else-if="data && all.length === 0" :icon="mdiCheckCircleOutline" title="Nothing stayed behind" text="Your download folders only have what is still used. After every sync the app looks again." />
      <div v-else :key="`layout-${data !== null}`" class="cleanup-layout">
        <section class="panel">
          <h2 class="panel-title">Why it is still there</h2>
          <p class="small soft mb-3">Choose one to see only those.</p>
          <template v-if="data">
            <BarList :bars="bars" @choose="(key) => (reason = reason === key ? null : key)" />
            <p v-if="reason" class="small soft mt-3">{{ reasonOf(reason as Leftover['reason']).text }}</p>
            <v-btn v-if="ready.length > 0" variant="tonal" height="40" block class="mt-4" :prepend-icon="mdiTrashCanOutline" @click="askToRemove(ready)">Remove what can go, {{ formatSize(sum(ready, (leftover) => leftover.freesBytes)) }}</v-btn>
          </template>
          <div v-else class="d-grid ga-5"><PlaceHolder v-for="i in reasonCount.expected" :key="i" height="24px" class="mb-4" /></div>
        </section>

        <div class="cleanup-list">
          <div class="cleanup-toolbar">
            <v-text-field v-model="search" :prepend-inner-icon="mdiMagnify" placeholder="Search leftovers" aria-label="Search leftovers" clearable @click:clear="search = ''" />
            <span v-if="data" class="small soft num ml-auto">{{ plural(shown.length, 'item') }}, {{ formatSize(sum(shown)) }}</span>
          </div>
          <section class="panel cleanup-panel">
            <v-data-table-virtual
              v-if="data"
              v-model="visibleSelection"
              v-model:sort-by="sortBy"
              :headers="headers"
              :items="shown"
              item-value="path"
              :item-height="72"
              fixed-header
              must-sort
              hover
              show-select
              select-strategy="all"
              class="cleanup-table leftover-table"
              :class="{ selecting: selectedLeftovers.length > 0 }"
              :row-props="({ item }: { item: Leftover }) => ({ class: { going: going.has(item.path) } })"
              @click:row="(_: Event, row: { item: Leftover }) => (opened = row.item)"
            >
              <template #[`item.data-table-select`]="{ internalItem, isSelected, toggleSelect, index, item }">
                <div class="select" @click.stop="item.reason !== 'Busy' && toggleSelect(internalItem, index, $event as MouseEvent)"><v-checkbox-btn :model-value="isSelected(internalItem)" density="compact" color="accent" :disabled="item.reason === 'Busy'" :aria-label="`Select ${item.name}`" @click.stop="toggleSelect(internalItem, index, $event as MouseEvent)" /></div>
              </template>
              <template #[`item.name`]="{ item }">
                <button type="button" class="opener" @click.stop="opened = item"><span class="cell-name d-block" :title="item.name">{{ item.name }}</span><span class="why" :title="item.explanation">{{ item.explanation }}</span></button>
              </template>
              <template #[`item.reason`]="{ item }"><span class="d-flex align-center ga-2"><v-icon :icon="reasonOf(item.reason).icon" :color="reasonOf(item.reason).color" size="18" />{{ reasonOf(item.reason).title }}</span></template>
              <template #[`item.size`]="{ item }"><span class="num font-weight-medium">{{ formatSize(item.sizeBytes) }}</span></template>
              <template #[`item.client`]="{ item }"><span class="truncate d-block">{{ item.client }}</span></template>
              <template #[`item.changed`]="{ item }"><span :title="formatDate(item.changedAt)">{{ formatAgo(item.changedAt) }}</span></template>
              <template #[`item.canGo`]="{ item }"><span :class="item.canGo ? 'now' : 'soft'">{{ going.has(item.path) ? 'Waiting' : item.canGo ? 'Now' : item.reason === 'Busy' ? 'No' : 'By hand' }}</span></template>
              <template #no-data><div class="py-12 soft">Nothing matches.</div></template>
            </v-data-table-virtual>
            <div v-else class="pa-5"><PlaceHolder v-for="i in 7" :key="i" height="40px" class="mb-6" /></div>
            <SelectionBar v-if="selectedLeftovers.length > 0" :count="selectedLeftovers.length" :bytes="sum(selectedLeftovers, (leftover) => leftover.freesBytes)" bytes-text=" comes back" @clear="selected = []">
              <v-btn :prepend-icon="mdiTrashCanOutline" color="danger" height="38" @click="askToRemove(selectedLeftovers)">Remove</v-btn>
            </SelectionBar>
          </section>
        </div>
      </div>
    </template>

    <DetailDrawer
      :model-value="opened !== null"
      :title="opened?.name ?? ''"
      :facts="opened ? [['Why it is here', reasonOf(opened.reason).title], ['Size', formatSize(opened.sizeBytes)], ['Gives back', opened.freesBytes ? formatSize(opened.freesBytes) : 'Nothing'], ['Client', opened.client], ['Last changed', `${formatDate(opened.changedAt)}, ${formatAgo(opened.changedAt)}`]] : []"
      @update:model-value="(value) => !value && (opened = null)"
    >
      <p>{{ opened?.explanation }}</p>
      <div v-if="opened && opened.reason !== 'Busy'"><v-btn :prepend-icon="mdiTrashCanOutline" color="danger" height="40" :disabled="going.has(opened.path)" @click="askToRemove([opened])">Remove</v-btn></div>
      <section>
        <h3>Files</h3>
        <p class="path mb-3">{{ opened?.path }}</p>
        <FileList :files="opened?.files ?? []" :expected="1" />
      </section>
    </DetailDrawer>

    <ConfirmDialog v-model="removal.isOpen" :title="`Remove ${plural(removal.items.length, 'leftover')}?`" :items="toRows(removal.items)" :confirm-text="`Remove ${plural(removal.items.length, 'leftover')}`" :is-saving="isSaving" :warnings="[removal.items.some((leftover) => ['NeverImported', 'WithoutTorrent', 'Unknown'].includes(leftover.reason) && leftover.freesBytes > 0) && 'Some of these were never in your library as far as is known, so this may be the only copy.']" @confirm="remove">
      <p>The files are deleted, and that can't be undone. This gives back {{ formatSize(sum(removal.items, (leftover) => leftover.freesBytes)) }}.<template v-if="removal.items.some((leftover) => leftover.reason === 'Suspicious')"> When Radarr or Sonarr waits for something suspicious, they look for another download.</template></p>
    </ConfirmDialog>

    <ConfirmDialog v-model="isAskingAuto" title="Let leftovers go by themselves?" :items="toRows(autoList)" :confirm-text="autoList.length ? `Turn on, and remove these ${autoList.length}` : 'Turn on Auto'" :is-saving="isSaving" :is-blocked="isOld" :warnings="[oldList]" @confirm="turnOnAuto">
      <p>{{ autoList.length ? `It starts with ${autoList.length === 1 ? 'this one' : `these ${autoList.length}`}, which gives back ${formatSize(sum(autoList, (leftover) => leftover.freesBytes))}.` : 'Nothing can go right now.' }} After every sync it removes what is chosen in the settings of this page: {{ options.reasons.map((key) => reasonOf(key).title.toLowerCase()).join(', ') || 'nothing' }}.</p>
      <template v-if="isOld" #actions><v-btn color="primary" height="42" class="mr-auto" :loading="isChecking" @click="run(api.checkLeftovers)">Check now</v-btn></template>
    </ConfirmDialog>
  </div>
</template>

<style scoped>
.leftover-table :deep(table) {
  min-width: 960px;
}

.now {
  color: var(--accent);
  font-weight: 600;
}
</style>
