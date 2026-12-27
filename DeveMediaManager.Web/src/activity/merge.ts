import type { Activity } from '@/api'

export interface ActivityPage {
  items: Activity[]
  hasMore: boolean
}

/**
 * What to show after the newest page was loaded again. That page decides for everything on it, because what finished
 * may no longer match the filter. The older ones that someone asked for are kept.
 */
export function mergeNewest(shown: ActivityPage, newest: ActivityPage): ActivityPage {
  const known = new Set(shown.items.map(({ id }) => id))
  // With nothing in common, there can be more in between. Starting over is better than a list with a gap.
  if (!newest.hasMore || !newest.items.some(({ id }) => known.has(id))) return newest
  const older = shown.items.filter(({ id }) => id < newest.items.at(-1)!.id)
  return older.length === 0 ? newest : { items: [...newest.items, ...older], hasMore: shown.hasMore }
}
