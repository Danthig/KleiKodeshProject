export interface HebrewBooksLibraryBook {
  id: number
  title: string
  author?: string
}

type HebrewBooksLibraryBookWithGroup<T extends HebrewBooksLibraryBook> = T & {
  groupBooks?: readonly T[]
}

export type HebrewBooksLibraryRow<T extends HebrewBooksLibraryBook = HebrewBooksLibraryBook> =
  | { kind: 'letter'; key: string; letter: string }
  | { kind: 'book'; key: string; book: T; group: readonly T[]; displayTitle: string }
  | { kind: 'edition'; key: string; book: T; groupKey: string }

function withoutMarks(value: string): string {
  return value.normalize('NFD').replace(/\p{M}/gu, '')
}

function initialOf(title: string): string {
  const initial = withoutMarks(title).match(/[א-תA-Za-z]/u)?.[0]
  if (!initial) return '#'
  if (/[A-Za-z]/u.test(initial)) return initial.toUpperCase()
  return ({ ך: 'כ', ם: 'מ', ן: 'נ', ף: 'פ', ץ: 'צ' } as Record<string, string>)[initial] ?? initial
}

function groupTitle(title: string): string {
  const trimmed = title.trim()
  const issueMarker = trimmed.toLocaleLowerCase('he').indexOf(' no.')
  return issueMarker > 0 ? trimmed.slice(0, issueMarker).trimEnd() : trimmed
}

function groupKey(book: HebrewBooksLibraryBook): string | null {
  const title = groupTitle(book.title).toLocaleLowerCase('he')
  const author = book.author?.trim().toLocaleLowerCase('he') ?? ''
  return title && author ? JSON.stringify([title, author]) : null
}

export function groupKeyForArrow(
  row: HebrewBooksLibraryRow | undefined,
  key: string,
  expandedGroups: ReadonlySet<string>,
): string | null {
  if (row?.kind !== 'book' || row.group.length < 2) return null
  const expanded = expandedGroups.has(row.key)
  if (key === 'ArrowLeft' && !expanded) return row.key
  if (key === 'ArrowRight' && expanded) return row.key
  return null
}

export function buildHebrewBooksLibraryRows<T extends HebrewBooksLibraryBook>(
  books: readonly HebrewBooksLibraryBookWithGroup<T>[],
  expandedGroups: ReadonlySet<string> = new Set(),
): HebrewBooksLibraryRow<T>[] {
  const rows: HebrewBooksLibraryRow<T>[] = []
  const allBooks: T[] = []
  const seenIds = new Set<number>()
  for (const book of books) {
    for (const groupedBook of book.groupBooks?.length ? book.groupBooks : [book]) {
      if (seenIds.has(groupedBook.id)) continue
      seenIds.add(groupedBook.id)
      allBooks.push(groupedBook)
    }
  }

  const groups = new Map<string, T[]>()
  for (const book of allBooks) {
    const key = groupKey(book)
    if (!key) continue
    const group = groups.get(key)
    if (group) group.push(book)
    else groups.set(key, [book])
  }

  const orderedGroups = new Map<string, T[]>()
  for (const book of allBooks) {
    const key = groupKey(book)
    if (!key || orderedGroups.has(key)) continue
    orderedGroups.set(key, groups.get(key)!)
  }

  let previousLetter = ''
  for (const book of allBooks) {
    const key = groupKey(book)
    if (key && orderedGroups.get(key)?.[0] !== book) continue
    const letter = initialOf(book.title)
    if (letter !== previousLetter) {
      rows.push({ kind: 'letter', key: `letter:${letter}`, letter })
      previousLetter = letter
    }
    const group = key ? orderedGroups.get(key)! : [book]
    const rowKey = key ?? String(book.id)
    rows.push({
      kind: 'book',
      key: rowKey,
      book,
      group,
      displayTitle: key && group.length > 1 ? groupTitle(book.title) : book.title,
    })
    if (key && group.length > 1 && expandedGroups.has(key)) {
      for (const edition of group.slice(1)) {
        rows.push({ kind: 'edition', key: String(edition.id), book: edition, groupKey: key })
      }
    }
  }
  return rows
}
