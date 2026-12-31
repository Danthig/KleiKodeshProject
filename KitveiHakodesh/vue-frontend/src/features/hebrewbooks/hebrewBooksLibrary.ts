export interface HebrewBooksLibraryBook {
  id: number
  title: string
}

export type HebrewBooksLibraryRow<T extends HebrewBooksLibraryBook = HebrewBooksLibraryBook> =
  | { kind: 'letter'; key: string; letter: string }
  | { kind: 'book'; key: string; book: T }

function withoutMarks(value: string): string {
  return value.normalize('NFD').replace(/\p{M}/gu, '')
}

function initialOf(title: string): string {
  return withoutMarks(title).match(/[א-ת]/u)?.[0] ?? '#'
}

export function buildHebrewBooksLibraryRows<T extends HebrewBooksLibraryBook>(
  books: readonly T[],
): HebrewBooksLibraryRow<T>[] {
  const sorted = books
    .slice()
    .sort((a, b) => a.title.localeCompare(b.title, 'he', { sensitivity: 'base' }) || a.id - b.id)

  const rows: HebrewBooksLibraryRow<T>[] = []
  let previousLetter = ''
  for (const book of sorted) {
    const letter = initialOf(book.title)
    if (letter !== previousLetter) {
      rows.push({ kind: 'letter', key: `letter:${letter}`, letter })
      previousLetter = letter
    }
    rows.push({ kind: 'book', key: String(book.id), book })
  }
  return rows
}
