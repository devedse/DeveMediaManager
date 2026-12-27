const dateFormat = new Intl.DateTimeFormat('en-GB', { day: 'numeric', month: 'short', year: 'numeric' })
const shortDateFormat = new Intl.DateTimeFormat('en-GB', { day: 'numeric', month: 'short' })
const timeFormat = new Intl.DateTimeFormat('en-GB', { hour: '2-digit', minute: '2-digit' })
const numberFormat = new Intl.NumberFormat('en-US')

export const DAY = 86_400_000
export const GB = 2 ** 30

export function formatSize(bytes: number) {
  const units = ['B', 'KB', 'MB', 'GB', 'TB', 'PB']
  let value = Math.abs(bytes)
  let unit = 0
  while (value >= 999.5 && unit < units.length - 1) {
    value /= 1024
    unit++
  }
  return `${bytes < 0 ? '-' : ''}${value.toFixed(unit < 3 || value >= 99.95 ? 0 : 1)} ${units[unit]}`
}

export const formatNumber = (value: number) => numberFormat.format(value)
export const formatDate = (date: string | Date) => dateFormat.format(new Date(date))
export const formatShortDate = (date: string | Date) => shortDateFormat.format(new Date(date))
export const formatTime = (date: string | Date) => timeFormat.format(new Date(date))

export function plural(count: number, one: string, many = `${one}s`) {
  return `${formatNumber(count)} ${count === 1 ? one : many}`
}

export function formatDuration(minutes: number) {
  if (minutes < 60) return `${Math.round(minutes)} min`
  const hours = minutes / 60
  return `${hours < 10 ? hours.toFixed(1).replace('.0', '') : formatNumber(Math.round(hours))} h`
}

const DAYS_PER_MONTH = 365.25 / 12
export const monthsToDays = (months: number) => Math.round(months * DAYS_PER_MONTH)

/** A number of days in the largest unit that fits: 10 days, 3 weeks, 6 months, 2.5 years. */
export function formatDays(days: number) {
  if (days >= 14 && days < 60 && days % 7 === 0) return plural(days / 7, 'week')
  const months = Math.round(days / DAYS_PER_MONTH)
  if (months < 1 || Math.abs(monthsToDays(months) - days) > 1) return plural(days, 'day')
  return months >= 12 && months % 6 === 0 && months !== 18 ? plural(months / 12, 'year') : plural(months, 'month')
}

export function formatRuntime(minutes: number) {
  return minutes < 60 ? `${minutes} min` : `${Math.floor(minutes / 60)} h${minutes % 60 ? ` ${minutes % 60} min` : ''}`
}

/** Midnight of the day in local time, as a number that can be compared across daylight saving time. */
export function dayNumber(date: string | Date) {
  const local = new Date(date)
  return Date.UTC(local.getFullYear(), local.getMonth(), local.getDate()) / DAY
}

export function formatAgo(date: string | Date, now = new Date()) {
  const days = dayNumber(now) - dayNumber(date)
  if (days <= 0) return 'today'
  if (days === 1) return 'yesterday'
  if (days < 14) return `${days} days ago`
  if (days < 60) return `${Math.floor(days / 7)} weeks ago`
  if (days < 365) return `${Math.floor(days / 30.44)} months ago`
  const years = Math.floor(days / 365.25) || 1
  return `${plural(years, 'year')} ago`
}

/** For a narrow column: 6 mo ago. */
export const formatShortAgo = (date: string | Date, now = new Date()) => formatAgo(date, now).replace(/months?/, 'mo').replace(/weeks?/, 'wk').replace(/years?/, 'yr')

export function formatAgoWithTime(date: string | Date, now = new Date()) {
  const minutes = Math.floor((now.getTime() - new Date(date).getTime()) / 60_000)
  if (minutes < 1) return 'just now'
  if (minutes < 60) return `${minutes} min ago`
  if (minutes < 12 * 60) return `${Math.floor(minutes / 60)} h ago`
  return formatAgo(date, now)
}

/** Consecutive episodes as ranges: S1E1–E4, S1E6, S2E1. */
export function formatEpisodes(episodes: { season: number | null; episode: number | null }[]) {
  const sorted = episodes
    .filter((e): e is { season: number; episode: number } => e.season !== null && e.episode !== null)
    .sort((a, b) => a.season - b.season || a.episode - b.episode)
  const ranges: { season: number; from: number; to: number }[] = []
  for (const { season, episode } of sorted) {
    const last = ranges.at(-1)
    if (last && last.season === season && episode <= last.to + 1) last.to = episode
    else ranges.push({ season, from: episode, to: episode })
  }
  return ranges.map((r) => `S${r.season}E${r.from}${r.to > r.from ? `–E${r.to}` : ''}`).join(', ')
}

/** Rounded down, so it never looks as if a torrent got to what its tracker asks for while it didn't. */
export const formatRatio = (ratio: number | null | undefined) => (ratio == null ? null : (Math.floor(ratio * 100 + 1e-6) / 100).toFixed(2))
