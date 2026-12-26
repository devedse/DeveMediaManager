import { describe, expect, it } from 'vitest'
import type { LibraryItem, Play } from '@/api'
import { formatAgo, formatEpisodes, formatSize, GB } from '@/format'
import { applyFilters, buildScales, countActive, NOBODY, noFilters, type Filters } from './filters'
import { buildYear, groupByTitle, heatLevel, WEEKS } from './viewing'

const now = new Date(2026, 5, 17, 12)
const daysAgo = (days: number) => new Date(2026, 5, 17 - days, 12).toISOString()

let nextId = 1
function item(values: Partial<LibraryItem>, watchedBy: Record<string, number> = {}): LibraryItem {
  const watchers = Object.entries(watchedBy).map(([user, days]) => ({ user, completed: 1, bestPercent: 100, lastWatchedAt: daysAgo(days), seasons: [] }))
  const latest = Math.min(...Object.values(watchedBy))
  return {
    id: nextId++, title: 'Title', sortTitle: 'title', year: 2000, sizeBytes: 10 * GB, addedAt: daysAgo(400), quality: null, status: null, path: null, server: 'Radarr',
    episodeCount: 0, episodeFileCount: 0, lastWatchedAt: watchers.length ? daysAgo(latest) : null, playCount: watchers.length, monthlyMinutes: [], seasons: [], watchers, requests: [], ...values,
  }
}

const requestedBy = (user: string) => ({ requests: [{ user, requestedAt: daysAgo(500) }] })

const items = [
  item({ title: 'Amélie', sizeBytes: 4 * GB, ...requestedBy('Kim') }, { Kim: 10, Sam: 700 }),
  item({ title: 'Big and forgotten', sizeBytes: 60 * GB, ...requestedBy('Sam') }, { Kim: 800 }),
  item({ title: 'Never watched', sizeBytes: 25 * GB }),
  item({ title: 'Brand new', sizeBytes: 30 * GB, addedAt: daysAgo(3) }),
]
const scales = buildScales(items, now)
const find = (filters: Partial<Filters>) => applyFilters(items, { ...noFilters(), ...filters }, scales)
const titles = (filters: Partial<Filters>) => find(filters).items.map((i) => i.title)

describe('filters', () => {
  it('show everything until something is chosen', () => {
    expect(find({}).items).toHaveLength(4)
    expect(find({}).sizeBytes).toBe(119 * GB)
    expect(countActive(noFilters())).toBe(0)
  })

  it('search without accents and in any order', () => {
    expect(titles({ search: 'amelie' })).toEqual(['Amélie'])
    expect(titles({ search: '2000 forgotten' })).toEqual(['Big and forgotten'])
  })

  it('count a title that was never watched as not watched for a long time', () => {
    const year = scales.idle.labels.indexOf('1 year')
    const never = scales.idle.labels.indexOf('Never')
    expect(titles({ idle: [year, never] })).toEqual(['Big and forgotten', 'Never watched', 'Brand new'])
    expect(titles({ idle: [never, never] })).toEqual(['Never watched', 'Brand new'])
    expect(titles({ idle: [year, never], age: [1, scales.age.labels.length - 1] })).toEqual(['Big and forgotten', 'Never watched'])
  })

  it('include the largest titles at the end of the size slider', () => {
    expect(scales.size.labels.at(-1)).toBe('50 GB+')
    expect(titles({ size: [scales.size.labels.indexOf('30 GB'), scales.size.labels.length - 1] })).toEqual(['Big and forgotten', 'Brand new'])
  })

  it('combine people and requests', () => {
    expect(titles({ watchedBy: ['Sam'] })).toEqual(['Amélie'])
    expect(titles({ notWatchedBy: ['Sam'] })).toHaveLength(3)
    expect(titles({ requestedBy: [NOBODY] })).toEqual(['Never watched', 'Brand new'])
    expect(titles({ requester: 'watched' })).toEqual(['Amélie'])
    expect(titles({ requester: 'not-watched' })).toEqual(['Big and forgotten'])
  })

  it('keep showing in the histogram what the slider itself hides', () => {
    const total = (counts: number[]) => counts.reduce((a, b) => a + b, 0)
    const { histograms, items: left } = find({ watchers: [0, 0] })
    expect(left).toHaveLength(2)
    expect(histograms.watchers).toEqual([2, 1, 1])
    expect(total(histograms.size)).toBe(2)
  })
})

const play = (values: Partial<Play>): Play => ({ itemId: 1, title: 'Show', season: 1, episode: 1, episodeTitle: null, user: 'Kim', at: daysAgo(0), minutes: 45, percent: 100, completed: true, ...values })

describe('viewing', () => {
  it('puts every play in the week it was watched', () => {
    const { weeks, people } = buildYear([play({}), play({ at: daysAgo(2) }), play({ at: daysAgo(3) }), play({ user: 'Sam', minutes: 500 }), play({ at: daysAgo(500) })], now)
    expect(weeks).toHaveLength(WEEKS)
    expect(weeks.at(-1)!.label).toBe('15 Jun – 21 Jun')
    expect(people.map((p) => p.user)).toEqual(['Sam', 'Kim'])
    expect(people[1]!.weeks.slice(-2).map((w) => w.plays.length)).toEqual([1, 2])
    expect(people[1]!.minutes).toBe(135)
  })

  it('gives more hours a brighter shade', () => {
    expect([0, 1, 60, 61, 500, 5000].map(heatLevel)).toEqual([0, 1, 1, 2, 4, 5])
  })

  it('sums up per title', () => {
    const [first, second] = groupByTitle([play({ itemId: null, title: 'Gone', minutes: 5 }), play({}), play({ episode: 2, user: 'Alex' }), play({ episode: 2 })])
    expect(first).toMatchObject({ title: 'Show', minutes: 135, users: ['Alex', 'Kim'], episodes: 'S1E1–E2', episodeCount: 2 })
    expect(second).toMatchObject({ title: 'Gone', itemId: null })
  })
})

describe('texts', () => {
  it('sizes', () => {
    expect([0, 500 * 2 ** 20, 1.55 * GB, 99.96 * GB, 1023 * GB, 3.42 * 1024 * GB].map(formatSize)).toEqual(['0 B', '500 MB', '1.6 GB', '100 GB', '1.0 TB', '3.4 TB'])
  })

  it('dates', () => {
    expect([0, 1, 5, 20, 100, 364, 366, 800].map((days) => formatAgo(daysAgo(days), now))).toEqual(['today', 'yesterday', '5 days ago', '2 weeks ago', '3 months ago', '11 months ago', '1 year ago', '2 years ago'])
  })

  it('episodes', () => {
    const list = [[2, 1], [1, 1], [1, 2], [1, 3], [1, 5]].map(([season, episode]) => ({ season: season!, episode: episode! }))
    expect(formatEpisodes(list)).toBe('S1E1–E3, S1E5, S2E1')
  })
})
