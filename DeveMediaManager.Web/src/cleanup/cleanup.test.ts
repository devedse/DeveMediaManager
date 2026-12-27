import { describe, expect, it } from 'vitest'
import { nextTick, shallowRef } from 'vue'
import type { CheckedList } from '@/api'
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
