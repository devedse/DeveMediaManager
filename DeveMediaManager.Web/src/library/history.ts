import type { Library } from '@/api'
import { formatDate, plural } from '@/format'

type History = Pick<Library, 'historyStartsAt' | 'withoutHistory'>

/** From when on it is known who watched something. Null when nobody ever watched anything. */
export function describeHistory({ historyStartsAt, withoutHistory }: History) {
  if (withoutHistory.length > 0) return `${withoutHistory.join(' and ')} ${withoutHistory.length === 1 ? 'has' : 'have'} no watch history, so it is unknown what was watched there.`
  return historyStartsAt ? `The watch history starts on ${formatDate(historyStartsAt)}.` : null
}

/** How sure it is that so many titles were never watched. */
export function describeNeverWatched(count: number, histories: History[]) {
  if (histories.some((history) => history.withoutHistory.length > 0)) return `${plural(count, 'title')}, but the watch history is incomplete`
  const start = histories.map((history) => history.historyStartsAt).filter((date) => date !== null).sort()[0]
  return plural(count, 'title') + (start ? `, since ${formatDate(start)}` : '')
}
