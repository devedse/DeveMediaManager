import { computed, type Ref } from 'vue'
import { usePreference } from './state'

type Value = number | string

export interface ListColumn<T> {
  key: string
  title: string
  /** The first one has none: it takes what is left. */
  width?: number
  align: 'start' | 'end'
  value: (item: T) => Value
  /** What it says in the line below the name, on a screen where the column doesn't fit. */
  text?: (item: T) => string | null
}

export interface SortItem {
  key: string
  order: 'asc' | 'desc'
}

const compare = (a: Value, b: Value) => (typeof a === 'number' ? a - (b as number) : a.localeCompare(b as string))

export const selectColumn = { key: 'data-table-select', title: '', width: 44, sortable: false }

/** The height of a row. A tall one also has a line for the columns that don't fit, so there are still two lines to say why it is in the list. */
export const rowHeight = (isTall = false) => (isTall ? 92 : 72)

/** How high a list with this many rows is, with its titles and with room for what covers the last rows while some are selected. */
export const rowsStyle = (count: number, isSelecting = false, isTall = false) => ({ '--rows': `${58 + Math.max(2, count) * rowHeight(isTall) + (isSelecting ? 84 : 0)}px` })

/**
 * The columns of a list, in the order of how much they matter. The ones that don't fit disappear from the end, and what
 * they say comes below the name. So nothing is cut off, and there is nothing to scroll sideways for.
 */
export function useColumns<T>(name: string, first: SortItem, width: Readonly<Ref<number>>, columns: () => ListColumn<T>[], items: () => T[], canSelect = false) {
  const all = computed(columns)
  const sortBy = usePreference<SortItem[]>(`sort.${name}`, [first])
  const shown = computed(() => {
    const [title, ...others] = all.value
    let room = width.value - 2 - (canSelect ? selectColumn.width : 0) - Math.min(360, Math.max(190, width.value * 0.42))
    const fitting = others.filter((column, i) => (room -= column.width!) >= 0 || i === 0)
    return [title!, ...fitting]
  })
  const hidden = computed(() => all.value.filter((column) => !shown.value.includes(column)))
  const sorted = computed(() => {
    const { key, order } = sortBy.value[0] ?? first
    const column = all.value.find((entry) => entry.key === key) ?? all.value[0]!
    return items().toSorted((a, b) => compare(column.value(a), column.value(b)) * (order === 'asc' ? 1 : -1))
  })
  return {
    sortBy,
    sorted,
    all,
    headers: computed(() => [...(canSelect ? [selectColumn] : []), ...shown.value.map(({ key, title, width: size, align }) => ({ key, title, width: size, align }))]),
    /** They are sorted already, also by a column that isn't in the table. */
    keepOrder: computed(() => Object.fromEntries(all.value.map((column) => [column.key, () => 0]))),
    isHidden: (key: string) => hidden.value.some((column) => column.key === key),
    hasHidden: computed(() => hidden.value.length > 0),
    /** What the columns say that didn't fit. */
    describe: (item: T) => hidden.value.map((column) => column.text?.(item)).filter(Boolean).join(' · '),
  }
}
