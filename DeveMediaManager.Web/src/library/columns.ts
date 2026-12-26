import type { Kind, LibraryItem } from '@/api'

export interface Column {
  key: string
  title: string
  /** Only for one kind; for both when it is left out. */
  kind?: Kind
  isDefault?: boolean
  align?: 'end'
  width?: number
  /** What the column is sorted by. Never empty, so titles without a value stay together at one end. */
  sortValue: (item: LibraryItem) => number | string
}

const time = (date: string | null | undefined) => (date ? Date.parse(date) : 0)

export const titleColumn: Column = { key: 'title', title: 'Title', sortValue: (item) => item.sortTitle.toLowerCase() }

/** Every column that can be switched on, in the order of the table. */
const columns: Column[] = [
  { key: 'size', title: 'Size', isDefault: true, align: 'end', width: 92, sortValue: (i) => i.sizeBytes },
  { key: 'lastWatched', title: 'Last watched', isDefault: true, width: 122, sortValue: (i) => time(i.lastWatchedAt) },
  { key: 'watchers', title: 'Watched by', isDefault: true, width: 256, sortValue: (i) => i.watchers.length },
  { key: 'requestedBy', title: 'Requested by', isDefault: true, width: 118, sortValue: (i) => i.requests[0]?.user.toLowerCase() ?? '\uffff' },
  { key: 'requestedAt', title: 'Requested on', isDefault: true, width: 122, sortValue: (i) => time(i.requests[0]?.requestedAt) },
  { key: 'trend', title: 'Last 12 months', width: 150, sortValue: (i) => i.monthlyMinutes.reduce((a, b) => a + b, 0) },
  { key: 'plays', title: 'Plays', align: 'end', width: 90, sortValue: (i) => i.playCount },
  { key: 'added', title: 'Added', width: 140, sortValue: (i) => time(i.addedAt) },
  { key: 'year', title: 'Year', align: 'end', width: 90, sortValue: (i) => i.year ?? 0 },
  { key: 'quality', title: 'Quality', kind: 'Movie', width: 140, sortValue: (i) => i.quality ?? '' },
  { key: 'seasons', title: 'Seasons', kind: 'Series', align: 'end', width: 100, sortValue: (i) => i.seasons.length },
  { key: 'episodes', title: 'Episodes', kind: 'Series', align: 'end', width: 110, sortValue: (i) => i.episodeFileCount },
  { key: 'episodeSize', title: 'Size per episode', kind: 'Series', align: 'end', width: 150, sortValue: (i) => (i.episodeFileCount ? i.sizeBytes / i.episodeFileCount : 0) },
  { key: 'status', title: 'Status', kind: 'Series', width: 120, sortValue: (i) => i.status ?? '' },
  { key: 'server', title: 'Service', width: 120, sortValue: (i) => i.server.toLowerCase() },
  { key: 'path', title: 'Folder', width: 340, sortValue: (i) => i.path?.toLowerCase() ?? '' },
]

export const columnsOf = (kind: Kind) => columns.filter((column) => !column.kind || column.kind === kind)
export const defaultColumns = (kind: Kind) => columnsOf(kind).filter((column) => column.isDefault).map((column) => column.key)
