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
  const initial = withoutMarks(title).match(/[א-תA-Za-z]/u)?.[0]
  if (!initial) return '#'
  return /[A-Za-z]/u.test(initial) ? initial.toUpperCase() : initial
}

export function buildHebrewBooksLibraryRows<T extends HebrewBooksLibraryBook>(
  books: readonly T[],
): HebrewBooksLibraryRow<T>[] {
  const rows: HebrewBooksLibraryRow<T>[] = []
  let previousLetter = ''
  for (const book of books) {
    const letter = initialOf(book.title)
    if (letter !== previousLetter) {
      rows.push({ kind: 'letter', key: `letter:${letter}`, letter })
      previousLetter = letter
    }
    rows.push({ kind: 'book', key: String(book.id), book })
  }
  return rows
}
