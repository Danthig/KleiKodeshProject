export interface HebrewBooksLibraryBook {
  path: string
  fileName: string
  title: string
}

export type HebrewBooksLibraryRow =
  | { kind: 'letter'; key: string; letter: string }
  | { kind: 'book'; key: string; book: HebrewBooksLibraryBook }

function withoutMarks(value: string): string {
  return value.normalize('NFD').replace(/\p{M}/gu, '')
}

function initialOf(title: string): string {
  return withoutMarks(title).match(/[א-ת]/u)?.[0] ?? '#'
}

export function buildHebrewBooksLibraryRows(
  books: readonly HebrewBooksLibraryBook[],
  query = '',
): HebrewBooksLibraryRow[] {
  const term = withoutMarks(query.trim().toLocaleLowerCase())
  const filtered = books
    .filter((book) => !term || withoutMarks(book.title.toLocaleLowerCase()).includes(term))
    .slice()
    .sort((a, b) => a.title.localeCompare(b.title, 'he', { sensitivity: 'base' }) || a.path.localeCompare(b.path))

  const rows: HebrewBooksLibraryRow[] = []
  let previousLetter = ''
  for (const book of filtered) {
    const letter = initialOf(book.title)
    if (letter !== previousLetter) {
      rows.push({ kind: 'letter', key: `letter:${letter}`, letter })
      previousLetter = letter
    }
    rows.push({ kind: 'book', key: book.path.toLowerCase(), book })
  }
  return rows
}
