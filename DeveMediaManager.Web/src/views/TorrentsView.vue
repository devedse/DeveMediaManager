<script setup lang="ts">
import { mdiClockOutline, mdiMagnify, mdiPencilOutline, mdiPlus, mdiRefresh, mdiServerNetworkOutline, mdiTrashCanOutline } from '@mdi/js'
import { computed, reactive, ref, shallowRef, watch } from 'vue'
import { api, type FileUse, type RemovalMode, type Torrent, type TorrentOptions } from '@/api'
import '@/cleanup/table.css'
import { column, selectColumn } from '@/cleanup/columns'
import CheckNotice from '@/cleanup/CheckNotice.vue'
import DetailDrawer from '@/cleanup/DetailDrawer.vue'
import FileList from '@/cleanup/FileList.vue'
import MediaMissing from '@/cleanup/MediaMissing.vue'
import OptionsForm from '@/cleanup/OptionsForm.vue'
import { byTracker, describeRule, groupOf, useGroups, useText, type TrackerRow } from '@/cleanup/torrents'
import TrackerRuleDialog from '@/cleanup/TrackerRuleDialog.vue'
import UsageBar from '@/cleanup/UsageBar.vue'
import { useAutoQuestion } from '@/cleanup/useAutoQuestion'
import { isWaitingFor, useAction, usePageData } from '@/cleanup/usePageData'
import ConfirmDialog from '@/components/ConfirmDialog.vue'
import EmptyState from '@/components/EmptyState.vue'
import FeatureOff from '@/components/FeatureOff.vue'
import FeatureSettings from '@/components/FeatureSettings.vue'
import FormField from '@/components/FormField.vue'
import ModeBadge from '@/components/ModeBadge.vue'
import ModeSwitch from '@/components/ModeSwitch.vue'
import HistoryButton from '@/components/HistoryButton.vue'
import PageHeader from '@/components/PageHeader.vue'
import PlaceHolder from '@/components/PlaceHolder.vue'
import SelectionBar from '@/components/SelectionBar.vue'
import { formatAgo, formatAgoWithTime, formatDate, formatDays, formatRatio, formatSize, plural } from '@/format'
import { features, isOn, jobs, notify, services, usePreference, useRowCount } from '@/state'

/** What the library still uses of every torrent, and a rule per tracker for when the rest may go. */
const { data, reload } = usePageData('torrents', api.torrents)
const { isSaving, run } = useAction()
const trackerCount = useRowCount('trackers', 3)
const search = ref('')
const use = ref<string | null>(null)
const tracker = ref<string | null | undefined>(undefined)
const onlyReady = ref(false)
const sortBy = usePreference<{ key: string; order: 'asc' | 'desc' }[]>('sort.torrents', [{ key: 'frees', order: 'desc' }])
const selected = ref<string[]>([])
const opened = shallowRef<Torrent | null>(null)
const files = shallowRef<FileUse[] | null>(null)

const keyOf = (torrent: Torrent) => `${torrent.clientId} ${torrent.hash}`
const sum = (list: Torrent[], value: (torrent: Torrent) => number) => list.reduce((total, torrent) => total + value(torrent), 0)
const all = computed(() => (data.value?.torrents ?? []).map((torrent) => ({ ...torrent, key: keyOf(torrent) })))
const hasClient = computed(() => services.value?.connections.some((connection) => connection.type === 'qbittorrent') ?? true)
const trackers = computed(() => byTracker(all.value, data.value?.rules ?? []))
const parts = computed(() =>
  useGroups.map((group) => {
    const list = all.value.filter((torrent) => group.uses.includes(torrent.use))
    return { ...group, count: list.length, bytes: sum(list, (torrent) => torrent.sizeBytes) }
  }),
)
const shown = computed(() => {
  const words = search.value.toLowerCase().split(' ').filter(Boolean)
  return all.value.filter((torrent) => (use.value === null || groupOf(torrent.use).key === use.value) && (tracker.value === undefined || torrent.tracker === tracker.value) && (!onlyReady.value || torrent.canGo) && words.every((word) => torrent.name.toLowerCase().includes(word)))
})
const ready = computed(() => all.value.filter((torrent) => torrent.canGo))
watch(data, (value) => value && trackerCount.remember(trackers.value.length), { immediate: true })

const going = computed(() => new Set(jobs.value.filter((job) => job.kind === 'RemoveTorrent').map((job) => `${job.payload.connectionId} ${job.payload.hash}`)))
const isChecking = computed(() => isWaitingFor('CheckTorrents'))
const visibleSelection = computed({ get: () => shown.value.filter((torrent) => selected.value.includes(torrent.key)).map((torrent) => torrent.key), set: (value) => (selected.value = value) })
const selectedTorrents = computed(() => shown.value.filter((torrent) => selected.value.includes(torrent.key)))

