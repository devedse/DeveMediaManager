import type { Doubt, Kind, LibraryItem } from '@/api'
import { DAY, dayNumber, formatDays, formatNumber, formatRuntime, GB, monthsToDays, plural } from '@/format'

/** Stands for titles without anyone or anything, between the names of those that are there. */
export const NOBODY = '(nobody)'
export const NONE = '(none)'

/** Real values and not positions of a slider, so a stored range means the same when the library changes. Null is open. */
export type Range = [from: number | null, to: number | null]
export type SliderKey = 'size' | 'idle' | 'age' | 'watchers' | 'rating' | 'year' | 'runtime' | 'episodes'
export type ChoiceKey =
  | 'requestedBy' | 'watchedBy' | 'notWatchedBy' | 'genre' | 'tag' | 'notTag' | 'resolution' | 'quality' | 'codec' | 'language'
  | 'certification' | 'studio' | 'status' | 'monitored' | 'library' | 'server'

export interface Filters {
  search: string
  requester: 'any' | 'watched' | 'not-watched'
  ranges: Partial<Record<SliderKey, Range>>
  choices: Partial<Record<ChoiceKey, string[]>>
}

export const noFilters = (): Filters => ({ search: '', requester: 'any', ranges: {}, choices: {} })

interface SliderDefinition {
  key: SliderKey
  title: string
  /** What it is called for series, when that is something else. */
  seriesTitle?: string
  kind?: Kind
  /** Shown right away, and not only under "More filters". */
  isMain?: boolean
  /** Null when it is not known. Such a title is left out as soon as the slider is used. */
  value: (item: LibraryItem, today: number) => number | null
  /** The points between the bars. Between two points the slider moves in small steps. */
  edges: (highest: number, lowest: number) => number[]
  /** Every value is a bar of its own, with the slider below the middle of it. */
  isCount?: boolean
  unit?: 'GB' | 'days' | 'minutes'
  decimals?: number
  describe: (from: number | null, to: number | null) => string
}

const day = monthsToDays
const TIMES = [0, 7, 14, ...[1, 2, 3, 4, 5, 6, 8, 10, 12, 15, 18, 24, 30, 36, 48, 60, 84, 120, 180, 240].map(day)]
const SIZES = [0, 1, 2, 3, 4, 5, 6, 8, 10, 12, 15, 20, 25, 30, 35, 40, 50, 60, 70, 80, 100, 125, 150, 200, 250, 300, 400, 500, 750, 1024, 1536, 2048, 3072, 5120, 10240]
const EPISODES = [0, 1, 5, 10, 15, 20, 25, 30, 40, 50, 75, 100, 150, 200, 300, 500, 750, 1000, 2000, 5000]

/** The points up to the first one that is past everything there is. */
const upTo = (points: number[], highest: number) => points.slice(0, Math.max(2, points.findIndex((point) => point >= highest) + 1 || points.length))
const sizeText = (gigabytes: number) => (gigabytes >= 1024 ? `${formatNumber(Math.round((gigabytes / 1024) * 100) / 100)} TB` : `${formatNumber(gigabytes)} GB`)

function between(text: (value: number) => string, more: (text: string) => string, less: (text: string) => string) {
  return (from: number | null, to: number | null) => (from === null ? less(text(to!)) : to === null ? more(text(from)) : from === to ? text(from) : `${text(from)} – ${text(to)}`)
}

