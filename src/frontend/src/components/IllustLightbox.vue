<script setup lang="ts">
import { computed, onBeforeUnmount, ref, watch } from 'vue'
import { apiClient, getThumbUrl } from '../api/client'
import type { DownloadStatusDto, IllustDto, IllustMediaDetailDto, IllustPageMediaDto } from '../types/api'

const props = defineProps<{
  illust: IllustDto | null
  canPrev: boolean
  canNext: boolean
  selected: boolean
  activeTags: string[]
  downloadStatus: DownloadStatusDto
}>()

const emit = defineEmits<{
  close: []
  prev: []
  next: []
  'toggle-select': [illustId: number]
  'toggle-tag': [tagName: string]
  'filter-artist': [artistId: number, artistName: string]
  'download-one': [illustId: number, skipExisting: boolean]
}>()

const mediaDetail = ref<IllustMediaDetailDto | null>(null)
const mediaLoading = ref(false)
const mediaError = ref<string | null>(null)
const activePageIndex = ref(0)
const viewLayout = ref<'single' | 'strip'>('single')
const showSidebar = ref(true)

const scale = ref(1)
const naturalMode = ref(false)
const panX = ref(0)
const panY = ref(0)
const dragging = ref(false)
const imgLoading = ref(false)
const imgError = ref(false)
const mediaCacheBust = ref(0)

let dragStartX = 0
let dragStartY = 0
let panStartX = 0
let panStartY = 0
let loadSeq = 0

const pages = computed<IllustPageMediaDto[]>(() => mediaDetail.value?.pages ?? [])
const activePage = computed<IllustPageMediaDto | null>(() => {
  if (pages.value.length === 0) return null
  const idx = Math.min(Math.max(0, activePageIndex.value), pages.value.length - 1)
  return pages.value[idx] ?? null
})

const artworkUrl = computed(() =>
  props.illust ? `https://www.pixiv.net/artworks/${props.illust.illustId}` : '#',
)

const isUgoira = computed(() => props.illust?.illustType === 2)
const isMultiPage = computed(() => pages.value.length > 1)
const formattedDate = computed(() => {
  if (!props.illust?.createDate) return ''
  const dt = new Date(props.illust.createDate)
  if (Number.isNaN(dt.getTime())) return props.illust.createDate
  return dt.toLocaleDateString('zh-CN', { year: 'numeric', month: '2-digit', day: '2-digit' })
})

const stageTransformStyle = computed(() => {
  if (naturalMode.value) {
    return {
      transform: `translate(${panX.value}px, ${panY.value}px) scale(${scale.value})`,
      cursor: dragging.value ? 'grabbing' : 'grab',
    }
  }
  return {
    transform: `translate(${panX.value}px, ${panY.value}px) scale(${scale.value})`,
    cursor: scale.value > 1 ? (dragging.value ? 'grabbing' : 'grab') : 'zoom-in',
  }
})

function withBust(url: string): string {
  if (mediaCacheBust.value <= 0) return url
  return `${url}${url.includes('?') ? '&' : '?'}v=${mediaCacheBust.value}`
}

function resetZoom() {
  scale.value = 1
  naturalMode.value = false
  panX.value = 0
  panY.value = 0
}

function zoomBy(delta: number) {
  const next = Math.min(5, Math.max(0.25, Number((scale.value + delta).toFixed(2))))
  scale.value = next
  if (next <= 1 && !naturalMode.value) {
    panX.value = 0
    panY.value = 0
  }
}

function toggleNaturalMode() {
  if (naturalMode.value) {
    resetZoom()
  } else {
    naturalMode.value = true
    scale.value = 1
    panX.value = 0
    panY.value = 0
  }
}

function handleDoubleClick() {
  if (scale.value > 1 || naturalMode.value) {
    resetZoom()
  } else {
    scale.value = 2
  }
}

function handleWheel(event: WheelEvent) {
  if (viewLayout.value === 'strip' || activePage.value?.mediaKind !== 'image') {
    return
  }
  event.preventDefault()
  const step = event.deltaY < 0 ? 0.2 : -0.2
  zoomBy(step)
}