const headers = [
  selectColumn,
  column<Torrent>('name', 'Torrent', null, (t) => t.name.toLowerCase()),
  column<Torrent>('use', 'Used for', 170, (t) => useGroups.indexOf(groupOf(t.use))),
  column<Torrent>('size', 'Size', 90, (t) => t.sizeBytes, 'end'),
  column<Torrent>('frees', 'Gives back', 116, (t) => t.freesBytes, 'end'),
  column<Torrent>('canGo', 'Can go', 112, (t) => (t.canGo ? 0 : t.canGoAt ? Date.parse(t.canGoAt) : Number.MAX_VALUE)),
  column<Torrent>('tracker', 'Tracker', 170, (t) => t.tracker ?? ''),
  column<Torrent>('seeding', 'Uploaded for', 126, (t) => t.seedingSeconds, 'end'),
  column<Torrent>('ratio', 'Ratio', 82, (t) => t.ratio ?? -1, 'end'),
]
const seeded = (torrent: Torrent) => (torrent.seedingSeconds < 48 * 3600 ? `${Math.round(torrent.seedingSeconds / 3600)} h` : formatDays(Math.round(torrent.seedingSeconds / 86_400)))
const canGoText = (torrent: Torrent) => (torrent.canGo ? 'Now' : torrent.canGoAt ? `In ${formatDays(Math.max(1, Math.ceil((Date.parse(torrent.canGoAt) - Date.now()) / 86_400_000)))}` : '–')

async function open(torrent: Torrent) {
  opened.value = torrent
  files.value = null
  await run(async () => {
    const loaded = await api.torrentFiles(torrent)
    if (opened.value === torrent) files.value = loaded
  })
}

const removal = reactive({ isOpen: false, torrents: [] as Torrent[] })
const askToRemove = (torrents: Torrent[]) => Object.assign(removal, { isOpen: true, torrents })
const toRows = (torrents: Torrent[]) => torrents.map((torrent) => ({ key: keyOf(torrent), title: torrent.name, note: torrent.explanation, bytes: torrent.freesBytes }))
const onlyCopies = computed(() => removal.torrents.filter((torrent) => torrent.mayBeOnlyCopy).length)
const count = (list: Torrent[], ...uses: Torrent['use'][]) => list.filter((torrent) => uses.includes(torrent.use)).length

async function remove() {
  const isAccepted = await run(() => api.removeTorrents(removal.torrents))
  removal.isOpen = false
  if (!isAccepted) return reload() // One of them is something else by now.
  opened.value = null
  selected.value = []
}

const editing = reactive({ isOpen: false, row: null as TrackerRow | null }) as { isOpen: boolean; row: TrackerRow | null }
const asked = ref<string | null>(null)
const askedRow = computed(() => trackers.value.find((row) => row.tracker === asked.value) ?? null)
const { isOpen: isAskingAuto, items: autoList, ask, agree, isOld, warning: oldList } = useAutoQuestion(data, reload, () => askedRow.value?.ready ?? [])

async function chooseMode(row: TrackerRow, mode: RemovalMode) {
  if (mode === 'Auto') {
    asked.value = row.tracker
    ask()
  } else await run(() => api.saveTrackerRule({ ...row.rule!, tracker: row.tracker!, mode }), () => notify(`The rule for ${row.tracker} is on Manual now, and removes nothing by itself`))
}

async function turnOnAuto() {
  const { rule, tracker: name } = askedRow.value!
  await agree((confirmed) => run(() => api.saveTrackerRule({ ...rule!, tracker: name!, mode: 'Auto', confirmed }), () => notify(`The rule for ${name} is on Auto now`)))
}
</script>

