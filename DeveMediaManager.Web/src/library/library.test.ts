import { describe, expect, it } from 'vitest'
import type { LibraryItem, Play } from '@/api'
import { formatAgo, formatDays, formatEpisodes, formatRatio, formatSize, GB } from '@/format'
import examples from './filter-examples.json'
import { applyFilters, countActive, describeUncertain, findUncertain, NOBODY, noFilters, NONE, positionOf, prepare, readFilters, sameFilters, valueAt, type Filters } from './filters'
import { describeHistory, describeNeverWatched } from './history'
import { readKept } from './rules'
import { buildYear, groupByTitle, heatLevel, WEEKS } from './viewing'

const now = new Date(2026, 5, 17, 12)
const daysAgo = (days: number) => new Date(2026, 5, 17 - days, 12).toISOString()

let nextId = 1
function item(values: Partial<LibraryItem>, watchedBy: Record<string, number> = {}): LibraryItem {
  const watchers = Object.entries(watchedBy).map(([user, days]) => ({ user, completed: 1, completedGone: 0, bestPercent: 100, onlyMarked: false, lastWatchedAt: daysAgo(days), seasons: [] }))
  const latest = Math.min(...Object.values(watchedBy))
  return {
    id: nextId, seen: `seen-${nextId++}`, title: 'Title', sortTitle: 'title', year: 2000, sizeBytes: 10 * GB, addedAt: daysAgo(400), newestEpisodeAt: null, lastAddedAt: values.addedAt === undefined ? daysAgo(400) : values.addedAt, quality: null, status: null, path: null, server: 'Radarr', library: null, monitored: true, genres: [], tags: [],
    languages: [], rating: null, runtimeMinutes: null, certification: null, studio: null, resolution: null, videoCodec: null, poster: null, tmdbId: null, tvdbId: null, imdbId: null, episodeCount: 0, episodeFileCount: 0,
    lastWatchedAt: watchers.length ? daysAgo(latest) : null, playCount: watchers.length, monthlyMinutes: [], seasons: [], watchers, requests: [], doubt: null, ...values,
  }
}

const requestedBy = (user: string) => ({ requests: [{ user, requestedAt: daysAgo(500), seasons: [] }] })

