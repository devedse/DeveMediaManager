import type { Kind, LibraryItem } from '@/api'
import { formatNumber, formatRuntime, formatSize } from '@/format'
import { resolutionText, statusText } from './filters'

export interface Column {
  key: string
  title: string
  /** Only for one kind; for both when it is left out. */
  kind?: Kind
  isDefault?: boolean
  align?: 'end'
  width?: number
  /** How much wider it gets at most when there is room. The title takes what is left. */
  grow?: number
  /** What the column is sorted by. Never empty, so titles without a value stay together at one end. */
  sortValue: (item: LibraryItem) => number | string
  /** For a column with nothing but text. The other ones have their own template in the table. */
  text?: (item: LibraryItem) => string | null | undefined
}

const time = (date: string | null | undefined) => (date ? Date.parse(date) : 0)

export const titleColumn: Column = { key: 'title', title: 'Title', sortValue: (item) => item.sortTitle.toLowerCase() }

/** Every column that can be switched on, in the order of the table. */
const columns: Column[] = [
  { key: 'size', title: 'Size', isDefault: true, align: 'end', width: 82, sortValue: (i) => i.sizeBytes },
  { key: 'lastWatched', title: 'Last watched', isDefault: true, width: 112, sortValue: (i) => time(i.lastWatchedAt) },
  { key: 'watchers', title: 'Watched by', isDefault: true, width: 226, grow: 174, sortValue: (i) => i.watchers.length },
  { key: 'requestedBy', title: 'Requested by', isDefault: true, width: 102, grow: 82, sortValue: (i) => i.requests[0]?.user.toLowerCase() ?? '\uffff' },
  { key: 'requestedAt', title: 'Requested', isDefault: true, width: 104, grow: 16, sortValue: (i) => time(i.requests[0]?.requestedAt) },
  { key: 'trend', title: 'Last 12 months', width: 150, sortValue: (i) => i.monthlyMinutes.reduce((a, b) => a + b, 0) },
  { key: 'plays', title: 'Plays', align: 'end', width: 90, sortValue: (i) => i.playCount, text: (i) => formatNumber(i.playCount) },
  { key: 'added', title: 'Added', width: 140, sortValue: (i) => time(i.addedAt) },
  { key: 'newestEpisode', title: 'Newest episode', kind: 'Series', width: 140, sortValue: (i) => time(i.newestEpisodeAt) },
  { key: 'year', title: 'Year', align: 'end', width: 90, sortValue: (i) => i.year ?? 0, text: (i) => i.year?.toString() },
  { key: 'rating', title: 'Rating', align: 'end', width: 90, sortValue: (i) => i.rating ?? 0, text: (i) => i.rating?.toFixed(1) },
  { key: 'genres', title: 'Genres', width: 190, grow: 100, sortValue: (i) => i.genres[0] ?? '\uffff', text: (i) => i.genres.join(', ') },
  { key: 'tags', title: 'Tags', width: 150, sortValue: (i) => i.tags[0]?.toLowerCase() ?? '\uffff', text: (i) => i.tags.join(', ') },
  { key: 'resolution', title: 'Resolution', align: 'end', width: 110, sortValue: (i) => i.resolution ?? 0, text: (i) => (i.resolution ? resolutionText(i.resolution) : null) },
  { key: 'quality', title: 'Quality', width: 140, sortValue: (i) => i.quality ?? '', text: (i) => i.quality },
  { key: 'codec', title: 'Video codec', width: 120, sortValue: (i) => i.videoCodec ?? '', text: (i) => i.videoCodec },
  { key: 'languages', title: 'Languages', width: 150, sortValue: (i) => i.languages[0] ?? '\uffff', text: (i) => i.languages.join(', ') },
  { key: 'runtime', title: 'Runtime', align: 'end', width: 110, sortValue: (i) => i.runtimeMinutes ?? 0, text: (i) => (i.runtimeMinutes ? formatRuntime(i.runtimeMinutes) : null) },
  { key: 'certification', title: 'Age rating', width: 110, sortValue: (i) => i.certification ?? '', text: (i) => i.certification },
  { key: 'studio', title: 'Studio or network', width: 170, sortValue: (i) => i.studio?.toLowerCase() ?? '\uffff', text: (i) => i.studio },
  { key: 'seasons', title: 'Seasons', kind: 'Series', align: 'end', width: 100, sortValue: (i) => i.seasons.length, text: (i) => String(i.seasons.length) },
  { key: 'episodes', title: 'Episodes', kind: 'Series', align: 'end', width: 110, sortValue: (i) => i.episodeFileCount, text: (i) => formatNumber(i.episodeFileCount) },
  { key: 'episodeSize', title: 'Size per episode', kind: 'Series', align: 'end', width: 150, sortValue: (i) => (i.episodeFileCount ? i.sizeBytes / i.episodeFileCount : 0), text: (i) => (i.episodeFileCount ? formatSize(i.sizeBytes / i.episodeFileCount) : null) },
  { key: 'status', title: 'Status', width: 120, sortValue: (i) => i.status ?? '', text: (i) => (i.status ? statusText(i.status) : null) },
  { key: 'monitored', title: 'Monitored', width: 110, sortValue: (i) => Number(i.monitored ?? -1), text: (i) => (i.monitored === null ? null : i.monitored ? 'Yes' : 'No') },
  { key: 'library', title: 'Plex library', width: 140, sortValue: (i) => i.library?.toLowerCase() ?? '\uffff', text: (i) => i.library },
  { key: 'server', title: 'Service', width: 120, sortValue: (i) => i.server.toLowerCase(), text: (i) => i.server },
  { key: 'path', title: 'Folder', width: 340, sortValue: (i) => i.path?.toLowerCase() ?? '' },
]

export const columnsOf = (kind: Kind) => columns.filter((column) => !column.kind || column.kind === kind)
export const defaultColumns = (kind: Kind) => columnsOf(kind).filter((column) => column.isDefault).map((column) => column.key)
