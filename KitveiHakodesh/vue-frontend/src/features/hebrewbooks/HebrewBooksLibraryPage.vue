<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, ref, watch } from 'vue'
import { storeToRefs } from 'pinia'
import { WindowedScroller, type WindowedScrollerApi } from 'vue-windowed-scroller'
import { IconSearch20Regular, IconFolderOpen20Regular, IconArrowDownload20Regular } from '@iconify-prerendered/vue-fluent'
import { useI18n } from 'vue-i18n'
import InputSpinner from '@/components/InputSpinner.vue'
import LoadingAnimation from '@/components/LoadingAnimation.vue'
import MessageBanner from '@/components/MessageBanner.vue'
import PdfReaderView from '@/features/pdf-reader/PdfReaderView.vue'
import { useHostInfiniteScroll } from '@/composables/useHostInfiniteScroll'
import { useInputListNavigation } from '@/composables/useInputListNavigation'
import HebrewBooksListItem from './HebrewBooksListItem.vue'
import { useSettingsStore } from '@/stores/settingsStore'
import { disposeLocalFileHost, fetchHbPdfUrl, hbBrowse, hbSearch, openOfflineHbPdf, pickFolder, revealHbLocalFile } from '@/webview-host/bridge'
import type { HebrewBook } from './hebrewBooksCatalog'
import { buildHebrewBooksLibraryRows, groupKeyForArrow } from './hebrewBooksLibrary'

const PAGE_SIZE = 100
const SEARCH_LIMIT = 200
const HEBREW_LETTERS = Array.from('אבגדהוזחטיכלמנסעפצקרשת')

const { t } = useI18n()
const { hebrewBooksLocalFolder } = storeToRefs(useSettingsStore())
const books = ref<HebrewBook[]>([])
const query = ref('')
const selectedBook = ref<HebrewBook | null>(null)
const expandedGroups = ref(new Set<string>())
const viewerUrl = ref<string | null>(null)
const viewerPath = ref('')
const loadError = ref('')
const openError = ref('')
const loading = ref(false)
const opening = ref(false)
const downloading = ref(false)
const choosingFolder = ref(false)
const folder = computed(() => hebrewBooksLocalFolder.value.trim())
const rows = computed(() => buildHebrewBooksLibraryRows(books.value, expandedGroups.value))
const bookRows = computed(() =>
  rows.value.flatMap((row, rowIndex) =>
    row.kind === 'book' || row.kind === 'edition' ? [{ row, rowIndex, book: row.book }] : [],
  ),
)
const pageCursors = ref<Array<number | null>>([null])
const pageLengths = ref<number[]>([])
const nextRank = ref<number | null>(null)
const isSearching = computed(() => !!query.value.trim())
const pageNumber = computed(() => Math.floor((pageCursors.value[pageCursors.value.length - 1] ?? 0) / PAGE_SIZE) + 1)
const scroller = ref<WindowedScrollerApi | null>(null)
const scrollerElement = computed(() => scroller.value?.scrollerElement ?? null)

let requestGeneration = 0
let openGeneration = 0
let searchTimer: ReturnType<typeof setTimeout> | undefined
let servedPath: string | null = null

function releaseServedFile(path: string | null) {
  if (path) void nextTick(() => disposeLocalFileHost(path))
}

async function scrollToFirstRow() {
  await nextTick()
  if (rows.value.length) void scroller.value?.scrollToIndex(0, { align: 'start' })
}