const items = [
  item({ title: 'Amélie', sizeBytes: 4 * GB, rating: 8.3, genres: ['Comedy', 'Romance'], ...requestedBy('Kim') }, { Kim: 10, Sam: 700 }),
  item({ title: 'Big and forgotten', sizeBytes: 60 * GB, rating: 5.1, genres: ['Action'], tags: ['keep'], ...requestedBy('Sam') }, { Kim: 800 }),
  item({ title: 'Never watched', sizeBytes: 25 * GB, addedAt: null }),
  item({ title: 'Brand new', sizeBytes: 30 * GB, addedAt: daysAgo(3) }),
]
const prepared = prepare('Movie', items, now)
const slider = (key: string) => prepared.sliders.find((s) => s.key === key)!
const find = (filters: Partial<Filters>) => applyFilters(prepared, { ...noFilters(), ...filters })
const titles = (filters: Partial<Filters>) => find(filters).items.map((i) => i.title)
const sum = (counts: number[]) => counts.reduce((a, b) => a + b, 0)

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
    expect(titles({ ranges: { idle: [365, null] } })).toEqual(['Big and forgotten', 'Never watched', 'Brand new'])
    expect(titles({ ranges: { idle: [900, null] } })).toEqual(['Never watched', 'Brand new'])
    expect(titles({ ranges: { idle: [365, 5000] } })).toEqual(['Big and forgotten'])
  })

  it('leave out what is not known, but only when it is asked for', () => {
    expect(titles({ ranges: { age: [30, null] } })).toEqual(['Amélie', 'Big and forgotten'])
    expect(titles({ ranges: { rating: [null, 6] } })).toEqual(['Big and forgotten'])
  })

  it('use exact values', () => {
    expect(titles({ ranges: { size: [25, 30] } })).toEqual(['Never watched', 'Brand new'])
    expect(titles({ ranges: { size: [25.1, null] } })).toEqual(['Big and forgotten', 'Brand new'])
  })

  it('combine people and requests', () => {
    expect(titles({ choices: { watchedBy: ['Sam'] } })).toEqual(['Amélie'])
    expect(titles({ choices: { notWatchedBy: ['Sam'] } })).toHaveLength(3)
    expect(titles({ choices: { requestedBy: [NOBODY] } })).toEqual(['Never watched', 'Brand new'])
    expect(titles({ requester: 'watched' })).toEqual(['Amélie'])
    expect(titles({ requester: 'not-watched' })).toEqual(['Big and forgotten'])
  })

  it('choose by genre and tag', () => {
    expect(titles({ choices: { genre: ['Romance', 'Action'] } })).toEqual(['Amélie', 'Big and forgotten'])
    expect(titles({ choices: { tag: [NONE] } })).toHaveLength(3)
    expect(titles({ choices: { notTag: ['keep'] } })).toHaveLength(3)
    expect(prepared.choices.find((c) => c.key === 'tag')!.options).toEqual([NONE, 'keep'])
  })

  it('keep showing in the chart what the slider itself hides', () => {
    const { histograms, items: left } = find({ ranges: { watchers: [0, 0] } })
    expect(left).toHaveLength(2)
    expect(histograms.watchers).toEqual([2, 1, 1])
    expect(sum(histograms.size!)).toBe(2)
    expect(histograms.idle!.at(-1)).toBe(2)
  })

  it('survive being stored, and ignore what makes no sense', () => {
    const filters: Filters = { search: 'x', requester: 'watched', ranges: { size: [20, null] }, choices: { watchedBy: ['Kim'] } }
    expect(readFilters(JSON.parse(JSON.stringify(filters)), 'Movie')).toEqual(filters)
    expect(countActive(filters)).toBe(4)
    for (const nonsense of [null, 5, [], { ranges: { size: [null, null], idle: 'x', gone: [1, 2] }, choices: { genre: 3, episodes: [] } }]) expect(readFilters(nonsense, 'Movie')).toEqual(noFilters())
    expect(readFilters({ ranges: { episodes: [1, 2] } }, 'Movie')).toEqual(noFilters())
  })
})

interface Example {
  title: string
  year?: number
  gigabytes: number
  added?: number
  newest?: number
  watched?: Record<string, number>
  requestedBy?: string[]
  rating?: number
  runtime?: number
  resolution?: number
  quality?: string
  codec?: string
  studio?: string
  certification?: string
  status?: string
  monitored?: boolean
  genres?: string[]
  tags?: string[]
  languages?: string[]
  library?: string | null
  doubt?: LibraryItem['doubt']
  server: string
}

