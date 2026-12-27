import { describe, expect, it } from 'vitest'
import type { Activity, ActivityStatus } from '@/api'
import { mergeNewest } from './merge'

const page = (ids: number[], hasMore = false, status: ActivityStatus = 'Succeeded') => ({ items: ids.map((id) => ({ id, status }) as Activity), hasMore })
const ids = ({ items }: { items: Activity[] }) => items.map(({ id }) => id)

describe('new activity', () => {
  it('comes on top, and what was loaded before stays', () => {
    const merged = mergeNewest(page([6, 5, 4, 3, 2], true), page([8, 7, 6], true))
    expect(ids(merged)).toEqual([8, 7, 6, 5, 4, 3, 2])
    expect(merged.hasMore).toBe(true)
  })

  it('knows whether there is more after the last one', () => {
    expect(mergeNewest(page([3, 2, 1]), page([4, 3, 2], true)).hasMore).toBe(false)
    expect(mergeNewest(page([3, 2, 1]), page([3, 2, 1])).hasMore).toBe(false)
    expect(mergeNewest(page([]), page([1])).hasMore).toBe(false)
  })

  it('shows how an entry is doing now', () => {
    expect(mergeNewest(page([2, 1], false, 'Running'), page([2, 1])).items.map(({ status }) => status)).toEqual(['Succeeded', 'Succeeded'])
  })

  it('leaves out what no longer matches the filter', () => {
    expect(ids(mergeNewest(page([3, 2, 1]), page([2])))).toEqual([2])
    expect(ids(mergeNewest(page([3, 2, 1]), page([])))).toEqual([])
    expect(ids(mergeNewest(page([5, 4, 3, 2, 1], true), page([5, 3], true)))).toEqual([5, 3, 2, 1])
  })

  it('finds an older entry that only matches now', () => {
    expect(ids(mergeNewest(page([3, 1]), page([3, 2, 1])))).toEqual([3, 2, 1])
  })

  it('starts over when more came in than fits on a page', () => {
    const merged = mergeNewest(page([3, 2, 1]), page([9, 8, 7], true))
    expect(ids(merged)).toEqual([9, 8, 7])
    expect(merged.hasMore).toBe(true)
  })
})
