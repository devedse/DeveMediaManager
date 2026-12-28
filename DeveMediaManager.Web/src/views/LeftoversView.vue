<script setup lang="ts">
import { mdiCheckCircleOutline, mdiHelpCircleOutline, mdiMagnify, mdiRefresh, mdiServerNetworkOutline, mdiTrashCanOutline } from '@mdi/js'
import { computed, reactive, ref, shallowRef, useTemplateRef, watch } from 'vue'
import { api, type Leftover, type LeftoverOptions, type RemovalMode } from '@/api'
import BarList from '@/charts/BarList.vue'
import CheckNotice from '@/cleanup/CheckNotice.vue'
import DetailDrawer from '@/cleanup/DetailDrawer.vue'
import FileList from '@/cleanup/FileList.vue'
import { mayBeOnlyCopy, reasonOf, reasons } from '@/cleanup/leftovers'
import MediaMissing from '@/cleanup/MediaMissing.vue'
import OptionsForm from '@/cleanup/OptionsForm.vue'
import { useAutoQuestion } from '@/cleanup/useAutoQuestion'
import { isWaitingFor, useAction, usePageData } from '@/cleanup/usePageData'
import { rowHeight, rowsStyle, useColumns } from '@/columns'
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
import ScrollBars from '@/components/ScrollBars.vue'
import SelectionBar from '@/components/SelectionBar.vue'
import SidePanel from '@/components/SidePanel.vue'
import SortMenu from '@/components/SortMenu.vue'
import { formatAgo, formatDate, formatSize, plural } from '@/format'
import '@/list.css'
import { features, isOn, jobs, notify, saveFeature, services, useRowCount } from '@/state'
import { useWidth } from '@/width'

/** What stayed behind in the folders of the download clients. */
const { data, reload } = usePageData('leftovers', api.leftovers)
const { isSaving, run } = useAction()
const search = ref('')
const reason = ref<string | null>(null)
const selected = ref<string[]>([])
const opened = shallowRef<Leftover | null>(null)

const feature = computed(() => features.leftovers!)
const options = computed(() => feature.value.options as LeftoverOptions)
const sum = (list: Leftover[]) => list.reduce((total, leftover) => total + leftover.freesBytes, 0)
const all = computed(() => data.value?.items ?? [])
const ready = computed(() => all.value.filter((leftover) => leftover.canGo))
const hasClient = computed(() => services.value?.connections.some((connection) => ['qbittorrent', 'nzbget'].includes(connection.type)) ?? true)
const isChecking = computed(() => isWaitingFor('CheckLeftovers'))
const going = computed(() => new Set(jobs.value.filter((job) => job.kind === 'RemoveLeftover').map((job) => job.payload.path)))
const bars = computed(() =>
  reasons.map(({ key, title }) => ({ key, title, list: all.value.filter((leftover) => leftover.reason === key) })).filter(({ list }) => list.length > 0)
    .map(({ key, title, list }) => ({ key, label: title, value: sum(list), text: sum(list) ? formatSize(sum(list)) : 'Nothing', note: plural(list.length, 'item'), isLink: true, isMuted: reason.value !== null && reason.value !== key })),
)
const shown = computed(() => all.value.filter((leftover) => (reason.value === null || leftover.reason === reason.value) && leftover.name.toLowerCase().includes(search.value.trim().toLowerCase())))
const reasonCount = useRowCount('reasons', 5)
watch(data, (value) => value && reasonCount.remember(bars.value.length), { immediate: true })
const visibleSelection = computed({ get: () => shown.value.filter((leftover) => selected.value.includes(leftover.path)).map((leftover) => leftover.path), set: (value) => (selected.value = value) })
const selectedLeftovers = computed(() => shown.value.filter((leftover) => selected.value.includes(leftover.path)))