async function loadBrowsePage(afterRank: number | null, append = false): Promise<boolean> {
  const mine = ++requestGeneration
  loading.value = true
  loadError.value = ''
  try {
    const result = await hbBrowse(afterRank, folder.value || undefined, PAGE_SIZE)
    if (mine !== requestGeneration) return false
    if (result.error) throw new Error(result.error)
    const pageBooks = (result.books ?? []) as HebrewBook[]
    books.value = append ? [...books.value, ...pageBooks] : pageBooks
    nextRank.value = result.nextRank ?? null
    if (append) {
      pageCursors.value = [...pageCursors.value, afterRank]
      pageLengths.value = [...pageLengths.value, pageBooks.length]
    } else {
      pageCursors.value = [afterRank]
      pageLengths.value = [pageBooks.length]
      expandedGroups.value = new Set()
      activeIndex.value = -1
      await scrollToFirstRow()
    }
    return true
  } catch (error) {
    if (mine !== requestGeneration) return false
    loadError.value = error instanceof Error ? error.message : String(error)
    console.error('[hebrewbooks-library] could not browse the HebrewBooks catalog', error)
    return false
  } finally {
    if (mine === requestGeneration) loading.value = false
  }
}

async function searchCatalog(term: string) {
  const mine = ++requestGeneration
  loading.value = true
  loadError.value = ''
  nextRank.value = null
  pageCursors.value = [null]
  pageLengths.value = []
  expandedGroups.value = new Set()
  activeIndex.value = -1
  try {
    const result = await hbSearch(term, folder.value || undefined, SEARCH_LIMIT)
    if (mine !== requestGeneration) return
    if (result.error) throw new Error(result.error)
    if (result.superseded) return
    books.value = (result.books ?? []) as HebrewBook[]
    await scrollToFirstRow()
  } catch (error) {
    if (mine !== requestGeneration) return
    loadError.value = error instanceof Error ? error.message : String(error)
    console.error(`[hebrewbooks-library] could not search for ${term}`, error)
  } finally {
    if (mine === requestGeneration) loading.value = false
  }
}

watch(folder, () => {
  if (query.value.trim()) void searchCatalog(query.value.trim())
  else void loadBrowsePage(null)
}, { immediate: true })

watch(query, (term) => {
  if (searchTimer) clearTimeout(searchTimer)
  if (!term.trim()) {
    void loadBrowsePage(null)
    return
  }
  searchTimer = setTimeout(() => void searchCatalog(term.trim()), 250)
})

async function nextPage(jumpToPage = false) {
  if (nextRank.value === null || loading.value || isSearching.value) return
  const cursor = nextRank.value
  const firstNewBookIndex = books.value.length
  if (!await loadBrowsePage(cursor, true) || !jumpToPage) return
  const firstNewBook = books.value[firstNewBookIndex]
  const rowIndex = firstNewBook
    ? rows.value.findIndex((row) => (row.kind === 'book' || row.kind === 'edition') && row.book.id === firstNewBook.id)
    : -1
  if (rowIndex >= 0) {
    await nextTick()
    void scroller.value?.scrollToIndex(rowIndex, { align: 'start' })
  }
}

async function previousPage() {
  if (loading.value || isSearching.value) return
  if (pageCursors.value.length < 2) {
    const cursor = pageCursors.value[0]
    if (cursor == null || cursor <= 0) return
    const previousCursor = Math.max(0, cursor - PAGE_SIZE)
    if (await loadBrowsePage(previousCursor, false)) nextRank.value = cursor
    return
  }
  const cursor = pageCursors.value[pageCursors.value.length - 1] ?? null
  const removedCount = pageLengths.value[pageLengths.value.length - 1] ?? 0
  pageCursors.value = pageCursors.value.slice(0, -1)
  pageLengths.value = pageLengths.value.slice(0, -1)
  books.value = books.value.slice(0, Math.max(0, books.value.length - removedCount))
  nextRank.value = cursor
  activeIndex.value = -1
  const previousPageStart = books.value.length - (pageLengths.value[pageLengths.value.length - 1] ?? books.value.length)
  const firstBook = books.value[previousPageStart]
  const rowIndex = firstBook
    ? rows.value.findIndex((row) => (row.kind === 'book' || row.kind === 'edition') && row.book.id === firstBook.id)
    : -1
  if (rowIndex >= 0) {
    await nextTick()
    void scroller.value?.scrollToIndex(rowIndex, { align: 'start' })
  }
}