describe('the examples that the server has to agree with', () => {
  const today = new Date(examples.now)
  const ago = (days: number) => new Date(today.getTime() - days * 86_400_000).toISOString()
  const read = (list: unknown) => (list as Example[]).map((e) => ({
    ...item({
      title: e.title, year: e.year ?? null, sizeBytes: e.gigabytes * GB, addedAt: e.added === undefined ? null : ago(e.added), rating: e.rating ?? null, runtimeMinutes: e.runtime ?? null, resolution: e.resolution ?? null,
      quality: e.quality ?? null, videoCodec: e.codec ?? null, studio: e.studio ?? null, certification: e.certification ?? null, status: e.status ?? null, monitored: e.monitored ?? null,
      genres: e.genres ?? [], tags: e.tags ?? [], languages: e.languages ?? [], library: e.library ?? null, server: e.server, doubt: e.doubt ?? null, requests: (e.requestedBy ?? []).map((user) => ({ user, requestedAt: ago(500), seasons: [] })),
    }),
    lastWatchedAt: e.watched ? ago(Math.min(...Object.values(e.watched))) : null,
    watchers: Object.entries(e.watched ?? {}).map(([user, days]) => ({ user, completed: 1, completedGone: 0, bestPercent: 100, onlyMarked: false, lastWatchedAt: ago(days), seasons: [] })),
  }))
  // For a series the newest of both counts, and nothing when that of the episodes isn't known.
  const series = read(examples.seriesItems).map((show, i) => {
    const { added, newest } = examples.seriesItems[i]!
    return { ...show, lastAddedAt: newest === undefined ? null : ago(Math.min(added, newest)) }
  })
  const cases = [
    ...examples.examples.map((example) => ({ ...example, kind: 'Movie' as const, all: prepare('Movie', read(examples.items), today) })),
    ...examples.seriesExamples.map((example) => ({ ...example, kind: 'Series' as const, all: prepare('Series', series, today) })),
  ]

  for (const { kind, all, ...example } of cases) {
    it(example.name, () => {
      const filters = readFilters(example.filters, kind)
      const found = applyFilters(all, filters).items
      expect(found.map((i) => i.title)).toEqual(example.finds)
      if (example.uncertain) expect(findUncertain(found, filters, examples.historyStartsAt, today).map((i) => i.title)).toEqual(example.uncertain)
    })
  }
})

describe('titles that only go by hand', () => {
  const [old, lost] = [item({}), item({ doubt: 'LostByManager' })]
  const [one, two] = [item({ doubt: 'NotInServer' }), item({ doubt: 'NotInServer' })]

  it('are described with a line for every reason', () => {
    expect(describeUncertain([old, one, two, lost], 'Movie', 9)).toEqual([
      '1 movie was here before the watch history starts, so nobody knows whether it was watched.',
      "2 movies can't be found in Plex, so it isn't known whether someone watched them.",
      "1 movie is in Plex, but Radarr can't find the files and may download it again.",
    ])
    expect(describeUncertain([item({ doubt: 'LoosePlays' })], 'Series', 4)).toEqual(["1 series has the same name as something that was watched, and it isn't clear whether that was it."])
  })

  it('are all of them when nothing else is found', () => {
    expect(describeUncertain([one, two], 'Series', 2)).toEqual(["All of these can't be found in Plex, so it isn't known whether someone watched them."])
    expect(describeUncertain([one], 'Series', 1)).toEqual(["This series can't be found in Plex, so it isn't known whether someone watched it."])
    expect(describeUncertain([], 'Movie', 3)).toEqual([])
  })
})

describe('rules', () => {
  it('know when the filters really changed', () => {
    const filters: Filters = { search: 'a', requester: 'any', ranges: { size: [1, null], age: [30, null] }, choices: { genre: ['Drama', 'Action'] } }
    expect(sameFilters(filters, { search: 'a ', requester: 'any', ranges: { age: [30, null], size: [1, null] }, choices: { genre: ['Action', 'Drama'], tag: [] } })).toBe(true)
    expect(sameFilters(filters, { ...filters, ranges: { size: [1, 2], age: [30, null] } })).toBe(false)
    expect(sameFilters(filters, { ...filters, choices: { genre: ['Drama'] } })).toBe(false)
  })

  it('leave out what is excluded from them, or from everything', () => {
    const [one, two] = [items[0]!, items[1]!]
    const entry = (ruleId: number, ...itemIds: number[]) => ({ id: 1, ruleId, itemIds, title: '', keptBy: 'demo', keptAt: '' })
    const { isKept, isKeptFrom } = readKept([entry(0, one.id), entry(5, two.id), entry(0)])
    expect([isKept(one), isKept(two)]).toEqual([true, false])
    expect([isKeptFrom(one, 5), isKeptFrom(two, 5), isKeptFrom(two, 6)]).toEqual([true, true, false])
  })
})

