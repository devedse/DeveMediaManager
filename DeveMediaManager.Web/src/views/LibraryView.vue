<script setup lang="ts">
import { mdiChartTimelineVariant, mdiFilterVariant, mdiServerNetworkOutline, mdiShieldCheckOutline, mdiTable, mdiTrashCanOutline } from '@mdi/js'
import { computed, reactive, ref, shallowRef, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { useDisplay } from 'vuetify'
import type { Kind, LibraryItem, RemovalMode, TitleRule } from '@/api'
import ConfirmDialog from '@/components/ConfirmDialog.vue'
import EmptyState from '@/components/EmptyState.vue'
import FeatureOff from '@/components/FeatureOff.vue'
import FeatureSettings from '@/components/FeatureSettings.vue'
import FormField from '@/components/FormField.vue'
import HistoryButton from '@/components/HistoryButton.vue'
import PageHeader from '@/components/PageHeader.vue'
import PlaceHolder from '@/components/PlaceHolder.vue'
import ScrollBars from '@/components/ScrollBars.vue'
import SelectionBar from '@/components/SelectionBar.vue'
import SyncStatus from '@/components/SyncStatus.vue'
import { formatNumber, formatSize, plural } from '@/format'
import ColumnPicker from '@/library/ColumnPicker.vue'
import { defaultColumns } from '@/library/columns'
import ExcludedList from '@/library/ExcludedList.vue'
import FilterPanel from '@/library/FilterPanel.vue'
import { applyFilters, countActive, describeUncertain, findUncertain, libraryOf, prepare, readFilters, sameFilters, type Filters } from '@/library/filters'
import { describeHistory } from '@/library/history'
import LibraryPicker from '@/library/LibraryPicker.vue'
import LibraryTable from '@/library/LibraryTable.vue'
import NewRuleDialog from '@/library/NewRuleDialog.vue'
import RuleBar from '@/library/RuleBar.vue'
import { EVERY_RULE, readKept } from '@/library/rules'
import RuleTabs from '@/library/RuleTabs.vue'
import { featureOf, useLibrary } from '@/library/store'
import TitleDrawer from '@/library/TitleDrawer.vue'
import { useCleanup } from '@/library/useCleanup'
import ViewingPanel from '@/library/ViewingPanel.vue'
import { features, isOn, sync, usePreference, useRowCount } from '@/state'

const props = defineProps<{ kind: Kind }>()

const { lgAndUp } = useDisplay()
const route = useRoute()
const router = useRouter()
const feature = featureOf(props.kind)
const { name } = features[feature]!
const titlesName = name.toLowerCase()
const now = new Date()

const store = useLibrary(props.kind)
const { library, year, rules, kept, drafts } = store
const columns = usePreference<string[]>(`columns.${feature}`, defaultColumns(props.kind))
const view = usePreference<'table' | 'viewing'>(`view.${feature}`, 'table')
const opened = shallowRef<LibraryItem | null>(null)
const areFiltersOpen = ref(false)

// The tab is in the address, so it survives a reload and the back button.
const asked = computed(() => (route.query.tab === 'excluded' ? 'excluded' : route.query.rule ? Number(route.query.rule) : 'all'))
const rule = computed(() => rules.value.find((entry) => entry.id === asked.value) ?? null)
const tab = computed(() => (asked.value === 'excluded' ? 'excluded' : (rule.value?.id ?? 'all')))

const stored = usePreference<unknown>(`filters.${feature}`, null)
const savedFilters = (entry: TitleRule) => readFilters(entry.filters, props.kind)
const filtersOf = (entry: TitleRule) => drafts[entry.id] ?? savedFilters(entry)
const isChanged = (entry: TitleRule) => entry.id in drafts
const filters = computed<Filters>({
  get: () => (rule.value ? filtersOf(rule.value) : readFilters(stored.value, props.kind)),
  set: (value) => {
    if (!rule.value) stored.value = value
    else if (sameFilters(value, savedFilters(rule.value))) delete drafts[rule.value.id]
    else drafts[rule.value.id] = value
  },
})

const { titles, toRow, going, removal, askToRemove, remove, busyKept, exclude, include, isSavingRule, saveRule, deleteRule, auto, preview, previewItems, askForAuto, agreeToAuto } = useCleanup(props.kind, store, filtersOf)

const all = computed(() => library.value?.items ?? [])
const marks = computed(() => readKept(kept.value))
const isKept = (item: LibraryItem) => marks.value.isKept(item)
/** What is excluded from a rule is not in its tab, so the tab shows exactly what the rule removes. */
const items = computed(() => (rule.value ? all.value.filter((item) => !marks.value.isKeptFrom(item, rule.value!.id)) : all.value))
/** Part of the filters, but not of a rule: those always skip what is excluded. */
const hidesExcluded = usePreference<boolean>(`hide-excluded.${feature}`, false)
const shownItems = computed(() => (!rule.value && hidesExcluded.value ? items.value.filter((item) => !isKept(item)) : items.value))
const totalSize = computed(() => items.value.reduce((sum, item) => sum + item.sizeBytes, 0))
const prepared = computed(() => prepare(props.kind, shownItems.value, now))
const result = computed(() => applyFilters(prepared.value, filters.value))
const activeFilters = computed(() => countActive(filters.value) + Number(!rule.value && hidesExcluded.value))
const excludedHere = computed(() => (rule.value ? applyFilters(prepare(props.kind, all.value.filter((item) => marks.value.isKeptFrom(item, rule.value!.id)), now), filters.value).items.length : 0))
const uncertainHere = computed(() => (rule.value ? describeUncertain(findUncertain(result.value.items, filters.value, library.value?.historyStartsAt ?? null, now), props.kind, result.value.items.length) : []))
const plays = computed(() => {
  if (activeFilters.value === 0 && !rule.value) return year.value ?? []
  const ids = new Set(result.value.items.map((item) => item.id))
  return year.value?.filter((play) => play.itemId !== null && ids.has(play.itemId)) ?? []
})

const libraryCount = useRowCount(`libraries.${feature}`, 2)
watch(all, (list) => library.value && libraryCount.remember(new Set(list.map(libraryOf)).size), { immediate: true })

const libraryChoice = computed({
  get: () => filters.value.choices.library,
  set: (value) => {
    const choices = { ...filters.value.choices }
    if (value) choices.library = value
    else delete choices.library
    filters.value = { ...filters.value, choices }
  },
})

// Only what is on the screen counts as selected, so nothing goes that you can't see.
const selected = ref<number[]>([])
const selectedItems = computed(() => {
  const ids = new Set(selected.value)
  return result.value.items.filter((item) => ids.has(item.id))
})
const visibleSelection = computed({ get: () => selectedItems.value.map((item) => item.id), set: (value) => (selected.value = value) })
watch(tab, () => (selected.value = []))

const removalRows = computed(() =>
  removal.items.map((item) => {
    const chosen = item.seasons.filter((season) => removal.seasons.includes(season.number))
    return chosen.length === 0 ? toRow(item) : { ...toRow(item), note: chosen.map((season) => (season.number === 0 ? 'Specials' : `Season ${season.number}`)).join(', '), bytes: chosen.reduce((sum, season) => sum + season.sizeBytes, 0) }
  }),
)
const removalSize = computed(() => removalRows.value.reduce((sum, row) => sum + row.bytes, 0))
const removalWhat = computed(() => (removal.seasons.length > 0 ? plural(removal.seasons.length, 'season') : titles(removal.items.length)))
const recentlyWatched = computed(() => removal.items.filter((item) => item.lastWatchedAt && now.getTime() - Date.parse(item.lastWatchedAt) < 30 * 86_400_000).length)

const previewRows = computed(() => (preview.value ? previewItems.value.map(toRow) : null))
const uncertainInPreview = computed(() => describeUncertain(all.value.filter((item) => preview.value?.uncertainIds.includes(item.id)), props.kind))
const canFixAge = computed(() => preview.value?.mistake != null && auto.filters !== null && countActive(auto.filters) > 0 && (auto.filters.ranges.age?.[0] ?? 0) < 1)

const naming = reactive({ isOpen: false, name: '' })
const isAdding = ref(false)

async function addRule(newName: string, newFilters: Filters) {
  const saved = await saveRule(null, { name: newName, filters: newFilters, mode: 'Manual' }, 'Rule added. It is set to Manual, so nothing is removed automatically')
  if (!saved) return
  isAdding.value = false
  await router.push({ query: { rule: String(saved.id) } })
}

async function chooseMode(mode: RemovalMode) {
  const current = rule.value!
  if (mode === 'Auto') await askForAuto(current)
  else await saveRule(current.id, { name: current.name, filters: savedFilters(current), mode }, `${current.name} was set to Manual`)
}

/** New filters for an automatic rule can find other titles, so those are shown first as well. */
async function saveFilters() {
  const current = rule.value!
  if (current.mode === 'Auto') await askForAuto(current)
  else await saveRule(current.id, { name: current.name, filters: filters.value, mode: 'Manual' }, 'Filters saved')
}

async function rename() {
  const current = rule.value!
  const newName = naming.name.trim()
  const draft = drafts[current.id]
  const saved = await saveRule(current.id, { name: newName, filters: current.filters as Filters, mode: current.mode }, `Rule renamed to ${newName}`)
  if (!saved) return
  if (draft) drafts[current.id] = draft
  naming.isOpen = false
}

async function dropRule() {
  if (await deleteRule(rule.value!)) await router.push({ query: {} })
}

const entriesOf = (item: LibraryItem) => kept.value.filter((entry) => entry.itemIds.includes(item.id) && entry.ruleId === EVERY_RULE)

function closeAfterRemoval() {
  selected.value = []
  opened.value = null
}

// After a sync the same title is a new object.
watch(all, (list) => opened.value && (opened.value = list.find((item) => item.id === opened.value!.id) ?? null))
</script>

<template>
  <div class="page" :class="{ full: isOn(feature) }">
    <PageHeader :title="name" :subtitle="`Your ${titlesName} with their size, requests and watch history.`">
      <template v-if="isOn(feature)">
        <SyncStatus />
      </template>
      <template v-if="isOn(feature)" #corner>
        <HistoryButton kind="Titles" label="Removal history" />
        <FeatureSettings :feature="feature" :off-text="`When this is off, ${titlesName} are not synced and their rules do not run. Stored data is kept, and no files are deleted.`" />
      </template>
    </PageHeader>

    <FeatureOff v-if="!isOn(feature)" :feature="feature" :text="`Turn it on to see how much space your ${titlesName} take up, who requested them and who watched them.`" />
    <EmptyState v-else-if="library && all.length === 0" :icon="mdiServerNetworkOutline" :title="sync.busy ? 'Syncing' : `No ${titlesName} yet`" :text="sync.busy ? 'Your library appears here in a moment.' : `Connect ${kind === 'Movie' ? 'Radarr' : 'Sonarr'} or Plex to see your ${titlesName} here.`">
      <v-progress-circular v-if="sync.busy" indeterminate color="accent" />
      <v-btn v-else color="primary" size="large" to="/services">Go to Services</v-btn>
    </EmptyState>

    <template v-else>
      <div class="above">
        <RuleTabs :rules="library && rules" :current="library ? tab : asked" :changed="isChanged" :all-text="`All ${titlesName}`" :excluded="new Set(kept.map((entry) => entry.itemIds[0] ?? entry.title)).size" @add="isAdding = true" />
        <template v-if="library && tab !== 'excluded'">
          <RuleBar
            v-if="rule"
            :rule="rule"
            :count="result.items.length"
            :uncertain="uncertainHere"
            :excluded="excludedHere"
            :is-changed="isChanged(rule)"
            :is-saving="isSavingRule"
            :titles="titlesName"
            @mode="chooseMode"
            @save="saveFilters"
            @undo="delete drafts[rule.id]"
            @rename="Object.assign(naming, { isOpen: true, name: rule.name })"
            @delete="dropRule"
            @remove-all="askToRemove(result.items, isKept)"
          />
          <LibraryPicker v-model="libraryChoice" :items="items" />
        </template>
        <template v-else-if="!library && asked !== 'excluded'">
          <PlaceHolder v-if="asked !== 'all'" height="72px" />
          <div v-if="libraryCount.expected > 1" class="libraries-loading"><PlaceHolder :width="300" height="36px" /></div>
        </template>
      </div>

      <ExcludedList v-if="library && tab === 'excluded'" :kept="kept" :rules="rules" :items="all" :busy="busyKept" @undo="include([$event])" @open="opened = $event" />
      <div v-else :key="`layout-${library !== null}`" class="layout">
        <aside v-if="lgAndUp" class="panel side">
          <div class="side-body">
            <FilterPanel v-if="library" :key="tab" v-model="filters" v-model:hide-excluded="hidesExcluded" :can-hide-excluded="!rule" :prepared="prepared" :histograms="result.histograms" />
            <div v-else class="side-loading">
              <PlaceHolder :width="70" height="28px" />
              <PlaceHolder height="40px" />
              <PlaceHolder v-if="asked === 'all'" :width="170" height="20px" />
              <PlaceHolder v-for="i in 4" :key="i" height="84px" />
              <PlaceHolder v-for="i in 4" :key="i" height="66px" />
            </div>
          </div>
          <ScrollBars />
        </aside>
        <div class="content">
          <div class="toolbar">
            <div class="summary">
              <div class="total">
                <template v-if="library">{{ formatSize(result.sizeBytes) }} <span v-if="activeFilters" class="soft">of {{ formatSize(totalSize) }}</span></template>
                <PlaceHolder v-else :width="130" />
              </div>
              <div class="small soft num">
                <template v-if="library">{{ activeFilters ? `${formatNumber(result.items.length)} of ${formatNumber(items.length)}` : formatNumber(items.length) }} {{ titlesName }}</template>
                <PlaceHolder v-else :width="90" />
              </div>
              <div class="share" aria-hidden="true"><span :style="{ width: library ? `${(result.sizeBytes / Math.max(1, totalSize)) * 100}%` : 0 }" /></div>
            </div>
            <v-btn v-if="!lgAndUp" :prepend-icon="mdiFilterVariant" variant="tonal" height="40" :disabled="!library" @click="areFiltersOpen = !areFiltersOpen">Filters{{ activeFilters ? ` (${activeFilters})` : '' }}</v-btn>
            <ColumnPicker v-model="columns" :kind="kind" :disabled="!library || view !== 'table'" />
            <v-btn-toggle v-model="view" mandatory variant="tonal" rounded="lg" class="view-toggle" aria-label="View">
              <v-btn value="table" :prepend-icon="mdiTable">Titles</v-btn>
              <v-btn value="viewing" :prepend-icon="mdiChartTimelineVariant">Last year</v-btn>
            </v-btn-toggle>
          </div>
          <section v-if="!lgAndUp && areFiltersOpen && library" class="panel"><FilterPanel :key="tab" v-model="filters" v-model:hide-excluded="hidesExcluded" :can-hide-excluded="!rule" :prepared="prepared" :histograms="result.histograms" /></section>
          <section v-if="view === 'table'" class="panel table-panel">
            <LibraryTable v-if="library" v-model:selected="visibleSelection" class="fill" :kind="kind" :items="result.items" :columns="columns" :history="describeHistory(library)" :is-kept="isKept" :going="going" @open="opened = $event" />
            <div v-else class="fill">
              <div class="row-loading head-loading"><PlaceHolder width="100%" /></div>
              <div v-for="i in 9" :key="i" class="row-loading"><PlaceHolder :width="44" :height="66" /><span><PlaceHolder :width="160" /><br /><PlaceHolder :width="50" /></span></div>
            </div>
            <SelectionBar v-if="selectedItems.length > 0" :count="selectedItems.length" :bytes="selectedItems.reduce((sum, item) => sum + item.sizeBytes, 0)" @clear="selected = []">
              <v-btn v-if="!rule" :prepend-icon="mdiShieldCheckOutline" variant="tonal" height="38" title="Rules skip excluded titles, and they can't be removed manually" @click="exclude(selectedItems).then(() => (selected = []))">Exclude</v-btn>
              <v-menu v-else location="top start">
                <template #activator="{ props: activator }"><v-btn v-bind="activator" :prepend-icon="mdiShieldCheckOutline" variant="tonal" height="38">Exclude</v-btn></template>
                <v-list rounded="lg">
                  <v-list-item title="From this rule only" subtitle="Other rules can still match them." @click="exclude(selectedItems, rule.id).then(() => (selected = []))" />
                  <v-list-item title="From all rules" subtitle="They can't be removed manually either." @click="exclude(selectedItems).then(() => (selected = []))" />
                </v-list>
              </v-menu>
              <v-btn :prepend-icon="mdiTrashCanOutline" color="danger" height="38" @click="askToRemove(selectedItems, isKept)">Remove</v-btn>
            </SelectionBar>
          </section>
          <div v-else class="viewing-box">
            <div class="viewing">
              <ViewingPanel v-if="library && year" :plays="plays" :now="now" :history="describeHistory(library)" @open="(id) => (opened = all.find((item) => item.id === id) ?? null)" />
              <section v-else class="panel"><PlaceHolder height="280px" /></section>
            </div>
            <ScrollBars />
          </div>
        </div>
      </div>
    </template>

    <TitleDrawer v-model="opened" :kind="kind" :minimum-percent="library?.minimumPercent ?? 0" :is-kept="isKept" :going="going" @remove="(item, seasons) => askToRemove([item], isKept, seasons)" @exclude="exclude([$event])" @include="include(entriesOf($event))" />

    <ConfirmDialog v-model="removal.isOpen" :title="`Remove ${removalWhat}?`" :items="removalRows" :confirm-text="`Remove ${removalWhat}, ${formatSize(removalSize)}`" :is-saving="removal.isSaving" :warnings="[
      removal.excluded > 0 && `${plural(removal.excluded, 'selected title')} ${removal.excluded === 1 ? 'is' : 'are'} excluded and will be skipped.`,
      recentlyWatched > 0 && `${removal.items.length === 1 ? 'This was' : `${recentlyWatched} of these ${recentlyWatched === 1 ? 'was' : 'were'}`} watched in the last 30 days.`,
      ...describeUncertain(removal.items.filter((item) => item.doubt), kind, removal.items.length),
    ]" @confirm="remove(closeAfterRemoval)">
      <p>This deletes the files. <template v-if="removal.seasons.length > 0">Sonarr stops monitoring {{ removal.seasons.length === 1 ? 'this season, so it isn\'t' : 'these seasons, so they aren\'t' }} downloaded again.</template><template v-else>{{ removal.items.length === 1 ? 'It is' : 'They are' }} also removed from {{ kind === 'Movie' ? 'Radarr' : 'Sonarr' }} and added to its import list exclusions. {{ removal.items.length === 1 ? 'It' : 'They' }} can still be requested again.</template></p>
    </ConfirmDialog>

    <ConfirmDialog v-model="auto.isOpen" :title="`Turn on Auto for ${auto.rule?.name}?`" :items="previewRows" :confirm-text="preview?.ids.length && !preview.problem ? `Turn on and remove ${formatNumber(preview.ids.length)}` : 'Turn on Auto'" :is-saving="isSavingRule" :is-blocked="!!preview?.mistake" :warnings="preview ? [
      preview.mistake,
      preview.problem && `Nothing is removed until this is fixed: ${preview.problem}`,
      ...uncertainInPreview,
      uncertainInPreview.length > 0 && 'These are not removed automatically. You can still remove them manually.',
    ] : []" @confirm="agreeToAuto">
      <p v-if="!preview">Checking which titles match…</p>
      <p v-else-if="preview.ids.length === 0">No titles match right now. The rule runs after every sync and removes the titles that match.</p>
      <p v-else>This removes {{ titles(preview.ids.length) }} ({{ formatSize(preview.sizeBytes) }}) now. After that, the rule runs after every sync. Everything it removes is listed on the Activity page, with the reason.</p>
      <p v-if="preview && preview.kept > 0" class="soft mt-2">{{ titles(preview.kept) }} that also {{ preview.kept === 1 ? 'matches is' : 'match are' }} excluded and will be skipped.</p>
      <template #actions><v-btn v-if="canFixAge" color="primary" height="42" class="mr-auto" @click="askForAuto(auto.rule!, { ...auto.filters!, ranges: { ...auto.filters!.ranges, age: [30, auto.filters!.ranges.age?.[1] ?? null] } })">Only titles added over a month ago</v-btn></template>
    </ConfirmDialog>

    <NewRuleDialog v-model="isAdding" :kind="kind" :filters="filters" :is-saving="isSavingRule" @save="addRule" />
    <v-dialog v-model="naming.isOpen" max-width="440">
      <v-card aria-label="Rename rule" class="pa-6">
        <form @submit.prevent="rename">
          <FormField v-slot="{ id }" label="Rule name"><v-text-field :id="id" v-model="naming.name" maxlength="60" autocomplete="off" autofocus /></FormField>
          <div class="d-flex justify-end ga-3 mt-5"><v-btn variant="tonal" height="42" @click="naming.isOpen = false">Cancel</v-btn><v-btn type="submit" color="primary" height="42" :loading="isSavingRule" :disabled="!naming.name.trim()">Rename</v-btn></div>
        </form>
      </v-card>
    </v-dialog>
  </div>
