<script setup lang="ts">
import { mdiClockOutline, mdiMagnify, mdiPencilOutline, mdiPlus, mdiRefresh, mdiServerNetworkOutline, mdiTrashCanOutline } from '@mdi/js'
import { computed, reactive, ref, shallowRef, useTemplateRef, watch } from 'vue'
import { api, type FileUse, type RemovalMode, type Torrent, type TorrentOptions } from '@/api'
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
import { rowHeight, rowsStyle, useColumns } from '@/columns'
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
import ScrollBars from '@/components/ScrollBars.vue'
import SelectionBar from '@/components/SelectionBar.vue'
import SidePanel from '@/components/SidePanel.vue'
import SortMenu from '@/components/SortMenu.vue'
import { formatAgo, formatAgoWithTime, formatDate, formatDays, formatRatio, formatSize, plural } from '@/format'
import '@/list.css'
import { features, isOn, jobs, notify, services, useRowCount } from '@/state'
import { useWidth } from '@/width'

/** What the library still uses of every torrent, and a rule per tracker for when the rest may go. */
const { data, reload } = usePageData('torrents', api.torrents)
const { isSaving, run } = useAction()
const trackerCount = useRowCount('trackers', 3)
const search = ref('')
const use = ref<string | null>(null)
const tracker = ref<string | null | undefined>(undefined)
const onlyReady = ref(false)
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

const going = computed(() => new Map(jobs.value.filter((job) => job.kind === 'RemoveTorrent').map((job) => [`${job.payload.connectionId} ${job.payload.hash}`, job.isRunning ? 'Removing' : 'Queued'])))
const isChecking = computed(() => isWaitingFor('CheckTorrents'))
const visibleSelection = computed({ get: () => shown.value.filter((torrent) => selected.value.includes(torrent.key)).map((torrent) => torrent.key), set: (value) => (selected.value = value) })
const selectedTorrents = computed(() => shown.value.filter((torrent) => selected.value.includes(torrent.key)))

const seeded = (torrent: Torrent) => (torrent.seedingSeconds < 48 * 3600 ? `${Math.round(torrent.seedingSeconds / 3600)} h` : formatDays(Math.round(torrent.seedingSeconds / 86_400)))
const canGoText = (torrent: Torrent) => (torrent.canGo ? 'Now' : torrent.canGoAt ? `In ${formatDays(Math.max(1, Math.ceil((Date.parse(torrent.canGoAt) - Date.now()) / 86_400_000)))}` : '–')

const list = useColumns<Torrent & { key: string }>('torrents', { key: 'frees', order: 'desc' }, useWidth(useTemplateRef<HTMLElement>('main')), () => [
  { key: 'name', title: 'Torrent', align: 'start', value: (t) => t.name.toLowerCase() },
  { key: 'frees', title: 'Frees up', width: 104, align: 'end', value: (t) => t.freesBytes },
  { key: 'use', title: 'Status', width: 164, align: 'start', value: (t) => useGroups.indexOf(groupOf(t.use)), text: (t) => useText[t.use] },
  { key: 'canGo', title: 'Removable', width: 108, align: 'start', value: (t) => (t.canGo ? 0 : t.canGoAt ? Date.parse(t.canGoAt) : Number.MAX_VALUE), text: (t) => (t.canGo ? 'Can be removed' : t.canGoAt ? `Can be removed ${canGoText(t).toLowerCase()}` : null) },
  { key: 'size', title: 'Size', width: 92, align: 'end', value: (t) => t.sizeBytes, text: (t) => formatSize(t.sizeBytes) },
  { key: 'tracker', title: 'Tracker', width: 164, align: 'start', value: (t) => t.tracker ?? '', text: (t) => t.tracker },
  { key: 'seeding', title: 'Seeded for', width: 116, align: 'end', value: (t) => t.seedingSeconds, text: (t) => `Seeded for ${seeded(t)}` },
  { key: 'ratio', title: 'Ratio', width: 80, align: 'end', value: (t) => t.ratio ?? -1, text: (t) => formatRatio(t.ratio) && `Ratio ${formatRatio(t.ratio)}` },
], () => shown.value, true)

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
const count = (...uses: Torrent['use'][]) => removal.torrents.filter((torrent) => uses.includes(torrent.use)).length
const unknown = computed(() => count('Unknown'))
const unfinished = computed(() => count('WaitingForImport', 'Downloading'))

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
  } else await run(() => api.saveTrackerRule({ ...row.rule!, tracker: row.tracker!, mode }), () => notify(`The rule for ${row.tracker} was set to Manual`))
}

