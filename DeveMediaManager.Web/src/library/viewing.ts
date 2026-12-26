import type { Play } from '@/api'
import { DAY, dayNumber, formatEpisodes, formatShortDate } from '@/format'

export const WEEKS = 53

/** Upper limits in minutes of the shades in the heatmap; anything above the last one gets the brightest shade. */
export const HEAT_LIMITS = [60, 180, 360, 600]

export const heatLevel = (minutes: number) => (minutes <= 0 ? 0 : 1 + HEAT_LIMITS.filter((limit) => minutes > limit).length)

export interface Week {
  label: string
  /** The name of the month, for the first week that starts in it. */
  month: string | null
}

export interface PersonYear {
  user: string
  minutes: number
  weeks: { minutes: number; plays: Play[] }[]
}

/** Divides the plays of the last year over people and weeks. The last week is the current one. */
export function buildYear(plays: Play[], now: Date): { weeks: Week[]; people: PersonYear[] } {
  const today = dayNumber(now)
  const daysSinceMonday = (now.getDay() + 6) % 7
  const firstMonday = today - daysSinceMonday - (WEEKS - 1) * 7

  let previousMonth = -1
  const weeks = Array.from({ length: WEEKS }, (_, i): Week => {
    const monday = asLocalDate(firstMonday + i * 7)
    const isNewMonth = monday.getMonth() !== previousMonth && (i > 0 || monday.getDate() <= 14)
    previousMonth = monday.getMonth()
    return {
      label: `${formatShortDate(monday)} – ${formatShortDate(asLocalDate(firstMonday + i * 7 + 6))}`,
      month: isNewMonth ? monday.toLocaleDateString('en-GB', { month: 'short' }) : null,
    }
  })

  const people = new Map<string, PersonYear>()
  for (const play of plays) {
    const week = Math.floor((dayNumber(play.at) - firstMonday) / 7)
    if (week < 0 || week >= WEEKS) continue
    let person = people.get(play.user)
    if (!person) people.set(play.user, (person = { user: play.user, minutes: 0, weeks: weeks.map(() => ({ minutes: 0, plays: [] })) }))
    const minutes = Math.max(1, play.minutes)
    person.minutes += minutes
    person.weeks[week]!.minutes += minutes
    person.weeks[week]!.plays.push(play)
  }

  return { weeks, people: [...people.values()].sort((a, b) => b.minutes - a.minutes) }
}

export interface WatchedTitle {
  key: string
  itemId: number | null
  title: string
  minutes: number
  users: string[]
  episodes: string
  episodeCount: number
  first: string
  last: string
}

/** Sums up plays per title, the most watched one first. */
export function groupByTitle(plays: Play[]): WatchedTitle[] {
  const groups = new Map<string, Play[]>()
  for (const play of plays) {
    const key = play.itemId === null ? play.title : `#${play.itemId}`
    const group = groups.get(key)
    if (group) group.push(play)
    else groups.set(key, [play])
  }

  return [...groups].map(([key, group]) => ({
    key,
    itemId: group[0]!.itemId,
    title: group[0]!.title,
    minutes: group.reduce((sum, play) => sum + Math.max(1, play.minutes), 0),
    users: [...new Set(group.map((play) => play.user))].sort((a, b) => a.localeCompare(b)),
    episodes: formatEpisodes(group),
    episodeCount: new Set(group.filter((play) => play.episode !== null).map((play) => `${play.season}-${play.episode}`)).size,
    first: group.reduce((first, play) => (play.at < first ? play.at : first), group[0]!.at),
    last: group.reduce((last, play) => (play.at > last ? play.at : last), group[0]!.at),
  })).sort((a, b) => b.minutes - a.minutes)
}

/** The day of a day number, at noon so no time zone or daylight saving time can shift it. */
function asLocalDate(day: number) {
  const date = new Date(day * DAY)
  return new Date(date.getUTCFullYear(), date.getUTCMonth(), date.getUTCDate(), 12)
}
