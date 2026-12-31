<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, ref, watch } from 'vue'
import { storeToRefs } from 'pinia'
import { WindowedScroller } from 'vue-windowed-scroller'
import { IconSearch20Regular, IconFolderOpen20Regular, IconArrowDownload20Regular } from '@iconify-prerendered/vue-fluent'
import { useI18n } from 'vue-i18n'
import InputSpinner from '@/components/InputSpinner.vue'
import LoadingAnimation from '@/components/LoadingAnimation.vue'
import MessageBanner from '@/components/MessageBanner.vue'
import PdfReaderView from '@/features/pdf-reader/PdfReaderView.vue'
import { useSettingsStore } from '@/stores/settingsStore'
import { disposeLocalFileHost, fetchHbPdfUrl, hbBrowse, hbSearch, openOfflineHbPdf, pickFolder } from '@/webview-host/bridge'
import type { HebrewBook } from './hebrewBooksCatalog'
import { buildHebrewBooksLibraryRows } from './hebrewBooksLibrary'

const PAGE_SIZE = 100
const SEARCH_LIMIT = 200

const { t } = useI18n()
const { hebrewBooksLocalFolder } = storeToRefs(useSettingsStore())
const books = ref<HebrewBook[]>([])
const query = ref('')
const selectedBook = ref<HebrewBook | null>(null)
const viewerUrl = ref<string | null>(null)
const viewerPath = ref('')
const loadError = ref('')
const openError = ref('')
const loading = ref(false)
const opening = ref(false)
const downloading = ref(false)
const choosingFolder = ref(false)
const folder = computed(() => hebrewBooksLocalFolder.value.trim())
const rows = computed(() => buildHebrewBooksLibraryRows(books.value))
const pageCursors = ref<Array<number | null>>([null])
const nextRank = ref<number | null>(null)
const isSearching = computed(() => !!query.value.trim())
const pageNumber = computed(() => pageCursors.value.length)

let requestGeneration = 0
let openGeneration = 0
let searchTimer: ReturnType<typeof setTimeout> | undefined
let servedPath: string | null = null

function releaseServedFile(path: string | null) {
  if (path) void nextTick(() => disposeLocalFileHost(path))
}

async function loadBrowsePage(afterRank: number | null, cursors: Array<number | null> = [null]) {
  const mine = ++requestGeneration
  loading.value = true
  loadError.value = ''
  try {
    const result = await hbBrowse(afterRank, folder.value || undefined, PAGE_SIZE)
    if (mine !== requestGeneration) return
    if (result.error) throw new Error(result.error)
    books.value = (result.books ?? []) as HebrewBook[]
    nextRank.value = result.nextRank ?? null
    pageCursors.value = cursors
  } catch (error) {
    if (mine !== requestGeneration) return
    loadError.value = error instanceof Error ? error.message : String(error)
    console.error('[hebrewbooks-library] could not browse the HebrewBooks catalog', error)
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
  try {
    const result = await hbSearch(term, folder.value || undefined, SEARCH_LIMIT)
    if (mine !== requestGeneration) return
    if (result.error) throw new Error(result.error)
    if (result.superseded) return
    books.value = (result.books ?? []) as HebrewBook[]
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

async function nextPage() {
  if (nextRank.value === null || loading.value || isSearching.value) return
  const cursor = nextRank.value
  await loadBrowsePage(cursor, [...pageCursors.value, cursor])
}

async function previousPage() {
  if (pageCursors.value.length < 2 || loading.value || isSearching.value) return
  const cursors = pageCursors.value.slice(0, -1)
  await loadBrowsePage(cursors[cursors.length - 1] ?? null, cursors)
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
        <WindowedScroller
          v-else
          :key="`${folder}:${query}:${pageNumber}`"
          :count="rows.length"
          class="hb-library-scroller"
        >
          <template #row="{ index }">
            <div v-if="rows[index]?.kind === 'letter'" class="hb-library-letter">
              {{ rows[index]?.letter === '#' ? $t('hebrewBooks.library.other') : rows[index]?.letter }}
            </div>
            <button
              v-else-if="rows[index]?.kind === 'book'"
              type="button"
              class="hb-library-book"
              :class="{ 'is-selected': selectedBook?.id === rows[index]?.book.id }"
              :title="rows[index]?.book.title"
              :aria-current="selectedBook?.id === rows[index]?.book.id ? 'true' : undefined"
              @click="openBook(rows[index]!.book)"
            >
              <span class="hb-library-book-title">{{ rows[index]?.book.title }}</span>
              <span v-if="rows[index]?.book.hasLocalFile" class="hb-library-offline">
                {{ $t('hebrewBooks.library.offline') }}
              </span>
            </button>
          </template>
        </WindowedScroller>
        <nav v-if="!isSearching && !loadError" class="hb-library-pages" :aria-label="$t('hebrewBooks.library.pagination')">
          <button type="button" :disabled="pageNumber === 1 || loading" @click="previousPage">
            {{ $t('hebrewBooks.library.previous') }}
          </button>
          <span>{{ $t('hebrewBooks.library.page', { n: pageNumber }) }}</span>
          <button type="button" :disabled="nextRank === null || loading" @click="nextPage">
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
  min-height: 0;
  overflow: hidden;
}

.hb-library-letter {
  padding: 7px 12px 3px;
  border-bottom: 1px solid var(--border-color);
  color: var(--text-secondary);
  font-size: 12px;
  font-weight: 700;
}

.hb-library-book {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 8px;
  width: 100%;
  padding: 7px 14px;
  overflow: hidden;
  border: 0;
  background: transparent;
  color: var(--text-primary);
  font: inherit;
  font-size: 12px;
  text-align: start;
  cursor: pointer;
}

.hb-library-book:hover,
.hb-library-book.is-selected {
  background: var(--hover-bg);
}

.hb-library-book.is-selected {
  color: var(--accent-color);
  font-weight: 600;
}

.hb-library-book-title {
  min-width: 0;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.hb-library-offline {
  flex: none;
  color: var(--status-success, #2e9d5b);
  font-size: 10px;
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
