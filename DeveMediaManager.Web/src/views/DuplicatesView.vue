<script setup lang="ts">
import { mdiCheckCircleOutline, mdiContentDuplicate, mdiLinkVariant, mdiMagnify, mdiRefresh } from '@mdi/js'
import { computed, reactive, ref } from 'vue'
import { api, type DuplicateOptions, type DuplicateSet, type RemovalMode } from '@/api'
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
import PlaceHolder from '@/components/PlaceHolder.vue'
import ScrollBars from '@/components/ScrollBars.vue'
import SelectionBar from '@/components/SelectionBar.vue'
import { formatAgoWithTime, formatSize, plural } from '@/format'
import '@/list.css'
import { features, isOn, jobs, notify, saveFeature } from '@/state'

/** The same file more than once on the disk. Linking them keeps every file where it is, and gives the space back. */
const { data, reload } = usePageData('duplicates', api.duplicates)
const { isSaving, run } = useAction()
const search = ref('')
const selected = ref<number[]>([])

const feature = computed(() => features.duplicates!)
const options = computed(() => feature.value.options as DuplicateOptions)
const all = computed(() => data.value?.sets ?? [])
const nameOf = (set: DuplicateSet) => set.files[0]!.path.split('/').at(-1)!
const sum = (sets: DuplicateSet[]) => sets.reduce((total, set) => total + set.freesBytes, 0)
const ready = computed(() => all.value.filter((set) => set.state === 'Found'))
const shown = computed(() => all.value.filter((set) => set.files.some((file) => file.path.toLowerCase().includes(search.value.trim().toLowerCase()))))
const isChecking = computed(() => isWaitingFor('FindDuplicates'))
const going = computed(() => new Set(jobs.value.filter((job) => job.kind === 'LinkDuplicates').map((job) => job.payload.setId)))
const selectedSets = computed(() => shown.value.filter((set) => selected.value.includes(set.id) && set.state === 'Found'))
const hourText = (hour: number) => `${String(hour).padStart(2, '0')}:00`
const hours = Array.from({ length: 24 }, (_, hour) => ({ title: hourText(hour), value: hour }))
const periods = [1, 2, 3, 7, 14, 30].map((days) => ({ title: days === 1 ? 'Every day' : days === 7 ? 'Every week' : `Every ${days} days`, value: days }))
const schedule = computed(() => `${periods.find((period) => period.value === options.value.everyDays)?.title ?? `Every ${options.value.everyDays} days`} at ${hourText(options.value.hour)}`)

const linking = reactive({ isOpen: false, sets: [] as DuplicateSet[] })
const toRows = (sets: DuplicateSet[]) => sets.map((set) => ({ key: set.id, title: nameOf(set), note: `${plural(set.copies, 'copy', 'copies')} of ${formatSize(set.sizeBytes)}`, bytes: set.freesBytes }))
const askToLink = (sets: DuplicateSet[]) => Object.assign(linking, { isOpen: true, sets })

async function link() {
  const isAccepted = await run(() => api.linkDuplicates(linking.sets.map((set) => set.id)))
  linking.isOpen = false
  if (!isAccepted) return reload() // One of them is something else by now.
  selected.value = []
}

const { isOpen: isAskingAuto, items: autoList, ask, agree, isOld, warning: oldList } = useAutoQuestion(data, reload, () => ready.value)

async function chooseMode(mode: RemovalMode) {
  if (mode === 'Auto') ask()
  else await run(() => saveFeature('duplicates', { mode }), () => notify('Duplicates was set to Manual'))
}

async function turnOnAuto() {
  await agree((confirmed) => run(() => saveFeature('duplicates', { mode: 'Auto', confirmed }), () => notify('Duplicates was set to Auto')))
}
</script>