</template>

<style scoped>
.page {
  max-width: 2400px;
}

.above {
  display: flex;
  flex: none;
  flex-direction: column;
  gap: 14px;
  margin: -8px 0 18px;
  min-width: 0;
}

.libraries-loading {
  height: 36px;
}

.layout {
  display: grid;
  gap: 22px;
}

.content {
  display: flex;
  flex-direction: column;
  gap: 16px;
  min-width: 0;
}

.toolbar {
  align-items: end;
  display: flex;
  flex-wrap: wrap;
  gap: 12px;
}

.summary {
  flex: 1 1 200px;
}

.total {
  font-size: 1.875rem;
  font-weight: 700;
  letter-spacing: -0.02em;
  line-height: 1.2;
}

.total .soft {
  font-size: 1.0625rem;
  font-weight: 400;
  letter-spacing: 0;
}

.share {
  background: var(--mark-track);
  border-radius: 3px;
  height: 6px;
  margin-top: 8px;
  max-width: 380px;
  overflow: hidden;
}

.share span {
  background: var(--mark);
  border-radius: 3px;
  display: block;
  height: 100%;
  transition: width 0.25s ease;
}

.view-toggle {
  height: 40px !important;
}

.table-panel {
  height: calc(100dvh - 140px);
  overflow: hidden;
  padding: 0;
  position: relative;
}

