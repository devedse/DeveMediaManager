import { computed, reactive, ref, shallowRef, type Ref } from 'vue'
import { api, type Kind, type KeptTitle, type LibraryItem, type RemovalMode, type RulePreview, type Seen, type TitleRule } from '@/api'
import type { ConfirmItem } from '@/components/ConfirmDialog.vue'
import { formatAgo, plural } from '@/format'
import { expectJobs, jobs, notify, notifyError, sync } from '@/state'
import type { Filters } from './filters'
import { EVERY_RULE } from './rules'
import { reloadLibrary, reloadRules, type LibraryStore } from './store'

/** Removing and excluding titles, and everything around the rules. The page itself only has to draw it. */
export function useCleanup(kind: Kind, store: LibraryStore, filtersOf: (rule: TitleRule) => Filters) {
  const titles = (count: number) => (kind === 'Movie' ? plural(count, 'movie') : plural(count, 'series', 'series'))
  const describe = (item: LibraryItem) => `${item.lastWatchedAt ? `Last watched ${formatAgo(item.lastWatchedAt)} by ${item.watchers[0]?.user}` : 'Never watched'}${item.requests.length ? `, requested by ${[...new Set(item.requests.map((request) => request.user))].join(', ')}` : ''}`
  const toRow = (item: LibraryItem): ConfirmItem => ({ key: item.id, title: `${item.title}${item.year && !item.title.endsWith(`(${item.year})`) ? ` (${item.year})` : ''}`, note: describe(item), bytes: item.sizeBytes })

  /** What is waiting or being removed right now, with how to say it. */
  const going = computed(() => new Map(jobs.value.filter((job) => job.kind === 'RemoveTitle').map((job) => [job.payload.itemId!, job.isRunning ? (job.payload.seasons ? 'Removing seasons' : 'Being removed') : 'Waiting to go'])))

  const removal = reactive({ isOpen: false, isSaving: false, items: [] as LibraryItem[], seasons: [] as number[], excluded: 0 })

  function askToRemove(items: LibraryItem[], isKept: (item: LibraryItem) => boolean, seasons: number[] = []) {
    const free = items.filter((item) => !isKept(item) && !going.value.has(item.id))
    if (free.length === 0) return notify(items.length === 1 ? `${items[0]!.title} is excluded` : 'All of these are excluded')
    Object.assign(removal, { isOpen: true, items: free, seasons, excluded: items.length - free.length })
  }

  async function remove(done: () => void) {
    removal.isSaving = true
    try {
      await api.removeTitles(removal.items.map(({ id, seen }) => ({ id, seen, seasons: removal.seasons.length ? removal.seasons : undefined })))
      expectJobs()
      done()
    } catch (error) {
      notifyError(error)
      sync.version++ // Something is different from what is on the page.
    } finally {
      removal.isOpen = false
      removal.isSaving = false
    }
  }

  const busyKept = ref<number | null>(null)

  async function exclude(items: LibraryItem[], ruleId = EVERY_RULE) {
    try {
      await api.keep(items.map((item) => item.id), ruleId)
      await reloadRules(kind)
      const from = ruleId === EVERY_RULE ? '' : ` from ${store.rules.value.find((rule) => rule.id === ruleId)?.name}`
      notify(`${items.length === 1 ? items[0]!.title : titles(items.length)} ${items.length === 1 ? 'is' : 'are'} excluded${from}`)
    } catch (error) {
      notifyError(error)
    }
  }

  async function include(entries: KeptTitle[]) {
    try {
      for (const entry of entries) {
        busyKept.value = entry.id
        await api.stopKeeping(entry.id)
      }
      await reloadRules(kind)
      if (entries[0]) notify(`${entries[0].title} is no longer excluded`)
    } catch (error) {
      notifyError(error)
    } finally {
      busyKept.value = null
    }
  }

  const isSavingRule = ref(false)

  async function saveRule(id: number | null, rule: { name: string; filters: Filters; mode: RemovalMode; confirmed?: Seen[] }, done: string) {
    isSavingRule.value = true
    try {
      const saved = id === null ? await api.addRule(kind, rule) : await api.saveRule(id, rule)
      delete store.drafts[saved.id]
      await reloadRules(kind)
      expectJobs()
      notify(done)
      return saved
    } catch (error) {
      notifyError(error)
      return null
    } finally {
      isSavingRule.value = false
    }
  }

  async function deleteRule(rule: TitleRule) {
    isSavingRule.value = true
    try {
      await api.removeRule(rule.id)
      delete store.drafts[rule.id]
      await reloadRules(kind)
      notify(`The rule ${rule.name} is gone. The titles are still there`)
      return true
    } catch (error) {
      notifyError(error)
      return false
    } finally {
      isSavingRule.value = false
    }
  }

  const auto = reactive({ isOpen: false, rule: null as TitleRule | null, filters: null as Filters | null }) as { isOpen: boolean; rule: TitleRule | null; filters: Filters | null }
  const preview: Ref<RulePreview | null> = ref(null)
  /** What it finds, the way it was shown. That is what someone agrees to, also when the library behind it changes. */
  const previewItems = shallowRef<LibraryItem[]>([])
  let previews = 0

  function findItems(ids: number[]) {
    const byId = new Map(store.library.value?.items.map((item) => [item.id, item]))
    return ids.map((id) => byId.get(id)).filter((item) => item !== undefined)
  }

  /** Auto starts with the list of what it removes. The server makes that list, exactly like it does afterwards. */
  async function askForAuto(rule: TitleRule, filters = filtersOf(rule)) {
    const number = ++previews
    Object.assign(auto, { isOpen: true, rule, filters })
    preview.value = null
    try {
      const found = await api.previewRule(kind, filters, rule.id)
      if (findItems(found.ids).length < found.ids.length) await reloadLibrary(kind) // It came in just now.
      if (number !== previews) return
      previewItems.value = findItems(found.ids)
      preview.value = found
    } catch (error) {
      if (number === previews) auto.isOpen = false
      notifyError(error)
    }
  }

  async function agreeToAuto() {
    const { rule, filters } = auto
    const saved = await saveRule(rule!.id, { name: rule!.name, filters: filters!, mode: 'Auto', confirmed: previewItems.value.map((item) => item.seen) }, `${rule!.name} is on Auto now`)
    if (saved) return (auto.isOpen = false)
    // The list changed, so it has to be seen again.
    await reloadLibrary(kind).catch(notifyError)
    await askForAuto(rule!, filters!)
  }

  return { titles, toRow, going, removal, askToRemove, remove, busyKept, exclude, include, isSavingRule, saveRule, deleteRule, auto, preview, previewItems, askForAuto, agreeToAuto }
}
