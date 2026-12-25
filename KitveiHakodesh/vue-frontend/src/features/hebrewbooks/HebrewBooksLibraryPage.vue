<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, ref, watch } from 'vue'
import { storeToRefs } from 'pinia'
import { WindowedScroller } from 'vue-windowed-scroller'
import { IconSearch20Regular, IconFolderOpen20Regular } from '@iconify-prerendered/vue-fluent'
import { useI18n } from 'vue-i18n'
import InputSpinner from '@/components/InputSpinner.vue'
import LoadingAnimation from '@/components/LoadingAnimation.vue'
import MessageBanner from '@/components/MessageBanner.vue'
import PdfReaderView from '@/features/pdf-reader/PdfReaderView.vue'
import { useLocalPathDisplayStore } from '@/stores/localPathDisplayStore'
import { useSettingsStore } from '@/stores/settingsStore'
import { disposeLocalFileHost, listLocalFolder, openLocalFile, pickFolder } from '@/webview-host/bridge'
import { buildHebrewBooksLibraryRows, type HebrewBooksLibraryBook } from './hebrewBooksLibrary'

const { t } = useI18n()
const { hebrewBooksLocalFolder } = storeToRefs(useSettingsStore())
const pathDisplay = useLocalPathDisplayStore()
const books = ref<HebrewBooksLibraryBook[]>([])
const query = ref('')
const selectedBook = ref<HebrewBooksLibraryBook | null>(null)
const viewerUrl = ref<string | null>(null)
const loadError = ref('')
const openError = ref('')
const loading = ref(false)
const opening = ref(false)
const choosingFolder = ref(false)
const folder = computed(() => hebrewBooksLocalFolder.value.trim())
const rows = computed(() => buildHebrewBooksLibraryRows(books.value, query.value))
const bookCount = computed(() => books.value.length)

let listingGeneration = 0
let openGeneration = 0
let servedPath: string | null = null

function joinPath(directory: string, fileName: string): string {
  const separator = /[\\/]$/.test(directory) ? '' : directory.includes('/') && !directory.includes('\\') ? '/' : '\\'
  return directory + separator + fileName
}

function fileNameOf(path: string): string {
  return path.slice(Math.max(path.lastIndexOf('\\'), path.lastIndexOf('/')) + 1)
}

async function loadBooks(directory: string) {
  const mine = ++listingGeneration
  books.value = []
  loadError.value = ''
  query.value = ''
  if (!directory) {
    loading.value = false
    return
  }

  loading.value = true
  try {
    const listing = await listLocalFolder(directory)
    if (mine !== listingGeneration) return
    if (listing.error) throw new Error(listing.error)

    const paths = listing.files
      .filter((name) => /\.pdf$/i.test(name))
      .map((name) => joinPath(directory, name))
    for (let offset = 0; offset < paths.length; offset += 200) {
      await pathDisplay.request(paths.slice(offset, offset + 200).map((path) => ({ path, isFolder: false })))
      if (mine !== listingGeneration) return
    }

    books.value = paths.map((path) => {
      const fileName = fileNameOf(path)
      return {
        path,
        fileName,
        title: pathDisplay.titleOf(path, false) || fileName.replace(/\.pdf$/i, ''),
      }
    })
  } catch (error) {
    if (mine !== listingGeneration) return
    loadError.value = error instanceof Error ? error.message : String(error)
    console.error(`[hebrewbooks-library] could not list ${directory}`, error)
  } finally {
    if (mine === listingGeneration) loading.value = false
  }
}

function clearReader() {
  ++openGeneration
  const previousPath = servedPath
  servedPath = null
  selectedBook.value = null
  viewerUrl.value = null
  openError.value = ''
  opening.value = false
  if (previousPath) void nextTick(() => disposeLocalFileHost(previousPath))
}

watch(folder, (directory) => {
  clearReader()
  void loadBooks(directory)
}, { immediate: true })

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

async function openBook(book: HebrewBooksLibraryBook) {
  if (selectedBook.value?.path.toLowerCase() === book.path.toLowerCase()) return
  const mine = ++openGeneration
  const previousPath = servedPath
  servedPath = null
  viewerUrl.value = null
  selectedBook.value = book
  openError.value = ''
  opening.value = true

  await nextTick()
  if (previousPath) disposeLocalFileHost(previousPath)

  try {
    const opened = await openLocalFile(book.path)
    if (mine !== openGeneration) {
      disposeLocalFileHost(book.path)
      return
    }
    if (!opened || opened.kind === 'html') throw new Error(t('hebrewBooks.library.openFailed'))
    servedPath = book.path
    viewerUrl.value = opened.url
  } catch (error) {
    if (mine !== openGeneration) return
    openError.value = error instanceof Error ? error.message : String(error)
    console.error(`[hebrewbooks-library] could not open ${book.path}`, error)
  } finally {
    if (mine === openGeneration) opening.value = false
  }
}