export const sliders: SliderDefinition[] = [
  { key: 'size', title: 'Size', isMain: true, unit: 'GB', decimals: 1, value: (i) => i.sizeBytes / GB, edges: (highest) => upTo(SIZES, highest), describe: between(sizeText, (t) => `${t} or more`, (t) => `Up to ${t}`) },
  {
    key: 'idle', title: 'Last watched', isMain: true, unit: 'days',
    value: (i, today) => (i.lastWatchedAt ? today - dayNumber(i.lastWatchedAt) : Infinity),
    // Never watched has a bar of its own at the end.
    edges: (highest) => [...upTo(TIMES, highest + 1), Infinity],
    describe: between(formatDays, (t) => `Not for ${t}`, (t) => `In the last ${t}`),
  },
  // A new season of an old series is new, so of a series the newest episode counts.
  { key: 'age', title: 'Added', seriesTitle: 'Newest episode', isMain: true, unit: 'days', value: (i, today) => (i.lastAddedAt ? Math.max(0, today - dayNumber(i.lastAddedAt)) : null), edges: (highest) => upTo(TIMES, highest), describe: between(formatDays, (t) => `Over ${t} ago`, (t) => `In the last ${t}`) },
  {
    key: 'watchers', title: 'People who watched', isMain: true, isCount: true, value: (i) => i.watchers.length, edges: (highest) => Array.from({ length: Math.min(30, highest) + 1 }, (_, i) => i),
    describe: (from, to) => (to === 0 ? 'Nobody' : between(String, (t) => `${t} or more`, (t) => `Up to ${t}`)(from, to)),
  },
  { key: 'rating', title: 'Rating', decimals: 1, value: (i) => i.rating, edges: () => Array.from({ length: 21 }, (_, i) => i / 2), describe: between(String, (t) => `${t} or higher`, (t) => `Up to ${t}`) },
  {
    key: 'year', title: 'Year', value: (i) => i.year,
    edges: (highest, lowest) => {
      const points = [...range(1900, 1980, 10), ...range(1980, 2000, 5), ...range(2000, 2010, 2), ...range(2010, highest + 2, 1)]
      return points.slice(Math.max(0, points.findLastIndex((point) => point <= lowest)))
    },
    describe: between(String, (t) => `Since ${t}`, (t) => `Until ${t}`),
  },
  { key: 'runtime', title: 'Runtime', kind: 'Movie', unit: 'minutes', value: (i) => i.runtimeMinutes, edges: (highest) => upTo(range(0, 310, 10), highest), describe: between(formatRuntime, (t) => `${t} or longer`, (t) => `Up to ${t}`) },
  { key: 'episodes', title: 'Episodes on disk', kind: 'Series', value: (i) => i.episodeFileCount, edges: (highest) => upTo(EPISODES, highest), describe: between(formatNumber, (t) => `${t} or more`, (t) => `Up to ${t}`) },
]

function range(from: number, end: number, step: number) {
  return Array.from({ length: Math.max(0, Math.ceil((end - from) / step)) }, (_, i) => from + i * step)
}

export interface ChoiceDefinition {
  key: ChoiceKey
  title: string
  kind?: Kind
  isMain?: boolean
  /** Leaves out the titles that have one of the chosen values, instead of the ones that have none of them. */
  isExclusion?: boolean
  values: (item: LibraryItem) => string[]
  label?: (value: string) => string
}

const one = (value: string | null | undefined) => (value ? [value] : [])
const watchersOf = (item: LibraryItem) => item.watchers.map((watcher) => watcher.user)
const tagsOf = (item: LibraryItem) => (item.tags.length > 0 ? item.tags : [NONE])
export const libraryOf = (item: LibraryItem) => item.library || NONE
export const libraryText = (value: string) => (value === NONE ? 'Not in Plex' : value)
const capitalize = (text: string) => text.charAt(0).toUpperCase() + text.slice(1)

export const resolutionText = (resolution: number) => (resolution === 2160 ? '4K' : `${resolution}p`)
export const statusText = (status: string) => capitalize(status.replace(/([a-z])([A-Z])/g, (_, a: string, b: string) => `${a} ${b.toLowerCase()}`))

export const choices: ChoiceDefinition[] = [
  { key: 'requestedBy', title: 'Requested by', isMain: true, values: (i) => (i.requests.length > 0 ? i.requests.map((request) => request.user) : [NOBODY]), label: (value) => (value === NOBODY ? 'Nobody' : value) },
  { key: 'watchedBy', title: 'Watched by', isMain: true, values: watchersOf },
  { key: 'notWatchedBy', title: 'Not watched by', isMain: true, isExclusion: true, values: watchersOf },
  { key: 'genre', title: 'Genre', values: (i) => i.genres },
  { key: 'tag', title: 'Tag', values: tagsOf, label: (value) => (value === NONE ? 'Without a tag' : value) },
  { key: 'notTag', title: 'Without the tag', isExclusion: true, values: (i) => i.tags },
  { key: 'resolution', title: 'Resolution', values: (i) => (i.resolution ? [String(i.resolution)] : []), label: (value) => resolutionText(Number(value)) },
  { key: 'quality', title: 'Quality', values: (i) => one(i.quality) },
  { key: 'codec', title: 'Video codec', values: (i) => one(i.videoCodec) },
  { key: 'language', title: 'Language', values: (i) => i.languages },
  { key: 'certification', title: 'Age rating', values: (i) => one(i.certification) },
  { key: 'studio', title: 'Studio or network', values: (i) => one(i.studio) },
  { key: 'status', title: 'Status', values: (i) => one(i.status), label: statusText },
  { key: 'monitored', title: 'Monitored', values: (i) => (i.monitored === null ? [] : [i.monitored ? 'yes' : 'no']), label: capitalize },
  { key: 'library', title: 'Plex library', values: (i) => [libraryOf(i)], label: libraryText },
  { key: 'server', title: 'Service', values: (i) => [i.server] },
]