function handlePointerDown(event: PointerEvent) {
  if (viewLayout.value === 'strip' || activePage.value?.mediaKind !== 'image') return
  if (scale.value <= 1 && !naturalMode.value) return
  dragging.value = true
  dragStartX = event.clientX
  dragStartY = event.clientY
  panStartX = panX.value
  panStartY = panY.value
  ;(event.currentTarget as HTMLElement | null)?.setPointerCapture(event.pointerId)
}

function handlePointerMove(event: PointerEvent) {
  if (!dragging.value) return
  panX.value = panStartX + (event.clientX - dragStartX)
  panY.value = panStartY + (event.clientY - dragStartY)
}

function handlePointerUp() {
  dragging.value = false
}

function setPage(index: number) {
  if (pages.value.length === 0) return
  const target = Math.min(Math.max(0, index), pages.value.length - 1)
  if (target === activePageIndex.value) return
  activePageIndex.value = target
  resetZoom()
  imgLoading.value = true
  imgError.value = false
}

function prevPage() {
  if (activePageIndex.value > 0) {
    setPage(activePageIndex.value - 1)
  }
}

function nextPage() {
  if (activePageIndex.value < pages.value.length - 1) {
    setPage(activePageIndex.value + 1)
  }
}

async function fetchMediaDetail(illustId: number) {
  const seq = ++loadSeq
  mediaLoading.value = true
  mediaError.value = null
  imgError.value = false
  imgLoading.value = false
  try {
    const detail = await apiClient.getIllustMedia(illustId)
    if (seq !== loadSeq) return
    mediaDetail.value = detail
    if (activePageIndex.value >= detail.pages.length) {
      activePageIndex.value = 0
    }
    if (detail.pages.length <= 1) {
      viewLayout.value = 'single'
    }
    if (detail.pages.length > 0 && detail.pages[activePageIndex.value]?.mediaKind === 'image') {
      imgLoading.value = true
    }
  } catch (err) {
    if (seq !== loadSeq) return
    mediaError.value = err instanceof Error ? err.message : '加载原图信息失败'
  } finally {
    if (seq === loadSeq) {
      mediaLoading.value = false
    }
  }
}

function retryCurrentImage() {
  imgError.value = false
  imgLoading.value = true
  mediaCacheBust.value += 1
}

function handleArtistClick() {
  if (!props.illust) return
  emit('filter-artist', props.illust.userId, props.illust.userName)
  emit('close')
}

function handleKeydown(event: KeyboardEvent) {
  if (!props.illust) return
  const target = event.target as HTMLElement | null
  if (target && (target.tagName === 'INPUT' || target.tagName === 'TEXTAREA' || target.tagName === 'SELECT')) {
    return
  }

  switch (event.key) {
    case 'Escape':
      event.preventDefault()
      emit('close')
      break
    case 'ArrowLeft':
      event.preventDefault()
      if (props.canPrev) emit('prev')
      break
    case 'ArrowRight':
      event.preventDefault()
      if (props.canNext) emit('next')
      break
    case 'ArrowUp':
    case 'PageUp':
    case 'a':
    case 'A':
      if (isMultiPage.value && viewLayout.value === 'single') {
        event.preventDefault()
        prevPage()
      }
      break
    case 'ArrowDown':
    case 'PageDown':
    case 'd':
    case 'D':
      if (isMultiPage.value && viewLayout.value === 'single') {
        event.preventDefault()
        nextPage()
      }
      break
    case '+':
    case '=':
      event.preventDefault()
      zoomBy(0.25)
      break
    case '-':
      event.preventDefault()
      zoomBy(-0.25)
      break
    case '0':
      event.preventDefault()
      resetZoom()
      break
    case 'i':
    case 'I':
      event.preventDefault()
      showSidebar.value = !showSidebar.value
      break
    case ' ':
      event.preventDefault()
      emit('toggle-select', props.illust.illustId)
      break
  }
}