function clearReader() {
  ++openGeneration
  const previousPath = servedPath
  servedPath = null
  selectedBook.value = null
  viewerUrl.value = null
  viewerPath.value = ''
  openError.value = ''
  opening.value = false
  downloading.value = false
  releaseServedFile(previousPath)
}

async function chooseFolder() {
  if (choosingFolder.value) return
  choosingFolder.value = true
  try {
    const picked = await pickFolder(t('hebrewBooks.storage.pickTitle'))
    if (picked) hebrewBooksLocalFolder.value = picked
  } finally {
    choosingFolder.value = false
  }
}

async function openBook(book: HebrewBook) {
  if (selectedBook.value?.id === book.id && (viewerUrl.value || opening.value || !book.hasLocalFile)) return

  const mine = ++openGeneration
  const previousPath = servedPath
  servedPath = null
  viewerUrl.value = null
  viewerPath.value = ''
  selectedBook.value = book
  openError.value = ''
  opening.value = book.hasLocalFile === true
  downloading.value = false

  await nextTick()
  releaseServedFile(previousPath)
  if (!book.hasLocalFile) return

  try {
    const opened = await openOfflineHbPdf(String(book.id), folder.value || undefined)
    if (mine !== openGeneration) {
      releaseServedFile(opened?.path ?? null)
      return
    }
    if (!opened) {
      book.hasLocalFile = false
      return
    }
    servedPath = opened.path ?? null
    viewerPath.value = opened.path ?? ''
    viewerUrl.value = opened.url
  } catch (error) {
    if (mine !== openGeneration) return
    openError.value = error instanceof Error ? error.message : String(error)
    console.error(`[hebrewbooks-library] could not open offline book ${book.id}`, error)
  } finally {
    if (mine === openGeneration) opening.value = false
  }
}

const { activeIndex, onKeydown: onListKeydown } = useInputListNavigation({
  getCount: () => bookRows.value.length,
  onActivate: (index) => {
    const book = bookRows.value[index]?.book
    if (book) selectBook(book)
  },
  scrollIntoView: (index) => {
    const rowIndex = bookRows.value[index]?.rowIndex
    if (rowIndex != null) scroller.value?.revealIndex(rowIndex, { landMounted: true })
  },
  getFirstVisible: () => {
    const firstVisible = scroller.value?.readFirstVisible(0, true)?.index
    if (firstVisible == null) return undefined
    const index = bookRows.value.findIndex((entry) => entry.rowIndex >= firstVisible)
    return index >= 0 ? index : undefined
  },
})

function onKeydown(event: KeyboardEvent): boolean {
  if (!event.altKey && !event.ctrlKey && !event.metaKey && !event.shiftKey) {
    const activeRow = bookRows.value[activeIndex.value]?.row
    const key = groupKeyForArrow(activeRow, event.code, expandedGroups.value)
    if (key) {
      event.preventDefault()
      toggleGroup(key)
      return true
    }
  }
  return onListKeydown(event)
}

watch(activeIndex, (index) => {
  const book = index < 0 ? undefined : bookRows.value[index]?.book
  if (book) void openBook(book)
})

watch(bookRows, () => {
  const selectedId = selectedBook.value?.id
  const index = selectedId == null ? -1 : bookRows.value.findIndex((entry) => entry.book.id === selectedId)
  activeIndex.value = index
})

function selectBook(book: HebrewBook) {
  const index = bookRows.value.findIndex((entry) => entry.book.id === book.id)
  if (index >= 0) activeIndex.value = index
  void openBook(book)
}

function toggleGroup(key: string) {
  const next = new Set(expandedGroups.value)
  if (next.has(key)) next.delete(key)
  else next.add(key)
  expandedGroups.value = next
}

function letterRowIndex(letter: string): number {
  return rows.value.findIndex((row) => row.kind === 'letter' && row.letter === letter)
}

