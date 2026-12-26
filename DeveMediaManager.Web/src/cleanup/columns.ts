const compare = (a: number | string, b: number | string) => (typeof a === 'number' ? a - (b as number) : a.localeCompare(b as string))

/** A column of the tables under "Clean up". The first one, without a width, takes what is left. */
export function column<T>(key: string, title: string, width: number | null, value: (item: T) => number | string, align: 'start' | 'end' = 'start') {
  return { key, title, width: width ?? undefined, minWidth: width ?? 260, align, value, sort: compare }
}

export const selectColumn = { key: 'data-table-select', title: '', width: 44, sortable: false }