watch(
  () => props.illust?.illustId ?? null,
  (id) => {
    if (id !== null) {
      activePageIndex.value = 0
      viewLayout.value = 'single'
      resetZoom()
      mediaDetail.value = null
      window.addEventListener('keydown', handleKeydown)
      void fetchMediaDetail(id)
    } else {
      window.removeEventListener('keydown', handleKeydown)
      mediaDetail.value = null
      mediaError.value = null
    }
  },
  { immediate: true },
)

// When a background download finishes while the lightbox is open, refresh media to switch immediately to local file / playable ugoira.
watch(
  () => props.downloadStatus.isRunning,
  (isRunning, wasRunning) => {
    if (wasRunning && !isRunning && props.illust) {
      mediaCacheBust.value += 1
      void fetchMediaDetail(props.illust.illustId)
    }
  },
)

onBeforeUnmount(() => {
  window.removeEventListener('keydown', handleKeydown)
})
</script>

<template>
  <div
    v-if="illust"
    class="lightbox-backdrop"
    role="dialog"
    aria-modal="true"
    :aria-label="`赏图：${illust.title || `#${illust.illustId}`}`"
  >
    <!-- Top Control Bar -->
    <header class="lightbox-topbar">
      <div class="lightbox-top-left">
        <span class="lightbox-title-mini" :title="illust.title">
          {{ illust.title || `#${illust.illustId}` }}
        </span>
        <span v-if="pages.length > 0" class="lightbox-pill">
          P{{ activePageIndex + 1 }} / {{ pages.length }}
        </span>
        <span
          v-if="activePage"
          class="lightbox-pill"
          :class="activePage.source === 'local' ? 'source-local' : 'source-remote'"
        >
          {{ activePage.source === 'local' ? '本地原图' : '在线原图' }}
        </span>
      </div>

      <div class="lightbox-top-center">
        <template v-if="activePage?.mediaKind === 'image' && viewLayout === 'single'">
          <button type="button" class="btn btn-sm" title="缩小 (-)" @click="zoomBy(-0.25)">−</button>
          <span class="lightbox-zoom-label">{{ Math.round(scale * 100) }}%</span>
          <button type="button" class="btn btn-sm" title="放大 (+)" @click="zoomBy(0.25)">+</button>
          <button
            type="button"
            class="btn btn-sm"
            :class="{ 'btn-primary': naturalMode }"
            @click="toggleNaturalMode"
          >
            {{ naturalMode ? '适应窗口' : '原尺寸 1:1' }}
          </button>
          <button
            v-if="scale !== 1 || naturalMode"
            type="button"
            class="btn btn-ghost btn-sm"
            @click="resetZoom"
          >
            重置
          </button>
        </template>

        <div v-if="isMultiPage" class="segmented" role="group" aria-label="多页浏览模式">
          <button
            type="button"
            :class="{ active: viewLayout === 'single' }"
            @click="viewLayout = 'single'"
          >
            单页翻页
          </button>
          <button
            type="button"
            :class="{ active: viewLayout === 'strip' }"
            @click="viewLayout = 'strip'"
          >
            长图滚动
          </button>
        </div>
      </div>

      <div class="lightbox-top-right">
        <button
          type="button"
          class="btn btn-sm"
          :class="{ 'btn-primary': showSidebar }"
          title="切换作品信息面板 (I)"
          @click="showSidebar = !showSidebar"
        >
          信息
        </button>
        <button type="button" class="btn btn-sm" title="关闭 (Esc)" @click="emit('close')">
          ✕ 关闭
        </button>
      </div>
    </header>

    <!-- Main Body: Stage + Optional Info Sidebar -->
    <div class="lightbox-body">
      <div class="lightbox-stage-wrap">
        <!-- Prev / Next Artwork Arrows -->
        <button
          v-if="canPrev"
          type="button"
          class="lightbox-nav-arrow left"
          aria-label="上一张作品"
          title="上一张作品 (←)"
          @click="emit('prev')"
        >
          ‹
        </button>
        <button
          v-if="canNext"
          type="button"
          class="lightbox-nav-arrow right"
          aria-label="下一张作品"
          title="下一张作品 (→)"
          @click="emit('next')"
        >
          ›
        </button>

        <!-- Loading / Error / Empty / Media Stage -->
        <div
          v-if="mediaLoading && pages.length === 0"
          class="lightbox-state-box"
        >
          <p>正在解析作品高清原图...</p>
        </div>

        <div v-else-if="mediaError" class="lightbox-state-box">
          <p class="lightbox-error-text">{{ mediaError }}</p>
          <button type="button" class="btn btn-primary btn-sm" @click="fetchMediaDetail(illust.illustId)">
            重试加载
          </button>
        </div>

        <!-- Undownloaded Ugoira or Unavailable Work Prompt -->
        <div v-else-if="pages.length === 0" class="lightbox-state-box">
          <img
            class="lightbox-ugoira-preview"
            :src="getThumbUrl(illust.illustId)"
            :alt="illust.title"
          />
          <p>{{ mediaDetail?.note || '暂无可展示的原图媒体。' }}</p>
          <button
            v-if="isUgoira && illust.isAvailable"
            type="button"
            class="btn btn-primary"
            :disabled="downloadStatus.isRunning"
            @click="emit('download-one', illust.illustId, true)"
          >
            {{ downloadStatus.isRunning ? '正在下载并转码...' : '一键下载并播放动图' }}
          </button>
        </div>

        <!-- Long Strip Mode (Multi-Page Vertical Scroll) -->
        <div v-else-if="viewLayout === 'strip'" class="lightbox-strip-container">
          <figure v-for="p in pages" :key="p.pageIndex" class="lightbox-strip-item">
            <figcaption class="lightbox-strip-caption">
              P{{ p.pageIndex + 1 }} / {{ pages.length }} · {{ p.source === 'local' ? '本地原图' : '在线原图' }}
            </figcaption>
            <img
              class="lightbox-strip-img"
              :src="withBust(p.mediaUrl)"
              :alt="`${illust.title} - P${p.pageIndex + 1}`"
              loading="lazy"
              decoding="async"
            />
          </figure>
        </div>

        <!-- Single Page Mode -->
        <div
          v-else
          class="lightbox-single-stage"
          @wheel="handleWheel"
          @pointerdown="handlePointerDown"
          @pointermove="handlePointerMove"
          @pointerup="handlePointerUp"
          @pointercancel="handlePointerUp"
        >
          <video
            v-if="activePage?.mediaKind === 'video'"
            :key="activePage.mediaUrl + mediaCacheBust"
            class="lightbox-video"
            :src="withBust(activePage.mediaUrl)"
            controls
            autoplay
            loop
            playsinline
          />

          <template v-else-if="activePage">
            <div v-if="imgLoading && !imgError" class="lightbox-img-loading">
              正在加载原图 P{{ activePage.pageIndex + 1 }}...
            </div>
            <div v-if="imgError" class="lightbox-state-box">
              <p class="lightbox-error-text">原图加载失败（可能是代理波动或网络超时）</p>
              <button type="button" class="btn btn-primary btn-sm" @click="retryCurrentImage">
                重新加载
              </button>
            </div>
            <img
              v-else
              :key="activePage.mediaUrl + mediaCacheBust"
              class="lightbox-img"
              :class="{ natural: naturalMode }"
              :style="stageTransformStyle"
              :src="withBust(activePage.mediaUrl)"
              :alt="`${illust.title} - P${activePage.pageIndex + 1}`"
              draggable="false"
              @load="imgLoading = false"
              @error="imgLoading = false; imgError = true"
              @dblclick="handleDoubleClick"
            />
          </template>
        </div>

        <!-- Multi-Page Bottom Switcher (Single Page Mode) -->
        <div v-if="viewLayout === 'single' && isMultiPage" class="lightbox-page-bar">
          <button
            type="button"
            class="btn btn-sm"
            :disabled="activePageIndex <= 0"
            title="上一页 (↑ / A)"
            @click="prevPage"
          >
            上一页
          </button>
          <div class="lightbox-page-pills">
            <button
              v-for="p in pages"
              :key="p.pageIndex"
              type="button"
              class="lightbox-page-pill"
              :class="{ active: p.pageIndex === activePageIndex }"
              @click="setPage(p.pageIndex)"
            >
              {{ p.pageIndex + 1 }}
            </button>
          </div>
          <button
            type="button"
            class="btn btn-sm"
            :disabled="activePageIndex >= pages.length - 1"
            title="下一页 (↓ / D)"
            @click="nextPage"
          >
            下一页
          </button>
        </div>
      </div>

      <!-- Collapsible Right Info Sidebar -->
      <aside v-if="showSidebar" class="lightbox-sidebar" aria-label="作品详细信息">
        <h3 class="lightbox-info-title">
          {{ illust.title || `#${illust.illustId}` }}
        </h3>

        <button
          type="button"
          class="lightbox-artist-btn"
          :title="`点击按该画师筛选：${illust.userName}`"
          @click="handleArtistClick"
        >
          {{ illust.userName }} · UID {{ illust.userId }}
        </button>

        <div class="lightbox-info-badges">
          <span v-if="illust.pageCount > 1" class="badge">{{ illust.pageCount }}P</span>
          <span v-if="isUgoira" class="badge badge-ugoira">动图</span>
          <span v-if="illust.xRestrict >= 1" class="badge badge-r18">
            {{ illust.xRestrict === 2 ? 'R-18G' : 'R-18' }}
          </span>
          <span v-if="illust.visibility === 'hide'" class="badge badge-private">私密</span>
          <span v-if="illust.isDownloaded" class="badge badge-downloaded">已下载</span>
          <span v-if="!illust.isAvailable" class="badge badge-r18">已失效</span>
        </div>

        <dl class="lightbox-meta-list">
          <div>
            <dt>作品 ID</dt>
            <dd>#{{ illust.illustId }}</dd>
          </div>
          <div v-if="illust.width > 0 && illust.height > 0">
            <dt>尺寸</dt>
            <dd>{{ illust.width }} × {{ illust.height }}</dd>
          </div>
          <div v-if="formattedDate">
            <dt>发布日期</dt>
            <dd>{{ formattedDate }}</dd>
          </div>
        </dl>

        <div class="lightbox-actions">
          <button
            type="button"
            class="btn"
            :class="{ 'btn-primary': selected }"
            @click="emit('toggle-select', illust.illustId)"
          >
            {{ selected ? '✓ 已勾选（点击取消）' : '勾选此作品 (Space)' }}
          </button>

          <button
            type="button"
            class="btn"
            :disabled="downloadStatus.isRunning || !illust.isAvailable"
            @click="emit('download-one', illust.illustId, !illust.isDownloaded)"
          >
            {{ downloadStatus.isRunning ? '下载队列运行中...' : (illust.isDownloaded ? '重新下载覆盖原图' : '下载原图到本地') }}
          </button>

          <a
            class="btn btn-ghost"
            :href="artworkUrl"
            target="_blank"
            rel="noopener noreferrer"
          >
            在 Pixiv 打开原页 ↗
          </a>
        </div>

        <div v-if="illust.tags.length > 0" class="lightbox-tags-section">
          <div class="lightbox-tags-heading">全部标签（{{ illust.tags.length }}）</div>
          <div class="lightbox-tags-wrap">
            <button
              v-for="tag in illust.tags"
              :key="tag.tagId"
              type="button"
              class="card-tag-btn"
              :class="{ active: activeTags.includes(tag.name) }"
              :title="tag.nameZh ? `${tag.name} (${tag.nameZh})` : tag.name"
              @click="emit('toggle-tag', tag.name)"
            >
              {{ tag.name }}<span v-if="tag.nameZh"> · {{ tag.nameZh }}</span>
            </button>
          </div>
        </div>

        <div class="lightbox-shortcuts-hint">
          快捷键：←/→ 切作品 · ↑/↓ 或 A/D 翻页 · 滚轮缩放 · 双击切换 1:1 · Space 勾选 · I 侧栏 · Esc 关闭
        </div>
      </aside>
    </div>
  </div>
</template>
