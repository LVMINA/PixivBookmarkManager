<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { getThumbUrl } from '../api/client'
import type { IllustDto } from '../types/api'

const props = defineProps<{
  illust: IllustDto
  selected: boolean
  activeTags: string[]
  thumbRefreshKey: number
}>()

const emit = defineEmits<{
  'toggle-select': [illustId: number]
  'toggle-tag': [tagName: string]
  'filter-artist': [artistId: number, artistName: string]
}>()

const imgFailed = ref(false)

watch(
  () => [props.illust.illustId, props.thumbRefreshKey],
  () => {
    imgFailed.value = false
  },
)

const artworkUrl = computed(() => `https://www.pixiv.net/artworks/${props.illust.illustId}`)
const thumbSrc = computed(() => {
  const base = getThumbUrl(props.illust.illustId)
  return props.thumbRefreshKey > 0 ? `${base}?v=${props.thumbRefreshKey}` : base
})
const topTags = computed(() => props.illust.tags.slice(0, 3))
const isUgoira = computed(() => props.illust.illustType === 2)
const isR18 = computed(() => props.illust.xRestrict >= 1)
const isPrivate = computed(() => props.illust.visibility === 'hide')
</script>

<template>
  <article class="illust-card" :class="{ selected }">
    <div class="illust-thumb-wrap" @click="emit('toggle-select', illust.illustId)">
      <label class="card-checkbox-wrap" @click.stop>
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
      </div>

      <img
        v-if="!imgFailed"
        class="illust-thumb"
        :src="thumbSrc"
        :alt="illust.title"
        loading="lazy"
        decoding="async"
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