<template>
  <div class="page">
    <PageHeader title="Torrents" subtitle="What your library still uses of each torrent, and when the rest can go.">
      <template v-if="isOn('torrents')">
        <span class="small soft checked">{{ isChecking ? 'Checking' : data?.checkedAt ? `Checked ${formatAgoWithTime(data.checkedAt)}` : '' }}</span>
        <v-btn :prepend-icon="mdiRefresh" variant="tonal" height="40" width="132" :disabled="isChecking || !hasClient" @click="run(api.checkTorrents)">Check now</v-btn>
      </template>
      <template v-if="isOn('torrents')" #corner>
        <HistoryButton kind="Torrents" label="What happened to torrents" />
        <FeatureSettings feature="torrents" off-text="When this is off, your torrents aren't checked and their rules do nothing.">
          <template #default="{ save, isSaving: isSavingOptions }">
            <OptionsForm v-slot="{ form }" :options="features.torrents!.options as TorrentOptions" :is-saving="isSavingOptions" @save="save">
              <FormField v-slot="{ id }" label="A torrent that is partly in use can go when it gives back at least">
                <v-text-field :id="id" v-model.number="form.partlyUsedGigabytes" type="number" min="0" max="10000" step="any" suffix="GB" />
              </FormField>
              <p class="small soft">The files that your library uses stay. The rule of its tracker counts as well. When you make this smaller, automatic rules wait until you have looked at their list.</p>
            </OptionsForm>
          </template>
        </FeatureSettings>
      </template>
    </PageHeader>

    <FeatureOff v-if="!isOn('torrents')" feature="torrents" text="Turn it on to see what your library still uses of your torrents, and to let the rest go when their tracker allows it." />
    <EmptyState v-else-if="data && all.length === 0 && !hasClient" :icon="mdiServerNetworkOutline" title="No torrent client yet" text="Connect qBittorrent to see what your torrents are still used for.">
      <v-btn color="primary" size="large" to="/services/qbittorrent">Connect qBittorrent</v-btn>
    </EmptyState>
    <EmptyState v-else-if="data && all.length === 0" :icon="mdiServerNetworkOutline" title="No torrents yet" text="They show up here after the next sync.">
      <v-btn color="primary" size="large" :disabled="isChecking" @click="run(api.checkTorrents)">Check now</v-btn>
    </EmptyState>

    <template v-else>
      <MediaMissing v-if="data && !data.hasMedia" text="Without it the app can't see what your library uses, so no torrent can go." is-small class="mb-5" />
      <section class="panel mb-5 usage">
        <UsageBar v-model="use" :parts="parts" what="torrent" :is-loading="!data" />
      </section>

      <CheckNotice v-if="data?.hasMedia && data.problem" :problem="data.problem" effect="Until it is, no torrent is called unneeded." class="mb-5" />
      <div :key="`layout-${data !== null}`" class="cleanup-layout">
        <section class="panel trackers">
          <h2 class="panel-title">Rules per tracker</h2>
          <p class="small soft mb-3">Without a rule, the torrents of a tracker are never touched.</p>
          <template v-if="data">
            <div v-for="row in trackers" :key="row.tracker ?? ''" class="tracker" :class="{ chosen: tracker === row.tracker }">
              <button type="button" class="tracker-head" :aria-pressed="tracker === row.tracker" title="Show only these" @click="tracker = tracker === row.tracker ? undefined : row.tracker">
                <span class="truncate font-weight-bold" :title="row.tracker ?? undefined">{{ row.tracker ?? 'Without a tracker' }}</span>
                <span class="small soft num counts"><span>{{ plural(row.count, 'torrent') }}, {{ formatSize(row.sizeBytes) }}</span><span v-if="row.unneededBytes">{{ formatSize(row.unneededBytes) }} not needed</span></span>
              </button>
              <template v-if="row.rule">
                <div class="tracker-rule"><span>{{ describeRule(row.rule) }}</span><v-btn :icon="mdiPencilOutline" variant="text" size="x-small" :aria-label="`Change the rule for ${row.tracker}`" @click="Object.assign(editing, { isOpen: true, row })" /></div>
                <p v-if="row.rule.pausedBecause" class="small paused"><ModeBadge mode="Auto" is-paused /> {{ row.rule.pausedBecause }}</p>
                <ModeSwitch :mode="row.rule.pausedBecause ? 'Manual' : row.rule.mode" :disabled="isSaving" class="mt-2" @choose="chooseMode(row, $event)" />
                <v-btn v-if="row.ready.length > 0" variant="tonal" height="36" block class="mt-3" :prepend-icon="mdiTrashCanOutline" @click="askToRemove(row.ready)">Remove {{ plural(row.ready.length, 'torrent') }}, {{ formatSize(sum(row.ready, (torrent) => torrent.freesBytes)) }}</v-btn>
              </template>
              <v-btn v-else-if="row.tracker" variant="tonal" size="small" height="34" :prepend-icon="mdiPlus" class="mt-2" :aria-label="`Add a rule for ${row.tracker}`" @click="Object.assign(editing, { isOpen: true, row })">Add a rule</v-btn>
              <p v-else class="small soft mt-1">These always stay.</p>
            </div>
          </template>
          <template v-else><div v-for="i in Math.max(1, trackerCount.expected)" :key="i" class="tracker"><PlaceHolder height="78px" /></div></template>
        </section>

        <div class="cleanup-list">
          <div class="cleanup-toolbar">
            <v-text-field v-model="search" :prepend-inner-icon="mdiMagnify" placeholder="Search torrents" aria-label="Search torrents" clearable @click:clear="search = ''" />
            <v-btn :variant="onlyReady ? 'flat' : 'tonal'" :color="onlyReady ? 'primary' : undefined" :prepend-icon="mdiClockOutline" height="40" :aria-pressed="onlyReady" @click="onlyReady = !onlyReady">Can go now ({{ ready.length }})</v-btn>
            <span v-if="data" class="small soft num ml-auto">{{ plural(shown.length, 'torrent') }}, {{ formatSize(sum(shown, (torrent) => torrent.sizeBytes)) }}</span>
          </div>
          <section class="panel cleanup-panel">
            <v-data-table-virtual
              v-if="data"
              v-model="visibleSelection"
              v-model:sort-by="sortBy"
              :headers="headers"
              :items="shown"
              item-value="key"
              :item-height="72"
              fixed-header
              must-sort
              hover
              show-select
              select-strategy="all"
              class="cleanup-table torrent-table"
              :class="{ selecting: selectedTorrents.length > 0 }"
              :row-props="({ item }: { item: Torrent }) => ({ class: { going: going.has(keyOf(item)) } })"
              @click:row="(_: Event, row: { item: Torrent }) => open(row.item)"
            >
              <template #[`item.data-table-select`]="{ internalItem, isSelected, toggleSelect, index, item }">
                <div class="select" @click.stop="toggleSelect(internalItem, index, $event as MouseEvent)"><v-checkbox-btn :model-value="isSelected(internalItem)" density="compact" color="accent" :aria-label="`Select ${item.name}`" @click.stop="toggleSelect(internalItem, index, $event as MouseEvent)" /></div>
              </template>
              <template #[`item.name`]="{ item }">
                <button type="button" class="opener" @click.stop="open(item)"><span class="cell-name d-block" :title="item.name">{{ item.name }}</span><span class="why" :title="item.explanation">{{ item.explanation }}</span></button>
              </template>
              <template #[`item.use`]="{ item }"><span class="use"><span class="key" :style="{ background: groupOf(item.use).color }" />{{ useText[item.use] }}</span></template>
              <template #[`item.size`]="{ item }"><span class="num font-weight-medium">{{ formatSize(item.sizeBytes) }}</span></template>
              <template #[`item.frees`]="{ item }"><span class="num" :class="item.freesBytes ? 'font-weight-medium' : 'soft'">{{ item.freesBytes ? formatSize(item.freesBytes) : '–' }}</span></template>
              <template #[`item.tracker`]="{ item }"><span class="truncate d-block" :title="item.tracker ?? undefined">{{ item.tracker ?? '–' }}</span></template>
              <template #[`item.seeding`]="{ item }"><span class="num">{{ seeded(item) }}</span></template>
              <template #[`item.ratio`]="{ item }"><span class="num">{{ formatRatio(item.ratio) ?? '–' }}</span></template>
              <template #[`item.canGo`]="{ item }"><span :class="item.canGo ? 'now' : 'soft'">{{ going.has(keyOf(item)) ? 'Waiting' : canGoText(item) }}</span></template>
              <template #no-data><div class="py-12 soft">Nothing matches.</div></template>
            </v-data-table-virtual>
            <div v-else class="pa-5"><PlaceHolder v-for="i in 7" :key="i" height="40px" class="mb-6" /></div>
            <SelectionBar v-if="selectedTorrents.length > 0" :count="selectedTorrents.length" :bytes="sum(selectedTorrents, (torrent) => torrent.freesBytes)" bytes-text=" comes back" @clear="selected = []">
              <v-btn :prepend-icon="mdiTrashCanOutline" color="danger" height="38" @click="askToRemove(selectedTorrents)">Remove</v-btn>
            </SelectionBar>
          </section>
        </div>
      </div>
    </template>

    <DetailDrawer
      :model-value="opened !== null"
      :title="opened?.name ?? ''"
      :facts="opened ? [['Used for', useText[opened.use]], ['Size', formatSize(opened.sizeBytes)], ['Gives back', opened.freesBytes ? formatSize(opened.freesBytes) : 'Nothing'], ['Tracker', opened.tracker], ['Uploaded for', seeded(opened)], ['Ratio', formatRatio(opened.ratio)], ['Category', opened.category], ['Added', opened.addedAt && `${formatDate(opened.addedAt)}, ${formatAgo(opened.addedAt)}`]] : []"
      @update:model-value="(value) => !value && (opened = null)"
    >
      <p>{{ opened?.explanation }}</p>
      <div><v-btn :prepend-icon="mdiTrashCanOutline" color="danger" height="40" :disabled="opened !== null && going.has(keyOf(opened))" @click="askToRemove([opened!])">Remove this torrent</v-btn></div>
      <section>
        <h3>Files</h3>
        <FileList :files="files" :expected="opened?.fileCount ?? 1" />
      </section>
    </DetailDrawer>

    <TrackerRuleDialog v-model="editing.isOpen" :row="editing.row" />

    <ConfirmDialog v-model="removal.isOpen" :title="`Remove ${plural(removal.torrents.length, 'torrent')}?`" :items="toRows(removal.torrents)" :confirm-text="`Remove ${plural(removal.torrents.length, 'torrent')}`" :is-saving="isSaving" :warnings="[
      onlyCopies > 0 && `Something in ${removal.torrents.length === 1 ? 'this torrent' : `${onlyCopies} of these`} was never in your library as far as is known, so this may be the only copy.`,
      count(removal.torrents, 'Unknown') > 0 && `Of ${count(removal.torrents, 'Unknown')} it isn't known what uses the files. If your library uses them straight from the folder of the torrent, they are gone there as well.`,
      count(removal.torrents, 'WaitingForImport', 'Downloading') > 0 && `${count(removal.torrents, 'WaitingForImport', 'Downloading')} of these ${count(removal.torrents, 'WaitingForImport', 'Downloading') === 1 ? 'is' : 'are'} not finished or not imported yet.`,
      removal.torrents.some((torrent) => torrent.sharesFiles) && 'Files that another torrent has as well stay on the disk.',
    ]" @confirm="remove">
      <p>This gives back {{ formatSize(sum(removal.torrents, (torrent) => torrent.freesBytes)) }}. What your library uses stays where it is.</p>
    </ConfirmDialog>

    <ConfirmDialog v-model="isAskingAuto" :title="`Let the rule for ${asked} remove by itself?`" :items="toRows(autoList)" :confirm-text="autoList.length ? `Turn on, and remove these ${autoList.length}` : 'Turn on Auto'" :is-saving="isSaving" :is-blocked="isOld" :warnings="[oldList]" @confirm="turnOnAuto">
      <p>{{ autoList.length ? `It starts with ${plural(autoList.length, 'torrent')}, which gives back ${formatSize(sum(autoList, (torrent) => torrent.freesBytes))}.` : 'Nothing can go right now.' }} After every sync it removes what your library no longer uses and what the tracker lets go. {{ askedRow?.rule ? `${describeRule(askedRow.rule)}.` : '' }}</p>
      <template v-if="isOld" #actions><v-btn color="primary" height="42" class="mr-auto" :loading="isChecking" @click="run(api.checkTorrents)">Check now</v-btn></template>
    </ConfirmDialog>
  </div>