onBeforeUnmount(() => {
  ++listingGeneration
  ++openGeneration
  if (servedPath) {
    const path = servedPath
    servedPath = null
    void nextTick(() => disposeLocalFileHost(path))
  }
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
        <div v-if="folder && !loadError" class="hb-library-count">
          {{ $t('hebrewBooks.library.count', { n: bookCount.toLocaleString() }) }}
        </div>
        <MessageBanner
          v-if="loadError"
          class="hb-library-error"
          :message="$t('hebrewBooks.library.loadFailed')"
          :details="loadError"
          severity="error"
          :dismissible="false"
        />
        <LoadingAnimation v-else-if="loading" />
        <div v-else-if="!folder" class="hb-library-state">{{ $t('hebrewBooks.library.chooseFolderPrompt') }}</div>
        <div v-else-if="!books.length" class="hb-library-state">{{ $t('hebrewBooks.library.empty') }}</div>
        <div v-else-if="!rows.length" class="hb-library-state">{{ $t('hebrewBooks.library.noMatches') }}</div>
        <WindowedScroller v-else :key="folder + query" :count="rows.length" class="hb-library-scroller">
          <template #row="{ index }">
            <div v-if="rows[index]?.kind === 'letter'" class="hb-library-letter">
              {{ rows[index]?.letter === '#' ? $t('hebrewBooks.library.other') : rows[index]?.letter }}
            </div>
            <button
              v-else-if="rows[index]?.kind === 'book'"
              type="button"
              class="hb-library-book"
              :class="{ 'is-selected': selectedBook?.path === rows[index]?.book.path }"
              :title="rows[index]?.book.title"
              :aria-current="selectedBook?.path === rows[index]?.book.path ? 'true' : undefined"
              @click="openBook(rows[index]!.book)"
            >
              {{ rows[index]?.book.title }}
            </button>
          </template>
        </WindowedScroller>
        <button v-if="loadError" type="button" class="hb-library-retry" @click="loadBooks(folder)">
          {{ $t('hebrewBooks.fts.dt.checkAgain') }}
        </button>
      </section>

      <section class="hb-library-reader" :aria-label="$t('hebrewBooks.library.readerLabel')">
        <div v-if="!selectedBook" class="hb-library-reader-state">{{ $t('hebrewBooks.library.selectBook') }}</div>
        <LoadingAnimation v-else-if="opening" />
        <MessageBanner
          v-else-if="openError"
          class="hb-library-reader-error"
          :message="$t('hebrewBooks.library.openFailed')"
          :details="openError"
          severity="error"
          :dismissible="false"
        />
        <PdfReaderView
          v-else-if="viewerUrl && selectedBook"
          :key="selectedBook.path"
          :url="viewerUrl"
          :file-name="selectedBook.fileName"
          :file-path="selectedBook.path"
        />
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
.hb-library-retry {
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
.hb-library-retry:hover {
  border-color: var(--accent-color);
}

.hb-library-choose:disabled {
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
  display: block;
  width: 100%;
  padding: 7px 14px;
  overflow: hidden;
  border: 0;
  background: transparent;
  color: var(--text-primary);
  font: inherit;
  font-size: 12px;
  text-align: start;
  text-overflow: ellipsis;
  white-space: nowrap;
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

.hb-library-state,
.hb-library-reader-state {
  display: flex;
  align-items: center;
  justify-content: center;
  min-height: 0;
  padding: 24px;
  color: var(--text-secondary);
  font-size: 13px;
  text-align: center;
}

.hb-library-state {
  flex: 1;
}

.hb-library-reader {
  position: relative;
  min-width: 0;
  min-height: 0;
  overflow: hidden;
  direction: ltr;
}

.hb-library-reader > :deep(.pdf-reader) {
  width: 100%;
  height: 100%;
}

.hb-library-reader-state {
  height: 100%;
}

.hb-library-error,
.hb-library-reader-error {
  margin: 10px;
}

.hb-library-retry {
  align-self: flex-start;
  margin: 0 10px 10px;
}

@media (max-width: 720px) {
  .hb-library-layout {
    grid-template-columns: minmax(0, 1fr);
    grid-template-rows: minmax(160px, 1fr) minmax(0, 2fr);
  }

  .hb-library-list {
    border-inline-start: 0;
    border-bottom: 1px solid var(--border-color);
  }
}
</style>
