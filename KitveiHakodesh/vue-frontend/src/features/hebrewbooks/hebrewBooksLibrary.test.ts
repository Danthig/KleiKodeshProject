import { describe, expect, it } from 'vitest'
import { buildHebrewBooksLibraryRows, type HebrewBooksLibraryBook } from './hebrewBooksLibrary'

const book = (id: number, title: string): HebrewBooksLibraryBook => ({
  id,
  title,
})

describe('buildHebrewBooksLibraryRows', () => {
  it('sorts Hebrew titles and groups them by their first Hebrew letter', () => {
    const rows = buildHebrewBooksLibraryRows([book(3, 'משנה תורה'), book(2, 'בראשית'), book(1, 'אורחות צדיקים')])

    expect(rows.filter((row) => row.kind === 'letter').map((row) => row.letter)).toEqual(['א', 'ב', 'מ'])
    expect(rows.filter((row) => row.kind === 'book').map((row) => row.book.title)).toEqual([
      'אורחות צדיקים',
      'בראשית',
      'משנה תורה',
    ])
  })

  it('keeps backend results even when their search match is not in the title', () => {
    const authorMatch = { ...book(1, 'ספר שאינו מכיל את מילות החיפוש'), author: 'בעל הספר' }
    const rows = buildHebrewBooksLibraryRows([authorMatch])

    expect(rows.filter((row) => row.kind === 'book').map((row) => row.book.title)).toEqual([
      'ספר שאינו מכיל את מילות החיפוש',
    ])
  })
})