</template>

<style scoped>
/* As wide as it gets, so the button next to it stays where it is. */
.checked {
  text-align: end;
  width: 136px;
}

.tracker {
  border-top: 1px solid var(--line);
  padding: 14px 0;
}

.tracker:last-child {
  padding-bottom: 0;
}

.tracker-head {
  border-radius: 8px;
  display: flex;
  flex-direction: column;
  margin: -6px -8px 0;
  padding: 6px 8px;
  text-align: start;
  width: calc(100% + 16px);
}

.tracker-head:hover,
.tracker-head:focus-visible {
  background: var(--raised);
  outline: none;
}

.counts {
  display: flex;
  gap: 12px;
  justify-content: space-between;
}

.chosen .tracker-head {
  background: var(--chosen);
}

.tracker-rule {
  align-items: center;
  display: flex;
  font-size: 0.9375rem;
  gap: 10px;
  justify-content: space-between;
  margin-top: 8px;
}

.paused {
  color: var(--ink-soft);
}

.torrent-table :deep(table) {
  min-width: 1190px;
}

.use {
  align-items: center;
  display: flex;
  gap: 8px;
}

.key {
  border-radius: 3px;
  flex: none;
  height: 12px;
  width: 12px;
}

.now {
  color: var(--accent);
  font-weight: 600;
}

/* From here on the buttons are below the title. */
@media (max-width: 840px) {
  .checked {
    text-align: start;
  }
}
</style>