describe('sliders', () => {
  it('say what they are about for a series', () => {
    const titleOf = (kind: 'Movie' | 'Series') => prepare(kind, items, now).sliders.find((s) => s.key === 'age')!.title
    expect([titleOf('Movie'), titleOf('Series')]).toEqual(['Added', 'Newest episode'])
  })

  it('end at the first point past everything in the library', () => {
    expect(slider('size').points.at(-1)).toBe(60)
    expect(slider('idle').points.slice(-2)).toEqual([913, Infinity])
    expect(find({}).histograms.size).toHaveLength(slider('size').points.length - 1)
  })

  it('go to the same place for the same value', () => {
    for (const [key, values] of [['size', [0, 0.5, 7, 33, 60]], ['idle', [0, 45, 400, 913]], ['rating', [0, 6.3, 10]], ['watchers', [0, 1, 2]]] as const) {
      for (const value of values) expect(valueAt(slider(key), positionOf(slider(key), value))).toBeCloseTo(value, 5)
    }
  })

  it('move in small steps between two points', () => {
    const start = positionOf(slider('size'), 40)
    expect([0.1, 0.2, 0.5].map((step) => valueAt(slider('size'), start + step))).toEqual([41, 42, 45])
  })
})

const play = (values: Partial<Play>): Play => ({ itemId: 1, title: 'Show', season: 1, episode: 1, episodeTitle: null, user: 'Kim', at: daysAgo(0), minutes: 45, percent: 100, completed: true, counts: true, isMarked: false, ...values })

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
  it('never show a ratio that a torrent did not get to', () => {
    expect([1.999, 2, 0.29, 1.1, 0].map(formatRatio)).toEqual(['1.99', '2.00', '0.29', '1.10', '0.00'])
    expect(formatRatio(null)).toBeNull()
  })

  it('say when a server does not know who watched something', () => {
    const start = new Date(2025, 2, 1).toISOString()
    expect(describeHistory({ historyStartsAt: start, withoutHistory: [] })).toMatch(/^The watch history starts on .*2025\.$/)
    expect(describeHistory({ historyStartsAt: null, withoutHistory: [] })).toBeNull()
    expect(describeHistory({ historyStartsAt: start, withoutHistory: ['Cabin'] })).toBe("Cabin has no watch history, so it isn't known what was watched there.")
    expect(describeHistory({ historyStartsAt: null, withoutHistory: ['Attic', 'Cabin'] })).toContain('Attic and Cabin have no watch history')
    expect(describeNeverWatched(3, [{ historyStartsAt: start, withoutHistory: [] }, { historyStartsAt: null, withoutHistory: [] }])).toMatch(/^3 titles, since /)
    expect(describeNeverWatched(1, [{ historyStartsAt: start, withoutHistory: ['Cabin'] }])).toBe('1 title, as far as is known')
    expect(describeNeverWatched(0, [])).toBe('0 titles')
  })

  it('sizes', () => {
    expect([0, 500 * 2 ** 20, 1.55 * GB, 99.96 * GB, 1023 * GB, 3.42 * 1024 * GB].map(formatSize)).toEqual(['0 B', '500 MB', '1.6 GB', '100 GB', '1.0 TB', '3.4 TB'])
  })

  it('dates', () => {
    expect([0, 1, 5, 20, 100, 364, 366, 800].map((days) => formatAgo(daysAgo(days), now))).toEqual(['today', 'yesterday', '5 days ago', '2 weeks ago', '3 months ago', '11 months ago', '1 year ago', '2 years ago'])
  })

  it('days', () => {
    expect([1, 10, 21, 30, 45, 183, 365, 548, 731, 913, 1000].map(formatDays)).toEqual(['1 day', '10 days', '3 weeks', '1 month', '45 days', '6 months', '1 year', '18 months', '2 years', '2.5 years', '1,000 days'])
  })

  it('episodes', () => {
    const list = [[2, 1], [1, 1], [1, 2], [1, 3], [1, 5]].map(([season, episode]) => ({ season: season!, episode: episode! }))
    expect(formatEpisodes(list)).toBe('S1E1–E3, S1E5, S2E1')
  })
})
