import { describe, expect, it } from 'vitest'
import { nextTick, shallowRef } from 'vue'
import type { CheckedList, HiddenFolder } from '@/api'
import { groupHidden, splitProblem } from './problems'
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
  const folder = (change: Partial<HiddenFolder> = {}): HiddenFolder => ({ folder: '/media/recordings', because: 'NotAllowed', services: ['Plex'], titles: 12, libraries: ['Recordings'], ...change })

  it('has a button instead of saying where to look', () => {
    expect(splitProblem('Unable to see 3 folders. Check Settings > Folders.')).toEqual({ parts: ['Unable to see 3 folders.'], isAboutFolders: true })
    expect(splitProblem('Radarr is unavailable.')).toEqual({ parts: ['Radarr is unavailable.'], isAboutFolders: false })
  })

  it('keeps a path in one piece', () => {
    expect(splitProblem('2 folders are empty, such as /media/a and /media/b.c. Check them.').parts).toEqual(['2 folders are empty, such as ', '/media/a', ' and ', '/media/b.c', '. Check them.'])
    expect(splitProblem('No permission to read /media/a, but Plex has 2 titles there.').parts[1]).toBe('/media/a')
  })

  it('says once what is wrong with folders that have the same problem', () => {
    const groups = groupHidden([folder({ because: 'Empty', titles: 2479 }), folder({ folder: '/media/family', because: 'Empty', titles: 1, libraries: ['Family', 'Trips'] }), folder({ folder: '/media/closed' })])
    expect(groups.map((group) => group.title)).toEqual(['No permission to read this folder', 'These folders are empty inside the container'])
    expect(groups[1]!.folders).toEqual([{ name: '/media/recordings', detail: '2,479 titles in Plex (Recordings)' }, { name: '/media/family', detail: '1 title in Plex (Family and Trips)' }])
    expect(groups[1]!.solution).toContain('Check the volumes of Plex and add the same ones to this container.')
  })

  it('names everyone who has something there', () => {
    const [group] = groupHidden([folder({ because: 'NotThere', services: ['Plex', 'Radarr', 'Sonarr'], libraries: [] })])
    expect(group).toMatchObject({ title: "This folder doesn't exist in the media folder", folders: [{ detail: '12 titles in Plex, Radarr and Sonarr' }] })
    expect(groupHidden([folder({ services: [], titles: 0, libraries: [] })])[0]!.folders[0]!.detail).toBe('Not used by any service')
    expect(groupHidden([folder({ folder: null, because: 'NotFound' })])[0]).toMatchObject({ title: 'Unable to find the files of Plex', folders: [{ name: 'All folders' }] })
  })
})