const isFor = (kind: Kind) => (definition: { kind?: Kind }) => !definition.kind || definition.kind === kind

export function countActive(filters: Filters, isMain?: boolean) {
  const matches = (list: { key: string; isMain?: boolean }[], key: string) => isMain === undefined || (list.find((item) => item.key === key)?.isMain ?? false) === isMain
  return (
    (isMain === false ? 0 : Number(filters.search !== '') + Number(filters.requester !== 'any')) +
    Object.keys(filters.ranges).filter((key) => matches(sliders, key)).length +
    Object.entries(filters.choices).filter(([key, values]) => values.length > 0 && matches(choices, key)).length
  )
}

/** Turns what was stored, maybe by an older version, into filters that can be used. */
export function readFilters(stored: unknown, kind: Kind): Filters {
  const result = noFilters()
  if (typeof stored !== 'object' || stored === null) return result
  const value = stored as Partial<Filters>
  if (typeof value.search === 'string') result.search = value.search
  if (value.requester === 'watched' || value.requester === 'not-watched') result.requester = value.requester
  const isValue = (end: unknown) => end === null || (typeof end === 'number' && Number.isFinite(end))
  for (const { key } of sliders.filter(isFor(kind))) {
    const stored = value.ranges?.[key]
    if (Array.isArray(stored) && stored.length === 2 && stored.every(isValue) && stored.some((end) => end !== null)) result.ranges[key] = stored
  }
  for (const { key } of choices.filter(isFor(kind))) {
    const stored = value.choices?.[key]
    if (Array.isArray(stored) && stored.length > 0) result.choices[key] = stored.filter((item) => typeof item === 'string')
  }
  return result
}

/** Whether two sets of filters find the same, no matter in which order they were chosen. */
export function sameFilters(a: Filters, b: Filters) {
  const text = ({ search, requester, ranges, choices }: Filters) =>
    JSON.stringify([search.trim(), requester, Object.entries(ranges).sort(), Object.entries(choices).filter(([, values]) => values.length > 0).map(([key, values]) => [key, [...values].sort()]).sort()])
  return text(a) === text(b)
}

/** A watch history that goes back this far says enough about what nobody ever watched. */
const ENOUGH_HISTORY_DAYS = 365

/**
 * Titles of which nobody knows whether someone watched them, for example because they were here before the watch history
 * starts. An automatic rule leaves them alone. The server has the same check, see TitleFilter.cs.
 */
export function findUncertain(items: LibraryItem[], filters: Filters, historyStartsAt: string | null, now: Date) {
  const usesPlays = filters.requester !== 'any' || filters.ranges.idle || filters.ranges.watchers || filters.choices.watchedBy?.length || filters.choices.notWatchedBy?.length
  if (!usesPlays) return items.filter((item) => item.doubt === 'LostByManager')
  const start = historyStartsAt ? Date.parse(historyStartsAt) : 0
  const isShort = start > now.getTime() - (filters.ranges.idle?.[0] ?? ENOUGH_HISTORY_DAYS) * DAY
  return items.filter((item) => item.doubt || (isShort && !item.lastWatchedAt && (!item.addedAt || Date.parse(item.addedAt) < start)))
}

/** Says why that isn't known, with a line for every reason. */
export function describeUncertain(items: LibraryItem[], kind: Kind, total = 0) {
  const manager = kind === 'Movie' ? 'Radarr' : 'Sonarr'
  const reasons: [Doubt | null, (isOne: boolean) => string][] = [
    [null, (isOne) => `${isOne ? 'was' : 'were'} added before the watch history starts, so it is unknown whether ${isOne ? 'it was' : 'they were'} watched`],
    ['NotInServer', (isOne) => `${isOne ? "wasn't" : "weren't"} found in Plex, so it is unknown whether ${isOne ? 'it was' : 'they were'} watched`],
    ['LoosePlays', (isOne) => `${isOne ? 'has' : 'have'} the same name as a watched title, but it is unclear whether that was ${isOne ? 'this one' : 'one of these'}`],
    ['LostByManager', (isOne) => `${isOne ? 'is' : 'are'} in Plex, but ${manager} can't find the files and may download ${isOne ? 'it' : 'them'} again`],
  ]
  return reasons.flatMap(([doubt, describe]) => {
    const count = items.filter((item) => item.doubt === doubt).length
    if (count === 0) return []
    return [`${count === total ? (count > 1 ? 'All of these' : `This ${kind === 'Movie' ? 'movie' : 'series'}`) : kind === 'Movie' ? plural(count, 'movie') : plural(count, 'series', 'series')} ${describe(count === 1)}.`]
  })
}

export interface Slider extends SliderDefinition {
  points: number[]
}

