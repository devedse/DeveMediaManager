import type { KeptTitle, LibraryItem } from '@/api'
import type { Filters } from './filters'

/** Stands for every rule, and for removing by hand. */
export const EVERY_RULE = 0

/** Says for each title whether it is excluded: from everything, or only from one rule. */
export function readKept(kept: KeptTitle[]) {
  const everywhere = new Set(kept.filter((entry) => entry.ruleId === EVERY_RULE).flatMap((entry) => entry.itemIds))
  const perRule = new Set(kept.flatMap((entry) => entry.itemIds.map((id) => `${entry.ruleId} ${id}`)))
  return { isKept: (item: LibraryItem) => everywhere.has(item.id), isKeptFrom: (item: LibraryItem, ruleId: number) => everywhere.has(item.id) || perRule.has(`${ruleId} ${item.id}`) }
}

export interface Suggestion {
  name: string
  text: string
  filters: Partial<Filters>
}

/** Something to start with. All of them leave alone what came in recently. */
export const suggestions: Suggestion[] = [
  { name: 'Not watched for a year', text: 'Not watched in the last year, and added over 6 months ago.', filters: { ranges: { idle: [365, null], age: [183, null] } } },
  { name: 'Never watched', text: 'Never watched by anyone, and added over 6 months ago.', filters: { ranges: { watchers: [0, 0], age: [183, null] } } },
  { name: 'Requested, but not watched', text: 'Never watched by the person who requested it, and added over 3 months ago.', filters: { requester: 'not-watched', ranges: { age: [91, null] } } },
  { name: 'Large and not watched recently', text: 'Over 40 GB, and not watched in the last 6 months.', filters: { ranges: { size: [40, null], idle: [183, null], age: [183, null] } } },
]