<template>
  <div class="page" :class="{ 'list-page': isOn('duplicates') && (!data || all.length > 0) }">
    <PageHeader title="Duplicates" subtitle="Files that are stored more than once. Hardlinking them frees up space.">
      <template v-if="isOn('duplicates')">
        <ModeSwitch v-if="data?.hasMedia !== false" :mode="feature.mode!" :disabled="isSaving || !data" @choose="chooseMode" />
        <v-btn :prepend-icon="mdiRefresh" variant="tonal" height="40" width="132" :disabled="isChecking || data?.hasMedia === false" @click="run(api.checkDuplicates)">{{ isChecking ? 'Checking' : 'Check now' }}</v-btn>
      </template>
      <template v-if="isOn('duplicates')" #corner>
        <HistoryButton kind="Duplicates" label="Hardlink history" />
        <FeatureSettings feature="duplicates" off-text="When this is off, your files are not checked for duplicates.">
          <template #default="{ save, isSaving: isSavingOptions }">
            <OptionsForm v-slot="{ form }" :options="options" :is-saving="isSavingOptions" @save="save">
              <FormField v-slot="{ id }" label="Check for duplicates"><v-select :id="id" v-model="form.everyDays" :items="periods" /></FormField>
              <FormField v-slot="{ id }" label="Time"><v-select :id="id" v-model="form.hour" :items="hours" /></FormField>
              <p class="small soft">This keeps your disks busy for a while, so choose a quiet time.</p>
              <FormField v-slot="{ id }" label="Minimum file size"><v-text-field :id="id" v-model.number="form.minimumMegabytes" type="number" min="1" max="100000" suffix="MB" /></FormField>
            </OptionsForm>
          </template>
        </FeatureSettings>
      </template>
    </PageHeader>

    <FeatureOff v-if="!isOn('duplicates')" feature="duplicates" text="Turn it on to find files that are stored more than once." />
    <MediaMissing v-else-if="data && !data.hasMedia" text="DeveMediaManager needs access to your files to find duplicates." />

    <template v-else>
      <section class="panel how mb-5">
        <div class="can">
          <span class="label soft">Can be freed</span>
          <span class="value"><template v-if="data">{{ formatSize(sum(ready)) }}</template><PlaceHolder v-else :width="110" /></span>
          <span class="small soft"><template v-if="data">{{ data.checkedAt ? (ready.length ? `from ${plural(ready.length, 'file')}` : 'No duplicates found') : 'Not checked yet' }}</template><PlaceHolder v-else :width="140" /></span>
        </div>
        <p>Duplicates are replaced by hardlinks. Every file keeps its name and location, but the data is stored only once. Files are always compared byte by byte first.<br /><span class="small soft">{{ schedule }}.<template v-if="data?.checkedAt"> Last checked {{ formatAgoWithTime(data.checkedAt) }}.</template></span></p>
        <v-btn color="primary" height="42" width="150" :prepend-icon="mdiLinkVariant" :disabled="ready.length === 0" @click="askToLink(ready)">Hardlink all</v-btn>
      </section>

      <EmptyState v-if="data && all.length === 0" :icon="data.checkedAt ? mdiCheckCircleOutline : mdiContentDuplicate" :title="data.checkedAt ? 'No duplicates found' : 'Not checked yet'" :text="data.checkedAt ? 'No files are stored more than once.' : 'Your files are checked at the time in the settings of this page, but you can also check now.'">
        <v-btn v-if="!data.checkedAt" color="primary" size="large" :disabled="isChecking" @click="run(api.checkDuplicates)">Check now</v-btn>
      </EmptyState>
      <div v-else :key="`list-${data !== null}`" class="list-main">
        <div class="list-toolbar">
          <v-text-field v-model="search" :prepend-inner-icon="mdiMagnify" placeholder="Search" aria-label="Search files" clearable @click:clear="search = ''" />
          <span class="small soft num count"><template v-if="data">{{ plural(shown.length, 'file') }}</template><PlaceHolder v-else :width="60" /></span>
        </div>
        <section class="panel list-panel sets-panel">
          <template v-if="data">
            <v-virtual-scroll :items="shown" item-key="id" class="sets" :class="{ selecting: selectedSets.length > 0 }">
              <template #default="{ item: set }">
                <div class="set" :class="{ going: going.has(set.id) }">
                  <v-checkbox-btn v-model="selected" :value="set.id" density="compact" color="accent" :disabled="set.state !== 'Found' || going.has(set.id)" :aria-label="`Select ${nameOf(set)}`" class="flex-grow-0" />
                  <div class="names">
                    <div class="font-weight-bold truncate" :title="nameOf(set)">{{ nameOf(set) }}</div>
                    <ul><li v-for="file in set.files" :key="file.path" class="path"><span class="copy" :title="`Copy ${file.copy}`">{{ file.copy }}</span><span>{{ file.path }}</span></li></ul>
                    <p v-if="set.explanation" class="small soft mt-1">{{ set.explanation }}</p>
                  </div>
                  <div class="numbers num">
                    <div class="font-weight-bold">{{ set.freesBytes ? formatSize(set.freesBytes) : '–' }}</div>
                    <div class="small soft">{{ going.has(set.id) ? 'Queued' : `${set.copies} × ${formatSize(set.sizeBytes)}` }}</div>
                  </div>
                </div>
              </template>
            </v-virtual-scroll>
            <ScrollBars />
          </template>
          <div v-else class="pa-5"><PlaceHolder v-for="i in 6" :key="i" height="62px" class="mb-6" /></div>
          <p v-if="data && shown.length === 0" class="soft pa-6">No files match your search.</p>
          <SelectionBar v-if="selectedSets.length > 0" :count="selectedSets.length" :bytes="sum(selectedSets)" bytes-text=" will be freed" @clear="selected = []">
            <v-btn :prepend-icon="mdiLinkVariant" color="primary" height="38" @click="askToLink(selectedSets)">Hardlink</v-btn>
          </SelectionBar>
        </section>
      </div>
    </template>

    <ConfirmDialog v-model="linking.isOpen" :title="`Hardlink the copies of ${plural(linking.sets.length, 'file')}?`" :items="toRows(linking.sets)" confirm-text="Hardlink" :is-saving="isSaving" is-harmless @confirm="link">
      <p>This frees up {{ formatSize(sum(linking.sets)) }}. All copies are compared byte by byte first, which can take a few minutes per file. Every file keeps its name and location. Hardlinked files share their contents: if a program edits one of them in place, such as a tag editor, the others change too.</p>
    </ConfirmDialog>
    <ConfirmDialog v-model="isAskingAuto" title="Turn on Auto for duplicates?" :items="toRows(autoList)" :confirm-text="autoList.length ? `Turn on and hardlink ${autoList.length}` : 'Turn on Auto'" :is-saving="isSaving" is-harmless :is-blocked="isOld" :warnings="[oldList]" @confirm="turnOnAuto">
      <p>{{ autoList.length ? `This hardlinks the copies of ${plural(autoList.length, 'file')} now and frees up ${formatSize(sum(autoList))}.` : 'There are no duplicates right now.' }} {{ schedule }}, DeveMediaManager checks for new duplicates, compares them byte by byte and hardlinks them automatically. Hardlinked files share their contents: if a program edits one of them in place, the others change too.</p>
      <template v-if="isOld" #actions><v-btn color="primary" height="42" class="mr-auto" :loading="isChecking" @click="run(api.checkDuplicates)">Check now</v-btn></template>
    </ConfirmDialog>
  </div>