/** The library with everything the filters need worked out once, so moving a slider is instant. */
export interface Prepared {
  sliders: Slider[]
  choices: (ChoiceDefinition & { options: string[] })[]
  rows: { item: LibraryItem; text: string; values: (number | null)[] }[]
}

export function prepare(kind: Kind, items: LibraryItem[], now: Date): Prepared {
  const today = dayNumber(now)
  const used = sliders.filter(isFor(kind))
  const rows = items.map((item) => ({ item, text: normalize(`${item.title} ${item.year ?? ''}`), values: used.map((slider) => slider.value(item, today)) }))
  return {
    rows,
    sliders: used.map((slider, index) => {
      const known = rows.map((row) => row.values[index]!).filter((value) => value !== null && Number.isFinite(value))
      return { ...slider, title: (kind === 'Series' && slider.seriesTitle) || slider.title, points: slider.edges(Math.max(0, ...known), known.length > 0 ? Math.min(...known) : 0) }
    }),
    choices: choices.filter(isFor(kind)).map((choice) => ({ ...choice, options: distinct(items.flatMap(choice.values)) })),
  }
}

/** How many bars the chart above a slider has. */
export const barCount = (slider: Slider) => (slider.isCount ? slider.points.length : slider.points.length - 1)
const barOf = (slider: Slider, value: number) => Math.min(barCount(slider) - 1, Math.max(0, slider.points.findLastIndex((point) => point <= value)))

/** The place of a value on the slider, where every point is one step. */
export function positionOf(slider: Slider, value: number) {
  const index = slider.points.findLastIndex((point) => point <= value)
  const [from, to] = [slider.points[index], slider.points[index + 1]]
  if (from === undefined) return 0
  return to === undefined || to === Infinity ? index : index + (value - from) / (to - from)
}

/** The value at a place on the slider, rounded to something sensible. */
export function valueAt(slider: Slider, position: number) {
  const index = Math.min(slider.points.length - 1, Math.floor(position))
  const [from, to] = [slider.points[index]!, slider.points[index + 1]]
  if (to === undefined || to === Infinity || position === index) return from
  const value = from + (position - index) * (to - from)
  const factor = slider.decimals && value < 10 ? 10 ** slider.decimals : 1
  return Math.round(value * factor) / factor
}

export interface FilterResult {
  items: LibraryItem[]
  sizeBytes: number
  /** Per slider how many titles every bar has, as far as the other filters let them through. */
  histograms: Partial<Record<SliderKey, number[]>>
}

export function applyFilters(prepared: Prepared, filters: Filters): FilterResult {
  const words = normalize(filters.search).split(' ').filter(Boolean)
  const active = prepared.choices.map((choice) => ({ choice, chosen: new Set(filters.choices[choice.key]) })).filter(({ chosen }) => chosen.size > 0)
  const ranges = prepared.sliders.map((slider) => filters.ranges[slider.key])
  const histograms = prepared.sliders.map((slider) => new Array<number>(barCount(slider)).fill(0))
  const items: LibraryItem[] = []
  let sizeBytes = 0

  for (const { item, text, values } of prepared.rows) {
    if (!words.every((word) => text.includes(word))) continue
    if (!active.every(({ choice, chosen }) => choice.values(item).some((value) => chosen.has(value)) !== (choice.isExclusion ?? false))) continue
    if (filters.requester !== 'any') {
      if (item.requests.length === 0) continue
      const users = new Set(watchersOf(item))
      if (item.requests.some((request) => users.has(request.user)) !== (filters.requester === 'watched')) continue
    }

    const blockers = values.map((value, i) => {
      const range = ranges[i]
      return range !== undefined && (value === null || (range[0] !== null && value < range[0]) || (range[1] !== null && value > range[1]))
    })
    const blocked = blockers.filter(Boolean).length

    // The chart of a slider also has what that slider itself hides, so you see what moving it would add.
    values.forEach((value, i) => {
      if (value !== null && (blocked === 0 || (blocked === 1 && blockers[i]))) histograms[i]![barOf(prepared.sliders[i]!, value)]!++
    })
    if (blocked === 0) {
      items.push(item)
      sizeBytes += item.sizeBytes
    }
  }

  return { items, sizeBytes, histograms: Object.fromEntries(prepared.sliders.map((slider, i) => [slider.key, histograms[i]!])) }
}

const normalize = (text: string) =>
  text
    .normalize('NFD')
    .replace(/\p{Diacritic}/gu, '')
    .toLowerCase()

export function distinct(values: string[]) {
  return [...new Set(values)].sort((a, b) => Number(b.startsWith('(')) - Number(a.startsWith('(')) || a.localeCompare(b, undefined, { numeric: true }))
}
