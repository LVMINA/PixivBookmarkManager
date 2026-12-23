<script setup lang="ts">
import { computed, onBeforeUnmount, ref, watch } from 'vue'
import { getThumbUrl } from '../api/client'
import type { IllustDto } from '../types/api'

const LONG_PRESS_MS = 420
const LONG_PRESS_MOVE_TOLERANCE_PX = 8

const props = defineProps<{
  illust: IllustDto
  selected: boolean
  selectionMode: boolean
  activeTags: string[]
  thumbRefreshKey: number
}>()

const emit = defineEmits<{
  'open-viewer': [illustId: number]
  'toggle-select': [illustId: number]
  'toggle-tag': [tagName: string]
  'filter-artist': [artistId: number, artistName: string]
}>()

const imgFailed = ref(false)
let longPressTimer: number | null = null
let longPressTriggered = false
let pressStartX = 0
let pressStartY = 0

function cancelLongPress() {
  if (longPressTimer !== null) {
    window.clearTimeout(longPressTimer)
    longPressTimer = null
  }
}

function handleThumbPointerDown(event: PointerEvent) {
  if (event.button !== 0) return
  cancelLongPress()
  longPressTriggered = false
  pressStartX = event.clientX
  pressStartY = event.clientY

  longPressTimer = window.setTimeout(() => {
    longPressTimer = null
    longPressTriggered = true
    emit('toggle-select', props.illust.illustId)
  }, LONG_PRESS_MS)
}

function handleThumbPointerMove(event: PointerEvent) {
  if (longPressTimer === null) return
  if (Math.hypot(event.clientX - pressStartX, event.clientY - pressStartY) > LONG_PRESS_MOVE_TOLERANCE_PX) {
    cancelLongPress()
  }
}

function handleThumbClick(event: MouseEvent) {
  if (longPressTriggered) {
    longPressTriggered = false
    event.preventDefault()
    return
  }

  if (props.selectionMode || event.ctrlKey || event.metaKey || event.shiftKey) {
    emit('toggle-select', props.illust.illustId)
    return
  }

  emit('open-viewer', props.illust.illustId)
}

watch(
  () => [props.illust.illustId, props.thumbRefreshKey],
  () => {
    imgFailed.value = false
  },
)

onBeforeUnmount(() => {
  cancelLongPress()
})

const artworkUrl = computed(() => `https://www.pixiv.net/artworks/${props.illust.illustId}`)
const thumbSrc = computed(() => {
  const base = getThumbUrl(props.illust.illustId)
  return props.thumbRefreshKey > 0 ? `${base}?v=${props.thumbRefreshKey}` : base
})
const topTags = computed(() => props.illust.tags.slice(0, 3))
const isUgoira = computed(() => props.illust.illustType === 2)
const isR18 = computed(() => props.illust.xRestrict >= 1)
const isPrivate = computed(() => props.illust.visibility === 'hide')
const thumbTitle = computed(() =>
  props.selectionMode
    ? '选择模式：单击勾选或取消勾选（按 Esc 退出）'
    : '单击查看大图（点击选框、长按或 Ctrl+单击进入选择模式）',
)
</script>

<template>
  <article class="illust-card" :class="{ selected, 'selection-mode': selectionMode }">
    <div
      class="illust-thumb-wrap"
      :title="thumbTitle"
      @pointerdown="handleThumbPointerDown"
      @pointermove="handleThumbPointerMove"
      @pointerup="cancelLongPress"
      @pointercancel="cancelLongPress"
      @pointerleave="cancelLongPress"
      @click="handleThumbClick"
    >
      <label class="card-checkbox-wrap" title="勾选/取消勾选" @click.stop @pointerdown.stop>
        <input
          type="checkbox"
          :checked="selected"
          :aria-label="`选择作品 ${illust.title}`"
          @change="emit('toggle-select', illust.illustId)"
        />
      </label>

      <div class="card-badges">
        <span v-if="illust.pageCount > 1" class="badge">{{ illust.pageCount }}P</span>
        <span v-if="isUgoira" class="badge badge-ugoira">动图</span>
        <span v-if="isR18" class="badge badge-r18">
          {{ illust.xRestrict === 2 ? 'R-18G' : 'R-18' }}
        </span>
        <span v-if="isPrivate" class="badge badge-private">私密</span>
        <span v-if="illust.isDownloaded" class="badge badge-downloaded">已下载</span>
        <span v-if="!illust.isAvailable" class="badge badge-r18">已失效</span>
      </div>

      <button
        v-if="selectionMode"
        type="button"
        class="card-quick-view-btn"
        title="查看大图"
        @pointerdown.stop
        @click.stop="emit('open-viewer', illust.illustId)"
      >
        看大图
      </button>

      <img
        v-if="!imgFailed"
        class="illust-thumb"
        :src="thumbSrc"
        :alt="illust.title"
        loading="lazy"
        decoding="async"
        draggable="false"
        @error="imgFailed = true"
      />
      <div v-else class="illust-thumb-placeholder">
        缩略图暂不可用<br />#{{ illust.illustId }}
      </div>
    </div>

    <div class="card-body">
      <a
        class="card-title"
        :href="artworkUrl"
        target="_blank"
        rel="noopener noreferrer"
        :title="illust.title"
      >
        {{ illust.title || `#${illust.illustId}` }}
      </a>
      <button
        type="button"
        class="card-artist"
        :title="`筛选画师：${illust.userName} (UID: ${illust.userId})`"
        @click="emit('filter-artist', illust.userId, illust.userName)"
      >
        {{ illust.userName }} · UID {{ illust.userId }}
      </button>
      <div v-if="topTags.length > 0" class="card-tags">
        <button
          v-for="tag in topTags"
          :key="tag.tagId"
          type="button"
          class="card-tag-btn"
          :class="{ active: activeTags.includes(tag.name) }"
          :title="tag.nameZh ? `${tag.name} (${tag.nameZh})` : tag.name"
          @click="emit('toggle-tag', tag.name)"
        >
          {{ tag.nameZh || tag.name }}
        </button>
      </div>
    </div>
  </article>
</template>