</template>

<style scoped>
.how {
  align-items: center;
  display: flex;
  flex-wrap: wrap;
  gap: 16px 32px;
}

.how p {
  flex: 1 1 360px;
}

.can {
  display: flex;
  flex: 0 0 200px;
  flex-direction: column;
}

.label {
  font-size: 0.9375rem;
}

.value {
  font-size: 2.125rem;
  font-weight: 700;
  letter-spacing: -0.025em;
  line-height: 1.35;
}

/* The sets are not all as high, so the panel takes the height of what is in it. */
.sets-panel {
  display: flex;
  flex-direction: column;
  height: auto;
  max-height: max(420px, calc(100dvh - 190px));
}

.sets {
  flex: 0 1 auto;
  min-height: 0;
}

@media (min-width: 1145px) {
  .list-main > .sets-panel {
    flex: 0 1 auto;
    max-height: none;
  }
}

.sets.selecting {
  padding-bottom: 84px;
}

.set {
  align-items: start;
  border-bottom: 1px solid var(--line);
  display: flex;
  gap: 10px;
  padding: 14px 20px 14px 10px;
}

.set.going {
  opacity: 0.55;
}

.names {
  flex: 1 1 0;
  min-width: 0;
  padding-top: 3px;
}

ul {
  display: grid;
  gap: 3px;
  list-style: none;
  margin-top: 4px;
}

li {
  align-items: baseline;
  display: flex;
  gap: 8px;
}

.copy {
  background: var(--raised);
  border-radius: 5px;
  color: var(--ink);
  flex: none;
  font-weight: 600;
  min-width: 20px;
  padding: 0 5px;
  text-align: center;
}

.numbers {
  flex: none;
  padding-top: 3px;
  text-align: end;
}
</style>