.table-panel > .fill {
  height: 100%;
}

.side-loading {
  display: grid;
  gap: 18px;
}

.row-loading {
  align-items: center;
  border-bottom: 1px solid var(--line);
  display: flex;
  gap: 14px;
  height: 84px;
  padding: 0 16px;
}

.head-loading {
  height: 56px;
}

/* On a large screen the page is as high as the window, and the filters and the titles each scroll by themselves. */
@media (min-width: 1145px) {
  .full {
    display: flex;
    flex-direction: column;
    height: 100dvh;
    min-height: 720px;
    padding-bottom: 24px;
  }

  .full .layout {
    flex: 1 1 0;
    grid-template-columns: 288px minmax(0, 1fr);
    min-height: 0;
  }

  .side {
    overflow: hidden;
    padding: 0;
    position: relative;
  }

  .side-body {
    height: 100%;
    overflow-y: auto;
    padding: 20px 22px;
  }

  .content {
    min-height: 0;
  }

  .table-panel {
    flex: 1 1 0;
    height: auto;
    min-height: 0;
  }

  .viewing-box {
    flex: 1 1 0;
    margin-right: -16px;
    min-height: 0;
    position: relative;
  }

  .viewing {
    height: 100%;
    overflow-y: auto;
    padding-right: 16px;
  }
}
</style>