const clientCount = computed(() => new Set(all.value.map((leftover) => leftover.client)).size)
const removableText = (leftover: Leftover) => (leftover.canGo ? 'Now' : leftover.reason === 'Busy' ? 'No' : 'Only manually')
const list = useColumns<Leftover>('leftovers', { key: 'frees', order: 'desc' }, useWidth(useTemplateRef<HTMLElement>('main')), () => [
  { key: 'name', title: 'Name', align: 'start', value: (l) => l.name.toLowerCase() },
  { key: 'frees', title: 'Frees up', width: 104, align: 'end', value: (l) => l.freesBytes },
  { key: 'reason', title: 'Reason', width: 184, align: 'start', value: (l) => reasons.findIndex((entry) => entry.key === l.reason), text: (l) => reasonOf(l.reason).title },
  { key: 'canGo', title: 'Removable', width: 124, align: 'start', value: (l) => (l.canGo ? 0 : l.reason === 'Busy' ? 2 : 1), text: (l) => (l.canGo ? 'Can be removed' : null) },
  { key: 'size', title: 'Size', width: 92, align: 'end', value: (l) => l.sizeBytes, text: (l) => (l.sizeBytes === l.freesBytes ? null : `Size ${formatSize(l.sizeBytes)}`) },
  { key: 'changed', title: 'Last changed', width: 134, align: 'start', value: (l) => -Date.parse(l.changedAt), text: (l) => `Changed ${formatAgo(l.changedAt)}` },
  { key: 'client', title: 'Client', width: 124, align: 'start', value: (l) => l.client, text: (l) => (clientCount.value > 1 ? l.client : null) },
], () => shown.value, true)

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
  else await run(() => saveFeature('leftovers', { mode }), () => notify('Leftovers was set to Manual'))
}

async function turnOnAuto() {
  await agree((confirmed) => run(() => saveFeature('leftovers', { mode: 'Auto', confirmed }), () => notify('Leftovers was set to Auto')))
}

const removable = reasons.filter((entry) => entry.key !== 'Busy')
</script>

