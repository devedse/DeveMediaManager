import type { LibraryItem } from '@/api'
import { dayNumber, GB } from '@/format'

/** Stands for titles that nobody requested, between the names of the people who did. */
export const NOBODY = '(nobody)'

// Each slider moves over a fixed list of steps, so small and large values are equally easy to pick.
const SIZE_STEPS = [0, 1, 2, 5, 10, 20, 30, 50, 75, 100, 150, 200, 300, 500, 1000, 2000]
const TIME_STEPS = [
  { days: 0, label: 'Any time' },
  { days: 30, label: '1 month' },
  { days: 91, label: '3 months' },
  { days: 183, label: '6 months' },
  { days: 365, label: '1 year' },
  { days: 730, label: '2 years' },
  { days: 1095, label: '3 years' },
]

export type Range = [from: number, to: number]

/** The ranges are positions on the scale of a slider; null means that the slider was not moved. */
export interface Filters {
  search: string
  size: Range | null
  idle: Range | null
  age: Range | null
  watchers: Range | null
  watchedBy: string[]
  notWatchedBy: string[]
  requestedBy: string[]
  requester: 'any' | 'watched' | 'not-watched'
  quality: string[]
  status: string[]
  server: string[]
}

export type SliderKey = 'size' | 'idle' | 'age' | 'watchers'

export const noFilters = (): Filters => ({
  search: '',
  size: null,
  idle: null,
  age: null,
  watchers: null,
  watchedBy: [],
  notWatchedBy: [],
  requestedBy: [],
  requester: 'any',
  quality: [],
  status: [],
  server: [],
})

export function countActive(filters: Filters) {
  return Object.values(filters).filter((value) => value !== null && value !== '' && value !== 'any' && !(Array.isArray(value) && value.length === 0)).length
}

export interface Scale {
  /** What every position of the slider means. */
  labels: string[]
  /** The position of an item on the slider. */
  position: (item: LibraryItem) => number
}

export type Scales = Record<SliderKey, Scale>

export function buildScales(items: LibraryItem[], now: Date): Scales {
  const today = dayNumber(now)
  const largest = Math.max(0, ...items.map((item) => item.sizeBytes / GB))
  const sizes = SIZE_STEPS.slice(0, Math.max(2, SIZE_STEPS.filter((step) => step <= largest).length))
  const mostWatchers = Math.max(1, ...items.map((item) => item.watchers.length))
  const lastIndex = (steps: number[], value: number) => Math.max(0, steps.findLastIndex((step) => step <= value))
  const days = TIME_STEPS.map((step) => step.days)

  return {
    size: {
      labels: sizes.map((size, i) => (i === sizes.length - 1 ? `${sizeLabel(size)}+` : `${sizeLabel(size)}`)),
      position: (item) => lastIndex(sizes, item.sizeBytes / GB),
    },
    idle: {
      labels: [...TIME_STEPS.map((step) => step.label), 'Never'],
      position: (item) => (item.lastWatchedAt ? lastIndex(days, today - dayNumber(item.lastWatchedAt)) : TIME_STEPS.length),
    },
    age: {
      labels: TIME_STEPS.map((step) => step.label),
      position: (item) => (item.addedAt ? lastIndex(days, today - dayNumber(item.addedAt)) : 0),
    },
    watchers: {
      labels: Array.from({ length: mostWatchers + 1 }, (_, i) => String(i)),
      position: (item) => item.watchers.length,
    },
  }
}

const sizeLabel = (gigabytes: number) => (gigabytes >= 1000 ? `${gigabytes / 1000} TB` : `${gigabytes} GB`)

export interface FilterResult {
  items: LibraryItem[]
  sizeBytes: number
  /** Per slider the number of titles at every position, as far as the other filters let them through. */
  histograms: Record<SliderKey, number[]>
}

const SLIDERS: SliderKey[] = ['size', 'idle', 'age', 'watchers']

export function applyFilters(items: LibraryItem[], filters: Filters, scales: Scales): FilterResult {
  const words = normalize(filters.search).split(' ').filter(Boolean)
  const result: FilterResult = {
    items: [],
    sizeBytes: 0,
    histograms: Object.fromEntries(SLIDERS.map((key) => [key, scales[key].labels.map(() => 0)])) as Record<SliderKey, number[]>,
  }

  for (const item of items) {
    if (!passesChoices(item, filters, words)) continue
    const positions = SLIDERS.map((key) => scales[key].position(item))
    const blockedBy = SLIDERS.filter((key, i) => {
      const range = filters[key]
      return range !== null && (positions[i]! < range[0] || positions[i]! > range[1])
    })

    // The histogram of a slider also shows what that slider itself hides, so you see what moving it would add.
    SLIDERS.forEach((key, i) => {
      if (blockedBy.every((blocker) => blocker === key)) result.histograms[key][positions[i]!]!++
    })
    if (blockedBy.length === 0) {
      result.items.push(item)
      result.sizeBytes += item.sizeBytes
    }
  }

  return result
}

function passesChoices(item: LibraryItem, filters: Filters, words: string[]) {
  if (words.length > 0) {
    const title = normalize(`${item.title} ${item.year ?? ''}`)
    if (!words.every((word) => title.includes(word))) return false
  }

  const watched = (user: string) => item.watchers.some((watcher) => watcher.user === user)
  if (filters.watchedBy.length > 0 && !filters.watchedBy.some(watched)) return false
  if (filters.notWatchedBy.some(watched)) return false
  if (filters.requestedBy.length > 0) {
    const requesters = item.requests.length === 0 ? [NOBODY] : item.requests.map((request) => request.user)
    if (!requesters.some((user) => filters.requestedBy.includes(user))) return false
  }
  if (filters.requester !== 'any') {
    if (item.requests.length === 0) return false
    if (item.requests.some((request) => watched(request.user)) !== (filters.requester === 'watched')) return false
  }

  return (
    (filters.quality.length === 0 || filters.quality.includes(item.quality ?? '')) &&
    (filters.status.length === 0 || filters.status.includes(item.status ?? '')) &&
    (filters.server.length === 0 || filters.server.includes(item.server))
  )
}

const normalize = (text: string) =>
  text
    .normalize('NFD')
    .replace(/\p{Diacritic}/gu, '')
    .toLowerCase()

export function distinct(values: (string | null | undefined)[]) {
  return [...new Set(values.filter((value): value is string => !!value))].sort((a, b) => a.localeCompare(b))
}