async function jumpToLetter(letter: string) {
  if (loading.value) return
  const targetOrder = HEBREW_LETTERS.indexOf(letter)
  if (targetOrder < 0) return

  if (!isSearching.value) {
    const mine = ++requestGeneration
    loading.value = true
    loadError.value = ''
    try {
      const result = await hbBrowse(null, folder.value || undefined, PAGE_SIZE, letter)
      if (mine !== requestGeneration) return
      if (result.error) throw new Error(result.error)
      if (result.startRank == null) return

      books.value = (result.books ?? []) as HebrewBook[]
      nextRank.value = result.nextRank ?? null
      pageCursors.value = [result.startRank - 1]
      pageLengths.value = [books.value.length]
      expandedGroups.value = new Set()
      activeIndex.value = -1
    } catch (error) {
      if (mine !== requestGeneration) return
      loadError.value = error instanceof Error ? error.message : String(error)
      console.error('[hebrewbooks-library] could not jump to a catalog letter', error)
      return
    } finally {
      if (mine === requestGeneration) loading.value = false
    }
  }

  const exactIndex = letterRowIndex(letter)
  const laterIndex = rows.value.findIndex((row) =>
    row.kind === 'letter' && HEBREW_LETTERS.indexOf(row.letter) >= targetOrder,
  )
  const firstLetterIndex = rows.value.findIndex((row) => row.kind === 'letter')
  const rowIndex = exactIndex >= 0
    ? exactIndex
    : laterIndex >= 0
      ? laterIndex
      : isSearching.value
        ? -1
        : firstLetterIndex
  if (rowIndex >= 0) {
    await nextTick()
    void scroller.value?.scrollToIndex(rowIndex, { align: 'start' })
  }
}

useHostInfiniteScroll(scrollerElement, () => nextPage(), {
  distance: 80,
  canLoadMore: () => nextRank.value !== null && !loading.value && !isSearching.value,
})

async function downloadSelectedBook() {
  const book = selectedBook.value
  if (!book || book.hasLocalFile || downloading.value) return

  const mine = ++openGeneration
  const previousPath = servedPath
  servedPath = null
  viewerUrl.value = null
  viewerPath.value = ''
  openError.value = ''
  opening.value = true
  downloading.value = true
  releaseServedFile(previousPath)

  try {
    const result = await fetchHbPdfUrl(String(book.id), folder.value || undefined, navigator.onLine)
    if (mine !== openGeneration) {
      if (result.url) releaseServedFile(result.path ?? null)
      return
    }

    if (!result.url) {
      openError.value = result.notFound
        ? t('hebrewBooks.error.notOnServer')
        : result.noInternet
          ? t('hebrewBooks.error.noInternet')
          : result.error || t('hebrewBooks.error.downloadFailed')
      return
    }
    book.hasLocalFile = true
    servedPath = result.path ?? null
    viewerPath.value = result.path ?? ''
    viewerUrl.value = result.url
  } catch (error) {
    if (mine !== openGeneration) return
    openError.value = error instanceof Error ? error.message : String(error)
    console.error(`[hebrewbooks-library] could not download book ${book.id}`, error)
  } finally {
    if (mine === openGeneration) {
      opening.value = false
      downloading.value = false
    }
  }
}

function revealBookInFolder(book: HebrewBook) {
  if (!folder.value) return
  void revealHbLocalFile(String(book.id), folder.value).then((result) => {
    if (result.error || result.notFound) {
      console.error(`[hebrewbooks-library] could not reveal local book ${book.id}`, result)
    }
  }).catch((error) => {
    console.error(`[hebrewbooks-library] could not reveal local book ${book.id}`, error)
  })
}

async function downloadBook(book: HebrewBook) {
  if (selectedBook.value?.id !== book.id) {
    await openBook(book)
    if (selectedBook.value?.id !== book.id) return
  }
  await downloadSelectedBook()
}

onBeforeUnmount(() => {
  ++requestGeneration
  ++openGeneration
  if (searchTimer) clearTimeout(searchTimer)
  releaseServedFile(servedPath)
  servedPath = null
})
</script>