<template>
  <div class="page" :class="{ 'list-page': isOn('leftovers') && (!data || all.length > 0) }">
    <PageHeader title="Leftovers" subtitle="Failed downloads, fakes and unused files in your download folders.">
      <template v-if="isOn('leftovers')">
        <ModeSwitch v-if="data?.hasMedia !== false" :mode="feature.pausedBecause ? 'Manual' : feature.mode!" :disabled="isSaving || !data" @choose="chooseMode" />
        <v-btn :prepend-icon="mdiRefresh" variant="tonal" height="40" width="132" :disabled="isChecking || !hasClient" @click="run(api.checkLeftovers)">{{ isChecking ? 'Checking' : 'Check now' }}</v-btn>
      </template>
      <template v-if="isOn('leftovers')" #corner>
        <HistoryButton kind="Leftovers" label="Removal history" />
        <FeatureSettings feature="leftovers" off-text="When this is off, your download folders are not checked.">
          <template #default="{ save, isSaving: isSavingOptions }">
            <OptionsForm v-slot="{ form }" :options="options" :is-saving="isSavingOptions" @save="save">
              <FormField v-slot="{ id }" label="Only remove when unchanged for"><v-text-field :id="id" v-model.number="form.minimumDays" type="number" min="1" max="365" suffix="days" /></FormField>
              <div>
                <div class="small font-weight-bold mb-1">What can be removed</div>
                <v-checkbox v-for="entry in removable" :key="entry.key" v-model="form.reasons" :value="entry.key" :label="entry.title" />
              </div>
              <p class="small soft">Everything else can still be removed manually. Suspicious downloads can be removed right away.</p>
            </OptionsForm>
          </template>
        </FeatureSettings>
      </template>
    </PageHeader>

    <FeatureOff v-if="!isOn('leftovers')" feature="leftovers" text="Turn it on to find failed downloads, fakes and files that are no longer used." />
    <EmptyState v-else-if="data && !hasClient" :icon="mdiServerNetworkOutline" title="No download client connected" text="Connect NZBGet or qBittorrent, so DeveMediaManager knows which downloads are still in progress.">
      <v-btn color="primary" size="large" to="/services">Go to Services</v-btn>
    </EmptyState>
    <MediaMissing v-else-if="data && !data.hasMedia" text="DeveMediaManager needs access to your download folders to find leftovers." />

    <template v-else>
      <PausedNotice v-if="feature.pausedBecause" :reason="feature.pausedBecause" class="mb-5" @look="chooseMode('Auto')" />
      <CheckNotice v-if="data?.problem" :problem="data.problem" :effect="all.length ? 'Showing the results of the last successful check.' : undefined" class="mb-5" />
      <EmptyState v-if="data && all.length === 0 && (data.problem || !data.isCurrent)" :icon="mdiHelpCircleOutline" title="No results yet" :text="data.problem ? 'DeveMediaManager checks again after every sync, or when you select Check now.' : 'Your download folders have not been checked yet. This happens after every sync.'" />
      <EmptyState v-else-if="data && all.length === 0" :icon="mdiCheckCircleOutline" title="No leftovers found" text="Everything in your download folders is still in use. This is checked again after every sync." />
      <div v-else :key="`layout-${data !== null}`" class="list-layout">
        <SidePanel title="Reasons" text="What each type frees up. Select one to filter the list." :summary="reason ? reasonOf(reason as Leftover['reason']).title : data ? plural(bars.length, 'reason') : ''">
          <template v-if="data">
            <BarList :bars="bars" @choose="(key) => (reason = reason === key ? null : key)" />
            <p v-if="reason" class="small soft mt-3">{{ reasonOf(reason as Leftover['reason']).text }}</p>
            <p v-else-if="ready.length === 0" class="small soft mt-4">None of these match the settings of this page, so nothing is removed unless you select it.</p>
          </template>
          <div v-else class="d-grid ga-5"><PlaceHolder v-for="i in reasonCount.expected" :key="i" height="24px" class="mb-4" /></div>
        </SidePanel>

        <div ref="main" class="list-main">
          <div class="list-toolbar">
            <v-text-field v-model="search" :prepend-inner-icon="mdiMagnify" placeholder="Search" aria-label="Search leftovers" clearable @click:clear="search = ''" />
            <SortMenu v-if="list.hasHidden.value" v-model="list.sortBy.value" :columns="list.all.value" />
            <v-btn variant="tonal" height="40" :prepend-icon="mdiTrashCanOutline" :disabled="ready.length === 0" @click="askToRemove(ready)">{{ ready.length ? `Remove ${plural(ready.length, 'leftover')}, ${formatSize(sum(ready))}` : 'Select items to remove' }}</v-btn>
            <span class="small soft num count"><template v-if="data">{{ plural(shown.length, 'item') }}, {{ formatSize(sum(shown)) }} can be freed</template><PlaceHolder v-else :width="170" /></span>
          </div>
          <section class="panel list-panel" :style="data ? rowsStyle(shown.length, selectedLeftovers.length > 0, list.hasHidden.value) : undefined">
            <template v-if="data">
              <v-data-table-virtual
                v-model="visibleSelection"
                v-model:sort-by="list.sortBy.value"
                :headers="list.headers.value"
                :custom-key-sort="list.keepOrder.value"
                :items="list.sorted.value"
                item-value="path"
                :item-height="rowHeight(list.hasHidden.value)"
                fixed-header
                must-sort
                hover
                show-select
                select-strategy="all"
                class="list-table can-select can-open leftover-table"
                :class="{ selecting: selectedLeftovers.length > 0, tall: list.hasHidden.value }"
                :row-props="({ item }: { item: Leftover }) => ({ class: { going: going.has(item.path) } })"
                @click:row="(_: Event, row: { item: Leftover }) => (opened = row.item)"
              >
                <template #[`item.data-table-select`]="{ internalItem, isSelected, toggleSelect, index, item }">
                  <div class="select" @click.stop="item.reason !== 'Busy' && toggleSelect(internalItem, index, $event as MouseEvent)"><v-checkbox-btn :model-value="isSelected(internalItem)" density="compact" color="accent" :disabled="item.reason === 'Busy'" :aria-label="`Select ${item.name}`" @click.stop="toggleSelect(internalItem, index, $event as MouseEvent)" /></div>
                </template>
                <template #[`item.name`]="{ item }">
                  <button type="button" class="opener" @click.stop="opened = item"><span class="cell-name d-block" :title="item.name">{{ item.name }}</span><span v-if="list.describe(item)" class="below"><v-icon v-if="list.isHidden('reason')" :icon="reasonOf(item.reason).icon" :color="reasonOf(item.reason).color" size="15" class="mr-1" />{{ list.describe(item) }}</span><span class="below" :title="item.explanation">{{ item.explanation }}</span></button>
                </template>
                <template #[`item.reason`]="{ item }"><span class="d-flex align-center ga-2"><v-icon :icon="reasonOf(item.reason).icon" :color="reasonOf(item.reason).color" size="18" />{{ reasonOf(item.reason).title }}</span></template>
                <template #[`item.frees`]="{ item }"><span class="num" :class="item.freesBytes ? 'font-weight-medium' : 'soft'">{{ item.freesBytes ? formatSize(item.freesBytes) : 'Nothing' }}</span></template>
                <template #[`item.size`]="{ item }"><span class="num">{{ formatSize(item.sizeBytes) }}</span></template>
                <template #[`item.client`]="{ item }"><span class="truncate d-block">{{ item.client }}</span></template>
                <template #[`item.changed`]="{ item }"><span :title="formatDate(item.changedAt)">{{ formatAgo(item.changedAt) }}</span></template>
                <template #[`item.canGo`]="{ item }"><span :class="item.canGo ? 'now' : 'soft'">{{ going.has(item.path) ? 'Queued' : removableText(item) }}</span></template>
                <template #no-data><div class="py-12 soft">No leftovers match these filters.</div></template>
              </v-data-table-virtual>
              <ScrollBars />
            </template>
            <div v-else class="pa-5"><PlaceHolder v-for="i in 7" :key="i" height="40px" class="mb-6" /></div>
            <SelectionBar v-if="selectedLeftovers.length > 0" :count="selectedLeftovers.length" :bytes="sum(selectedLeftovers)" bytes-text=" will be freed" @clear="selected = []">
              <v-btn :prepend-icon="mdiTrashCanOutline" color="danger" height="38" @click="askToRemove(selectedLeftovers)">Remove</v-btn>
            </SelectionBar>
          </section>
        </div>
      </div>
    </template>

    <DetailDrawer
      :model-value="opened !== null"
      :title="opened?.name ?? ''"
      :facts="opened ? [['Reason', reasonOf(opened.reason).title], ['Size', formatSize(opened.sizeBytes)], ['Frees up', opened.freesBytes ? formatSize(opened.freesBytes) : 'Nothing'], ['Client', opened.client], ['Last changed', `${formatDate(opened.changedAt)}, ${formatAgo(opened.changedAt)}`]] : []"
      @update:model-value="(value) => !value && (opened = null)"
    >
      <p>{{ opened?.explanation }}<template v-if="opened && mayBeOnlyCopy(opened)"> This may be your only copy.</template></p>
      <p v-if="opened" class="soft">{{ reasonOf(opened.reason).text }}</p>
      <div v-if="opened && opened.reason !== 'Busy'"><v-btn :prepend-icon="mdiTrashCanOutline" color="danger" height="40" :disabled="going.has(opened.path)" @click="askToRemove([opened])">Remove</v-btn></div>
      <section>
        <h3>Files</h3>
        <p class="path mb-3">{{ opened?.path }}</p>
        <FileList :files="opened?.files ?? []" :expected="1" />
      </section>
    </DetailDrawer>

    <ConfirmDialog v-model="removal.isOpen" :title="`Remove ${plural(removal.items.length, 'leftover')}?`" :items="toRows(removal.items)" :confirm-text="`Remove ${plural(removal.items.length, 'leftover')}`" :is-saving="isSaving" :warnings="[removal.items.some(mayBeOnlyCopy) && (removal.items.length === 1 ? 'This may be your only copy, because your library doesn\'t use all of these files.' : 'Some of these may be your only copies, because your library doesn\'t use all of these files.')]" @confirm="remove">
      <p>{{ sum(removal.items) ? `This permanently deletes the files and frees up ${formatSize(sum(removal.items))}.` : removal.items.every((leftover) => leftover.files.length === 0) ? 'There are no files in it, so this frees up no space.' : 'This deletes the files from the download folder, but frees up no space: the same files are also in another folder (hardlinked), and are kept there.' }}<template v-if="removal.items.some((leftover) => leftover.reason === 'Suspicious')"> Suspicious downloads in the queue of Radarr or Sonarr are added to the blocklist, so they search for another release.</template></p>
    </ConfirmDialog>

    <ConfirmDialog v-model="isAskingAuto" title="Turn on Auto for leftovers?" :items="toRows(autoList)" :confirm-text="autoList.length ? `Turn on and remove ${autoList.length}` : 'Turn on Auto'" :is-saving="isSaving" :is-blocked="isOld" :warnings="[oldList]" @confirm="turnOnAuto">
      <p>{{ autoList.length ? `This removes ${plural(autoList.length, 'leftover')} now and frees up ${formatSize(sum(autoList))}.` : 'No leftovers can be removed right now.' }} After every sync, leftovers of the types selected in the settings are removed automatically: {{ options.reasons.map((key) => reasonOf(key).title.toLowerCase()).join(', ') || 'nothing' }}.</p>
      <template v-if="isOld" #actions><v-btn color="primary" height="42" class="mr-auto" :loading="isChecking" @click="run(api.checkLeftovers)">Check now</v-btn></template>
    </ConfirmDialog>
  </div>
</template>

<style scoped>
.now {
  color: var(--accent);
  font-weight: 600;
}
</style>
