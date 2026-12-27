import { describe, expect, it } from 'vitest'
import { nextTick, shallowRef } from 'vue'
import type { CheckedList } from '@/api'
import { explainHidden, splitProblem } from './problems'
import { useAutoQuestion } from './useAutoQuestion'

describe('the question whether something may go by itself', () => {
  const start = (seen: string[], isCurrent = true) => {
    const data = shallowRef<CheckedList & { items: { seen: string }[] }>({ isCurrent, items: seen.map((value) => ({ seen: value })) })
    const change = (values: string[], current = true) => (data.value = { isCurrent: current, items: values.map((value) => ({ seen: value })) })
    let reloads = 0
    const question = useAutoQuestion(data, async () => void reloads++, () => data.value.items)
    return { data, change, question, reloads: () => reloads }
  }

  it('agrees to what was shown, not to what came in while it was open', async () => {
    const { question, change } = start(['a', 'b'])
    question.ask()
    change(['a', 'b', 'c'])
    await nextTick()
    expect(question.items.value).toHaveLength(2)
    const agreed: string[][] = []
    await question.agree(async (confirmed) => !!agreed.push(confirmed))
    expect(agreed).toEqual([['a', 'b']])
    expect(question.isOpen.value).toBe(false)
  })

  it('shows the new list when the server refuses the old one', async () => {
    const { question, change, reloads } = start(['a'])
    question.ask()
    change(['a', 'c'])
    await question.agree(async () => false)
    expect(reloads()).toBe(1)
    expect(question.isOpen.value).toBe(true)
    expect(question.items.value.map((item) => item.seen)).toEqual(['a', 'c'])
  })

  it('waits for a check when a setting changed, and shows what that found', async () => {
    const { question, change } = start(['a'], false)
    question.ask()
    expect(question.isOld.value).toBe(true)
    expect(question.warning.value).toContain('Check again first')
    change(['d', 'e'])
    await nextTick()
    expect(question.isOld.value).toBe(false)
    expect(question.warning.value).toBe(false)
    expect(question.items.value.map((item) => item.seen)).toEqual(['d', 'e'])
  })
})

describe('what the app can not see of the library', () => {
  const recordings = { folder: '/media/recordings', because: 'NotAllowed', services: ['Plex'], titles: 12, libraries: ['Recordings'] } as const
  const explain = (change: Partial<Parameters<typeof explainHidden>[0]> = {}) => explainHidden({ ...recordings, services: ['Plex'], libraries: ['Recordings'], ...change })

  it('has a button instead of saying where to look', () => {
    expect(splitProblem("This app can't see 3 folders. See Settings, Folders.")).toEqual({ text: "This app can't see 3 folders.", isAboutFolders: true })
    expect(splitProblem('Radarr could not be reached.')).toEqual({ text: 'Radarr could not be reached.', isAboutFolders: false })
  })

  it('says for every reason what someone can do', () => {
    expect(explain()).toMatchObject({ title: '/media/recordings', what: 'Plex has 12 titles there, in the library Recordings.', reason: 'This app may not look in it.' })
    expect(explain().solution).toContain('permission to read')
    expect(explain({ because: 'NotThere' }).solution).toContain('When Plex gets it from another disk or volume')
    expect(explain({ because: 'NotFound' }).solution).toBe('When they are there, choose the folder of Plex below.')
  })

  it('names everyone who has something there', () => {
    expect(explain({ services: ['Plex', 'Radarr', 'Sonarr'], libraries: ['Recordings', 'Family'], titles: 1 }).what).toBe('Plex, Radarr and Sonarr have 1 title there, in the libraries Recordings and Family.')
    expect(explain({ services: [], titles: 0, libraries: [] }).what).toBe('No service knows what is in it.')
    expect(explain({ folder: null, because: 'NotFound' })).toMatchObject({ title: 'The files of Plex', what: 'Plex has 12 titles.' })
  })
})