<template>
  <div class="hb-library-page">
    <header class="hb-library-header">
      <div class="hb-library-heading">
        <h1>{{ $t('hebrewBooks.library.title') }}</h1>
        <span v-if="folder" class="hb-library-folder" :title="folder"><bdi dir="ltr">{{ folder }}</bdi></span>
      </div>
      <button type="button" class="hb-library-choose" :disabled="choosingFolder" @click="chooseFolder">
        <IconFolderOpen20Regular />
        {{ $t('hebrewBooks.library.chooseFolder') }}
      </button>
    </header>

    <main class="hb-library-layout">
      <section class="hb-library-list" :aria-label="$t('hebrewBooks.library.listLabel')">
        <div class="hb-library-search">
          <IconSearch20Regular class="hb-library-search-icon" />
          <input
            v-model="query"
            type="search"
            :placeholder="$t('hebrewBooks.library.searchPlaceholder')"
            :aria-label="$t('hebrewBooks.library.searchPlaceholder')"
            @keydown="onKeydown"
          />
          <InputSpinner :active="loading" />
        </div>
        <div class="hb-library-count">
          {{ $t('hebrewBooks.library.count', { n: books.length.toLocaleString() }) }}
        </div>
        <MessageBanner
          v-if="loadError"
          class="hb-library-error"
          :message="$t('hebrewBooks.library.loadFailed')"
          :details="loadError"
          severity="error"
          :dismissible="false"
        />
        <LoadingAnimation v-else-if="loading && !books.length" />
        <div v-else-if="!loading && !books.length" class="hb-library-state">
          {{ isSearching ? $t('hebrewBooks.library.noMatches') : $t('hebrewBooks.library.empty') }}
        </div>
        <div v-else class="hb-library-scroll-area">
          <nav class="hb-library-alphabet" :aria-label="$t('hebrewBooks.library.lettersLabel')">
            <button
              v-for="letter in HEBREW_LETTERS"
              :key="letter"
              type="button"
              :disabled="loading"
              :aria-label="$t('hebrewBooks.library.jumpToLetter', { letter })"
              :title="$t('hebrewBooks.library.jumpToLetter', { letter })"
              @click="jumpToLetter(letter)"
            >
              {{ letter }}
            </button>
          </nav>
          <WindowedScroller
            ref="scroller"
            :count="rows.length"
            :row-source-version="rows"
            class="hb-library-scroller"
            tabindex="0"
            @keydown="onKeydown"
          >
            <template #row="{ index }">
              <div v-if="rows[index]?.kind === 'letter'" class="hb-library-letter">
                {{ rows[index]?.letter === '#' ? $t('hebrewBooks.library.other') : rows[index]?.letter }}
              </div>
              <HebrewBooksListItem
                v-else-if="rows[index]?.kind === 'book'"
                :book="rows[index]!.book"
                :display-title="rows[index]!.displayTitle"
                :focused="selectedBook?.id === rows[index]?.book.id || bookRows[activeIndex]?.book.id === rows[index]?.book.id"
                :has-local-file="rows[index]!.book.hasLocalFile"
                :downloading="downloading && selectedBook?.id === rows[index]?.book.id"
                :group-count="rows[index]!.group.length"
                :group-expanded="expandedGroups.has(rows[index]!.key)"
                :group-key="rows[index]!.key"
                @book-clicked="selectBook"
                @group-toggle="toggleGroup"
                @download-clicked="downloadBook"
                @reveal-clicked="revealBookInFolder"
              />
              <HebrewBooksListItem
                v-else-if="rows[index]?.kind === 'edition'"
                :book="rows[index]!.book"
                :focused="selectedBook?.id === rows[index]?.book.id || bookRows[activeIndex]?.book.id === rows[index]?.book.id"
                :has-local-file="rows[index]!.book.hasLocalFile"
                :downloading="downloading && selectedBook?.id === rows[index]?.book.id"
                group-child
                @book-clicked="selectBook"
                @download-clicked="downloadBook"
                @reveal-clicked="revealBookInFolder"
              />
            </template>
          </WindowedScroller>
        </div>
        <nav v-if="!isSearching && !loadError" class="hb-library-pages" :aria-label="$t('hebrewBooks.library.pagination')">
          <button type="button" :disabled="pageNumber === 1 || loading" @click="previousPage">
            {{ $t('hebrewBooks.library.previous') }}
          </button>
          <span>{{ $t('hebrewBooks.library.page', { n: pageNumber }) }}</span>
          <button type="button" :disabled="nextRank === null || loading" @click="nextPage(true)">
            {{ $t('hebrewBooks.library.next') }}
          </button>
        </nav>
      </section>

      <section class="hb-library-reader" :aria-label="$t('hebrewBooks.library.readerLabel')">
        <div v-if="!selectedBook" class="hb-library-reader-state">{{ $t('hebrewBooks.library.selectBook') }}</div>
        <div v-else class="hb-library-reader-content">
          <header class="hb-library-book-heading">
            <strong>{{ selectedBook.title }}</strong>
            <span v-if="selectedBook.author">{{ selectedBook.author }}</span>
          </header>
          <LoadingAnimation v-if="opening" />
          <PdfReaderView
            v-else-if="viewerUrl"
            :key="selectedBook.id"
            :url="viewerUrl"
            :file-name="`${selectedBook.id}.pdf`"
            :file-path="viewerPath"
          />
          <div v-else-if="!selectedBook.hasLocalFile" class="hb-library-reader-state">
            <MessageBanner
              v-if="openError"
              class="hb-library-reader-error"
              :message="$t('hebrewBooks.library.openFailed')"
              :details="openError"
              severity="error"
              :dismissible="false"
            />
            <p>{{ $t('hebrewBooks.library.notOffline') }}</p>
            <button type="button" class="hb-library-download" :disabled="downloading" @click="downloadSelectedBook">
              <IconArrowDownload20Regular />
              {{ downloading ? $t('hebrewBooks.library.downloading') : $t('hebrewBooks.library.download') }}
            </button>
          </div>
          <MessageBanner
            v-else-if="openError"
            class="hb-library-reader-error"
            :message="$t('hebrewBooks.library.openFailed')"
            :details="openError"
            severity="error"
            :dismissible="false"
          />
        </div>
      </section>
    </main>
  </div>
