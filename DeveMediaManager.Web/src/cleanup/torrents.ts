import type { Torrent, TorrentUse, TrackerRule } from '@/api'
import { plural } from '@/format'

export interface UseGroup {
  key: string
  title: string
  text: string
  /** The color in the bar. Always together with the title, never by itself. */
  color: string
  uses: TorrentUse[]
}

/** What torrents are used for, in the order of the bar: from needed to not needed. */
export const useGroups: UseGroup[] = [
  { key: 'used', title: 'In use', text: 'Your library uses all of it', color: 'var(--use-1)', uses: ['InUse'] },
  { key: 'partly', title: 'Partly in use', text: 'Not all of it is used', color: 'var(--use-2)', uses: ['PartlyInUse'] },
  { key: 'done', title: 'No longer needed', text: 'It was in your library once', color: 'var(--use-3)', uses: ['NoLongerNeeded'] },
  { key: 'never', title: 'Never imported', text: 'Maybe the only copy you have', color: 'var(--use-4)', uses: ['NeverImported'] },
  { key: 'other', title: 'Something else', text: 'Still busy, or not known', color: 'var(--mark-muted)', uses: ['Downloading', 'WaitingForImport', 'Unknown'] },
]

export const useText: Record<TorrentUse, string> = {
  InUse: 'In use', PartlyInUse: 'Partly in use', NoLongerNeeded: 'No longer needed', NeverImported: 'Never imported', Downloading: 'Downloading', WaitingForImport: 'Waiting for import', Unknown: 'Not known',
}

export const groupOf = (use: TorrentUse) => useGroups.find((group) => group.uses.includes(use))!

export const describeRule = (rule: Pick<TrackerRule, 'minimumDays' | 'minimumRatio'>) =>
  rule.minimumDays <= 0 ? 'Can go right away' : `Can go after ${plural(rule.minimumDays, 'day')}${rule.minimumRatio ? ` or a ratio of ${rule.minimumRatio}` : ''}`

export interface TrackerRow {
  /** Null for torrents without a tracker. No rule is ever about those. */
  tracker: string | null
  rule: TrackerRule | null
  count: number
  sizeBytes: number
  /** What nothing needs anymore, whether it may go already or not. */
  unneededBytes: number
  ready: Torrent[]
}

/** Every tracker with its rule, also when it has no torrents at the moment. */
export function byTracker(torrents: Torrent[], rules: TrackerRule[]): TrackerRow[] {
  const names = new Set<string | null>([...rules.map((rule) => rule.tracker), ...torrents.map((torrent) => torrent.tracker)])
  return [...names]
    .map((tracker) => {
      const list = torrents.filter((torrent) => torrent.tracker === tracker)
      return {
        tracker,
        rule: rules.find((rule) => rule.tracker === tracker) ?? null,
        count: list.length,
        sizeBytes: list.reduce((sum, torrent) => sum + torrent.sizeBytes, 0),
        unneededBytes: list.reduce((sum, torrent) => sum + torrent.freesBytes, 0),
        ready: list.filter((torrent) => torrent.canGo),
      }
    })
    .sort((a, b) => b.sizeBytes - a.sizeBytes)
}