async function turnOnAuto() {
  const { rule, tracker: name } = askedRow.value!
  await agree((confirmed) => run(() => api.saveTrackerRule({ ...rule!, tracker: name!, mode: 'Auto', confirmed }), () => notify(`The rule for ${name} was set to Auto`)))
}
</script>

<template>
  <div class="page" :class="{ 'list-page': isOn('torrents') && (!data || all.length > 0) }">
    <PageHeader title="Torrents" subtitle="See which torrents your library still uses, and remove the rest.">
      <template v-if="isOn('torrents')">
        <span class="small soft checked">{{ isChecking ? 'Checking' : data?.checkedAt ? `Checked ${formatAgoWithTime(data.checkedAt)}` : '' }}</span>
        <v-btn :prepend-icon="mdiRefresh" variant="tonal" height="40" width="132" :disabled="isChecking || !hasClient" @click="run(api.checkTorrents)">Check now</v-btn>
      </template>
      <template v-if="isOn('torrents')" #corner>
        <HistoryButton kind="Torrents" label="Removal history" />
        <FeatureSettings feature="torrents" off-text="When this is off, torrents are not checked and tracker rules do not run.">
          <template #default="{ save, isSaving: isSavingOptions }">
            <OptionsForm v-slot="{ form }" :options="features.torrents!.options as TorrentOptions" :is-saving="isSavingOptions" @save="save">
              <FormField v-slot="{ id }" label="Remove partly used torrents that free up at least">
                <v-text-field :id="id" v-model.number="form.partlyUsedGigabytes" type="number" min="0" max="10000" step="any" suffix="GB" />
              </FormField>
              <p class="small soft">Files in your library are kept, and the tracker rule still applies. Lowering this pauses automatic rules until you review their list.</p>
            </OptionsForm>
          </template>
        </FeatureSettings>
      </template>
    </PageHeader>

    <FeatureOff v-if="!isOn('torrents')" feature="torrents" text="Turn it on to see which torrents your library still uses, and to remove the rest once their tracker rule allows it." />
    <EmptyState v-else-if="data && all.length === 0 && !hasClient" :icon="mdiServerNetworkOutline" title="No torrent client connected" text="Connect qBittorrent to see which torrents your library still uses.">
      <v-btn color="primary" size="large" to="/services/qbittorrent">Connect qBittorrent</v-btn>
    </EmptyState>
    <EmptyState v-else-if="data && all.length === 0" :icon="mdiServerNetworkOutline" title="No torrents found" text="Torrents appear here after the next sync.">
      <v-btn color="primary" size="large" :disabled="isChecking" @click="run(api.checkTorrents)">Check now</v-btn>
    </EmptyState>

    <template v-else>
      <MediaMissing v-if="data && !data.hasMedia" text="DeveMediaManager needs it to see which torrents your library uses. Until then, no torrents are removed automatically." is-small class="mb-5" />
      <section class="panel mb-5 usage">
        <UsageBar v-model="use" :parts="parts" what="torrent" :is-loading="!data" />
      </section>

      <CheckNotice v-if="data?.hasMedia && data.problem" :problem="data.problem" effect="Until this is fixed, torrents that seem unused are listed as unknown and are not removed automatically." class="mb-5" />
      <div :key="`layout-${data !== null}`" class="list-layout">
        <SidePanel title="Tracker rules" text="Torrents are never removed automatically without a rule for their tracker." :summary="tracker !== undefined ? `Only ${tracker ?? 'without a tracker'}` : data ? `${plural(trackers.length, 'tracker')}, ${plural(data.rules.length, 'rule')}` : ''">
          <template v-if="data">
            <div v-for="row in trackers" :key="row.tracker ?? ''" class="tracker" :class="{ chosen: tracker === row.tracker }">
              <button type="button" class="tracker-head" :aria-pressed="tracker === row.tracker" title="Show only this tracker" @click="tracker = tracker === row.tracker ? undefined : row.tracker">
                <span class="truncate font-weight-bold" :title="row.tracker ?? undefined">{{ row.tracker ?? 'No tracker' }}</span>
                <span class="small soft num counts"><span>{{ plural(row.count, 'torrent') }}, {{ formatSize(row.sizeBytes) }}</span><span v-if="row.unneededBytes">{{ formatSize(row.unneededBytes) }} unused</span></span>
              </button>
              <template v-if="row.rule">
                <div class="tracker-rule"><span>{{ describeRule(row.rule) }}</span><v-btn :icon="mdiPencilOutline" variant="text" size="x-small" :aria-label="`Edit the rule for ${row.tracker}`" @click="Object.assign(editing, { isOpen: true, row })" /></div>
                <p v-if="row.rule.pausedBecause" class="small paused"><ModeBadge mode="Auto" is-paused /> {{ row.rule.pausedBecause }}</p>
                <ModeSwitch :mode="row.rule.pausedBecause ? 'Manual' : row.rule.mode" :disabled="isSaving" class="mt-2" @choose="chooseMode(row, $event)" />
                <v-btn v-if="row.ready.length > 0" variant="tonal" height="36" block class="mt-3" :prepend-icon="mdiTrashCanOutline" @click="askToRemove(row.ready)">Remove {{ plural(row.ready.length, 'torrent') }}, {{ formatSize(sum(row.ready, (torrent) => torrent.freesBytes)) }}</v-btn>
              </template>
              <v-btn v-else-if="row.tracker" variant="tonal" size="small" height="34" :prepend-icon="mdiPlus" class="mt-2" :aria-label="`Add a rule for ${row.tracker}`" @click="Object.assign(editing, { isOpen: true, row })">Add rule</v-btn>
              <p v-else class="small soft mt-1">Never removed automatically.</p>
            </div>
          </template>
          <template v-else><div v-for="i in Math.max(1, trackerCount.expected)" :key="i" class="tracker"><PlaceHolder height="78px" /></div></template>
        </SidePanel>

        <div ref="main" class="list-main">
          <div class="list-toolbar">
            <v-text-field v-model="search" :prepend-inner-icon="mdiMagnify" placeholder="Search" aria-label="Search torrents" clearable @click:clear="search = ''" />
            <v-btn :variant="onlyReady ? 'flat' : 'tonal'" :color="onlyReady ? 'primary' : undefined" :prepend-icon="mdiClockOutline" height="40" :aria-pressed="onlyReady" @click="onlyReady = !onlyReady">Can be removed ({{ ready.length }})</v-btn>
            <SortMenu v-if="list.hasHidden.value" v-model="list.sortBy.value" :columns="list.all.value" />
            <span class="small soft num count"><template v-if="data">{{ plural(shown.length, 'torrent') }}, {{ formatSize(sum(shown, (torrent) => torrent.sizeBytes)) }}</template><PlaceHolder v-else :width="130" /></span>
          </div>
          <section class="panel list-panel" :style="data ? rowsStyle(shown.length, selectedTorrents.length > 0, list.hasHidden.value) : undefined">
            <template v-if="data">
              <v-data-table-virtual
                v-model="visibleSelection"
                v-model:sort-by="list.sortBy.value"
                :headers="list.headers.value"
                :custom-key-sort="list.keepOrder.value"
                :items="list.sorted.value"
                item-value="key"
                :item-height="rowHeight(list.hasHidden.value)"
                fixed-header
                must-sort
                hover
                show-select
                select-strategy="all"
                class="list-table can-select can-open torrent-table"
                :class="{ selecting: selectedTorrents.length > 0, tall: list.hasHidden.value }"
                :row-props="({ item }: { item: Torrent }) => ({ class: { going: going.has(keyOf(item)) } })"
                @click:row="(_: Event, row: { item: Torrent }) => open(row.item)"
              >
                <template #[`item.data-table-select`]="{ internalItem, isSelected, toggleSelect, index, item }">
                  <div class="select" @click.stop="toggleSelect(internalItem, index, $event as MouseEvent)"><v-checkbox-btn :model-value="isSelected(internalItem)" density="compact" color="accent" :aria-label="`Select ${item.name}`" @click.stop="toggleSelect(internalItem, index, $event as MouseEvent)" /></div>
                </template>
                <template #[`item.name`]="{ item }">
                  <button type="button" class="opener" @click.stop="open(item)"><span class="cell-name d-block" :title="item.name">{{ item.name }}</span><span v-if="list.describe(item)" class="below"><span v-if="list.isHidden('use')" class="key" :style="{ background: groupOf(item.use).color }" />{{ list.describe(item) }}</span><span class="below" :title="item.explanation">{{ item.explanation }}</span></button>
                </template>
                <template #[`item.use`]="{ item }"><span class="use"><span class="key" :style="{ background: groupOf(item.use).color }" />{{ useText[item.use] }}</span></template>
                <template #[`item.size`]="{ item }"><span class="num font-weight-medium">{{ formatSize(item.sizeBytes) }}</span></template>
                <template #[`item.frees`]="{ item }"><span class="num" :class="item.freesBytes ? 'font-weight-medium' : 'soft'">{{ item.freesBytes ? formatSize(item.freesBytes) : '–' }}</span></template>
                <template #[`item.tracker`]="{ item }"><span class="truncate d-block" :title="item.tracker ?? undefined">{{ item.tracker ?? '–' }}</span></template>
                <template #[`item.seeding`]="{ item }"><span class="num">{{ seeded(item) }}</span></template>
                <template #[`item.ratio`]="{ item }"><span class="num">{{ formatRatio(item.ratio) ?? '–' }}</span></template>
                <template #[`item.canGo`]="{ item }"><span :class="item.canGo ? 'now' : 'soft'">{{ going.get(keyOf(item)) ?? canGoText(item) }}</span></template>
                <template #no-data><div class="py-12 soft">No torrents match these filters.</div></template>
              </v-data-table-virtual>
              <ScrollBars />
            </template>
            <div v-else class="pa-5"><PlaceHolder v-for="i in 7" :key="i" height="40px" class="mb-6" /></div>
            <SelectionBar v-if="selectedTorrents.length > 0" :count="selectedTorrents.length" :bytes="sum(selectedTorrents, (torrent) => torrent.freesBytes)" bytes-text=" will be freed" @clear="selected = []">
              <v-btn :prepend-icon="mdiTrashCanOutline" color="danger" height="38" @click="askToRemove(selectedTorrents)">Remove</v-btn>
            </SelectionBar>
          </section>
        </div>
      </div>
    </template>

    <DetailDrawer
      :model-value="opened !== null"
      :title="opened?.name ?? ''"
      :facts="opened ? [['Status', useText[opened.use]], ['Size', formatSize(opened.sizeBytes)], ['Frees up', opened.freesBytes ? formatSize(opened.freesBytes) : 'Nothing'], ['Tracker', opened.tracker], ['Seeded for', seeded(opened)], ['Ratio', formatRatio(opened.ratio)], ['Category', opened.category], ['Added', opened.addedAt && `${formatDate(opened.addedAt)}, ${formatAgo(opened.addedAt)}`]] : []"
      @update:model-value="(value) => !value && (opened = null)"
    >
      <p>{{ opened?.explanation }}</p>
      <div><v-btn :prepend-icon="mdiTrashCanOutline" color="danger" height="40" :disabled="opened !== null && going.has(keyOf(opened))" @click="askToRemove([opened!])">Remove torrent</v-btn></div>
      <section>
        <h3>Files</h3>
        <FileList :files="files" :expected="opened?.fileCount ?? 1" />
      </section>
    </DetailDrawer>

    <TrackerRuleDialog v-model="editing.isOpen" :row="editing.row" />

    <ConfirmDialog v-model="removal.isOpen" :title="`Remove ${plural(removal.torrents.length, 'torrent')}?`" :items="toRows(removal.torrents)" :confirm-text="`Remove ${plural(removal.torrents.length, 'torrent')}`" :is-saving="isSaving" :warnings="[
      onlyCopies > 0 && (removal.torrents.length === 1 ? 'This torrent was never fully imported, so it may be your only copy.' : `${onlyCopies} of these torrents ${onlyCopies === 1 ? 'was' : 'were'} never fully imported, so they may be your only copies.`),
      unknown > 0 && `Unable to tell whether ${removal.torrents.length === 1 ? 'this torrent is' : `${unknown} of these torrents ${unknown === 1 ? 'is' : 'are'}`} still in use. If your library uses the files directly from the torrent's folder, they will be deleted from your library too.`,
      unfinished > 0 && `${removal.torrents.length === 1 ? 'This torrent is' : `${unfinished} of these torrents ${unfinished === 1 ? 'is' : 'are'}`} still downloading or waiting to be imported.`,
      removal.torrents.some((torrent) => torrent.sharesFiles) && 'Files that another torrent also uses are not deleted.',
    ]" @confirm="remove">
      <p>qBittorrent removes the {{ removal.torrents.length === 1 ? 'torrent and deletes its' : 'torrents one by one and deletes their' }} files, which frees up {{ formatSize(sum(removal.torrents, (torrent) => torrent.freesBytes)) }}. Hardlinked files in your library are kept.</p>
    </ConfirmDialog>

    <ConfirmDialog v-model="isAskingAuto" :title="`Turn on Auto for ${asked}?`" :items="toRows(autoList)" :confirm-text="autoList.length ? `Turn on and remove ${autoList.length}` : 'Turn on Auto'" :is-saving="isSaving" :is-blocked="isOld" :warnings="[oldList]" @confirm="turnOnAuto">
      <p>{{ autoList.length ? `This removes ${plural(autoList.length, 'torrent')} now and frees up ${formatSize(sum(autoList, (torrent) => torrent.freesBytes))}.` : 'No torrents can be removed right now.' }} After every sync, torrents that your library no longer uses are removed automatically{{ askedRow?.rule && askedRow.rule.minimumDays > 0 ? ` ${describeRule(askedRow.rule).replace('Remove ', '')}` : '' }}.</p>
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

.below .key {
  display: inline-block;
  height: 10px;
  margin-right: 6px;
  width: 10px;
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