</template>

<style scoped>
.hb-library-page {
  display: flex;
  flex-direction: column;
  width: 100%;
  height: 100%;
  min-height: 0;
  color: var(--text-primary);
}

.hb-library-header {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 12px;
  padding: 10px 16px;
  border-bottom: 1px solid var(--border-color);
}

.hb-library-heading {
  display: flex;
  flex-direction: column;
  min-width: 0;
  gap: 2px;
}

.hb-library-heading h1 {
  margin: 0;
  font-size: 16px;
  font-weight: 600;
}

.hb-library-folder {
  overflow: hidden;
  color: var(--text-secondary);
  font-size: 11px;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.hb-library-choose,
.hb-library-pages button,
.hb-library-download {
  display: inline-flex;
  flex: none;
  align-items: center;
  justify-content: center;
  gap: 6px;
  min-height: 30px;
  padding: 4px 10px;
  border: 1px solid var(--border-color);
  border-radius: 5px;
  background: var(--control-bg);
  color: var(--text-primary);
  font: inherit;
  font-size: 12px;
  cursor: pointer;
}

.hb-library-choose:hover,
.hb-library-pages button:hover:not(:disabled),
.hb-library-download:hover:not(:disabled) {
  border-color: var(--accent-color);
}

.hb-library-choose:disabled,
.hb-library-pages button:disabled,
.hb-library-download:disabled {
  opacity: 0.6;
  cursor: default;
}

.hb-library-layout {
  display: grid;
  flex: 1;
  grid-template-columns: minmax(220px, 1fr) minmax(0, 2fr);
  min-height: 0;
  direction: rtl;
}

.hb-library-list {
  display: flex;
  flex-direction: column;
  min-width: 0;
  min-height: 0;
  overflow: hidden;
  border-inline-start: 1px solid var(--border-color);
}

.hb-library-search {
  display: flex;
  align-items: center;
  gap: 8px;
  margin: 10px 10px 4px;
  padding: 0 8px;
  min-height: 34px;
  border: 1px solid var(--border-color);
  border-radius: 5px;
  color: var(--text-secondary);
}

.hb-library-search-icon {
  flex: none;
}

.hb-library-search input {
  flex: 1;
  width: 0;
  border: 0;
  outline: 0;
  background: transparent;
  color: var(--text-primary);
  font: inherit;
  font-size: 12px;
}

.hb-library-count {
  padding: 2px 12px 6px;
  color: var(--text-secondary);
  font-size: 11px;
}

.hb-library-scroller {
  flex: 1;
  min-width: 0;
  min-height: 0;
  overflow: hidden;
}

.hb-library-scroll-area {
  display: flex;
  flex: 1;
  min-height: 0;
  overflow: hidden;
}

.hb-library-alphabet {
  display: flex;
  flex: none;
  flex-direction: column;
  align-items: center;
  justify-content: space-around;
  width: 20px;
  min-height: 0;
  overflow-y: auto;
  border-inline-start: 1px solid var(--border-color);
}

.hb-library-alphabet button {
  flex: 1;
  min-height: 10px;
  width: 100%;
  padding: 0;
  border: 0;
  background: transparent;
  color: var(--text-secondary);
  font: inherit;
  font-size: 9px;
  line-height: 1;
  cursor: pointer;
}

.hb-library-alphabet button:hover:not(:disabled) {
  background: var(--hover-bg);
  color: var(--text-primary);
}

.hb-library-alphabet button:disabled {
  opacity: 0.55;
  cursor: default;
}

.hb-library-letter {
  padding: 7px 12px 3px;
  border-bottom: 1px solid var(--border-color);
  color: var(--text-secondary);
  font-size: 12px;
  font-weight: 700;
}

.hb-library-state,
.hb-library-reader-state {
  display: flex;
  flex-direction: column;
  align-items: center;
  justify-content: center;
  gap: 12px;
  min-height: 0;
  padding: 24px;
  color: var(--text-secondary);
  font-size: 13px;
  text-align: center;
}

.hb-library-state {
  flex: 1;
}

.hb-library-pages {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 8px;
  padding: 8px 10px;
  border-top: 1px solid var(--border-color);
  color: var(--text-secondary);
  font-size: 11px;
}

.hb-library-reader {
  position: relative;
  min-width: 0;
  min-height: 0;
  overflow: hidden;
  direction: ltr;
}

.hb-library-reader-content {
  display: flex;
  flex-direction: column;
  width: 100%;
  height: 100%;
  min-height: 0;
}

.hb-library-reader-content > :deep(.pdf-reader) {
  flex: 1;
  min-height: 0;
}

.hb-library-book-heading {
  display: flex;
  flex-direction: column;
  gap: 3px;
  padding: 8px 12px;
  border-bottom: 1px solid var(--border-color);
  color: var(--text-primary);
  direction: rtl;
  text-align: start;
}

.hb-library-book-heading strong {
  overflow: hidden;
  font-size: 13px;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.hb-library-book-heading span {
  color: var(--text-secondary);
  font-size: 11px;
}

.hb-library-reader-state {
  height: 100%;
}

.hb-library-reader-error {
  margin: 10px;
}

@media (max-width: 720px) {
  .hb-library-layout {
    grid-template-columns: minmax(0, 1fr);
    grid-template-rows: minmax(180px, 1fr) minmax(0, 2fr);
  }

  .hb-library-list {
    border-inline-start: 0;
    border-bottom: 1px solid var(--border-color);
  }
}
</style>
