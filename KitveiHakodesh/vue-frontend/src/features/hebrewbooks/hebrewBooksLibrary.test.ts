import { describe, expect, it } from 'vitest'
import { buildHebrewBooksLibraryRows, type HebrewBooksLibraryBook } from './hebrewBooksLibrary'

const book = (id: number, title: string): HebrewBooksLibraryBook => ({
  id,
  title,
})

describe('buildHebrewBooksLibraryRows', () => {
  it('keeps backend global order and groups Hebrew and English titles', () => {
    const rows = buildHebrewBooksLibraryRows([
      book(1, 'אורחות צדיקים'),
      book(2, 'בראשית'),
      book(3, 'A Day Is A Thousand Years'),
      book(4, '1 - Chassidic Discourses'),
      book(5, 'Zohar'),
    ])

    expect(rows.filter((row) => row.kind === 'letter').map((row) => row.letter)).toEqual(['א', 'ב', 'A', 'C', 'Z'])
    expect(rows.filter((row) => row.kind === 'book').map((row) => row.book.title)).toEqual([
      'אורחות צדיקים',
      'בראשית',
      'A Day Is A Thousand Years',
      '1 - Chassidic Discourses',
      'Zohar',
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
