import { describe, expect, it } from 'vitest'
import { buildHebrewBooksLibraryRows, type HebrewBooksLibraryBook } from './hebrewBooksLibrary'

const book = (title: string): HebrewBooksLibraryBook => ({
  path: `C:\\books\\${title}.pdf`,
  fileName: `${title}.pdf`,
  title,
})

describe('buildHebrewBooksLibraryRows', () => {
  it('sorts Hebrew titles and groups them by their first Hebrew letter', () => {
    const rows = buildHebrewBooksLibraryRows([book('משנה תורה'), book('בראשית'), book('אורחות צדיקים')])

    expect(rows.filter((row) => row.kind === 'letter').map((row) => row.letter)).toEqual(['א', 'ב', 'מ'])
    expect(rows.filter((row) => row.kind === 'book').map((row) => row.book.title)).toEqual([
      'אורחות צדיקים',
      'בראשית',
      'משנה תורה',
    ])
  })

  it('filters without treating Hebrew vowel marks as different letters', () => {
    const rows = buildHebrewBooksLibraryRows([book('בְּרֵאשִׁית'), book('משנה תורה')], 'בראשית')

    expect(rows.filter((row) => row.kind === 'book').map((row) => row.book.title)).toEqual(['בְּרֵאשִׁית'])
  })
})
