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

  it('groups same-title books by the same author and reveals each edition in order', () => {
    const first = { ...book(1, 'ספר לדוגמה'), author: 'מחבר לדוגמה', printingYear: 'תרפ״א' }
    const differentAuthor = { ...book(2, 'ספר לדוגמה'), author: 'מחבר אחר' }
    const second = { ...book(3, 'ספר לדוגמה'), author: ' מחבר לדוגמה ', printingYear: 'תרצ״א' }
    const key = JSON.stringify(['ספר לדוגמה', 'מחבר לדוגמה'])

    const collapsed = buildHebrewBooksLibraryRows([first, differentAuthor, second])
    const group = collapsed.find((row) => row.kind === 'book' && row.key === key)
    expect(group?.kind === 'book' ? group.group.map((entry) => entry.id) : []).toEqual([1, 3])
    expect(collapsed.filter((row) => row.kind === 'book').map((row) => row.book.id)).toEqual([1, 2])

    const expanded = buildHebrewBooksLibraryRows([first, differentAuthor, second], new Set([key]))
    expect(expanded.filter((row) => row.kind === 'edition').map((row) => row.book.id)).toEqual([3])
  })

  it('does not group books without an author', () => {
    const rows = buildHebrewBooksLibraryRows([
      book(1, 'ספר ללא מחבר'),
      book(2, 'ספר ללא מחבר'),
    ])

    expect(rows.filter((row) => row.kind === 'book')).toHaveLength(2)
  })

  it('uses complete catalog groups supplied with a paged result', () => {
    const first = { ...book(1, 'ספר לדוגמה'), author: 'מחבר לדוגמה' }
    const second = { ...book(99, 'ספר לדוגמה'), author: 'מחבר לדוגמה' }
    const rows = buildHebrewBooksLibraryRows([{ ...first, groupBooks: [first, second] }])

    expect(rows.filter((row) => row.kind === 'book')).toHaveLength(1)
    const group = rows.find((row) => row.kind === 'book')
    expect(group?.kind === 'book' ? group.group.map((entry) => entry.id) : []).toEqual([1, 99])
  })
})
