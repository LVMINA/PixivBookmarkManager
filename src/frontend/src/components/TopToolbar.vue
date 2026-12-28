<script setup lang="ts">
import { computed } from 'vue'
import type {
  AvailabilityFilter,
  DownloadStatusDto,
  IllustQueryRequest,
  SortBy,
  SyncStatusDto,
  ViewMode,
  VisibilityFilter,
} from '../types/api'

const props = defineProps<{
  viewMode: ViewMode
  query: Readonly<IllustQueryRequest>
  selectedArtistName: string | null
  appVersion: string
  syncStatus: SyncStatusDto
  downloadStatus: DownloadStatusDto
}>()

const emit = defineEmits<{
  'update:viewMode': [mode: ViewMode]
  'update:visibility': [value: VisibilityFilter]
  'update:xRestrict': [value: number | null]
  'update:isDownloaded': [value: boolean | null]
  'update:availability': [value: AvailabilityFilter]
  'update:sortBy': [value: SortBy]
  'update:search': [value: string]
  'clear-artist': []
  'sync-incremental': []
  'sync-full': []
  'sync-cancel': []
  'download-cancel': []
  reconcile: []
  'open-folder': []
  'open-settings': []
}>()

const visibilityValue = computed({
  get: () => props.query.visibility ?? 'all',
  set: (value: string) => {
    emit('update:visibility', value === 'all' ? null : (value as 'show' | 'hide'))
  },
})

const restrictValue = computed({
  get: () =>
    props.query.xRestrict === null || props.query.xRestrict === undefined
      ? 'all'
      : String(props.query.xRestrict),
  set: (value: string) => {
    emit('update:xRestrict', value === 'all' ? null : Number(value))
  },
})

const downloadedValue = computed({
  get: () => {
    if (props.query.isDownloaded === null || props.query.isDownloaded === undefined) return 'all'
    return props.query.isDownloaded ? 'yes' : 'no'
  },
  set: (value: string) => {
    emit('update:isDownloaded', value === 'all' ? null : value === 'yes')
  },
})

const availabilityValue = computed({
  get: () => props.query.availability ?? 'available',
  set: (value: AvailabilityFilter) => {
    emit('update:availability', value)
  },
})

const sortValue = computed({
  get: () => props.query.sortBy,
  set: (value: SortBy) => {
    emit('update:sortBy', value)
  },
})

const searchValue = computed({
  get: () => props.query.search ?? '',
  set: (value: string) => {
    emit('update:search', value)
  },
})

const SYNC_PHASE_LABELS: Record<string, string> = {
  idle: '空闲',
  starting: '准备中',
  syncing_public: '公开收藏',
  syncing_private: '私密收藏',
  completed: '已完成',
  cancelled: '已取消',
  error: '出错',
}

const statusText = computed(() => {
  const parts: string[] = []

  if (props.syncStatus.isRunning) {
    const phaseLabel = SYNC_PHASE_LABELS[props.syncStatus.phase] ?? props.syncStatus.phase
    const total = props.syncStatus.totalEstimated
    const progress = total
      ? `${props.syncStatus.processedCount}/${total}`
      : String(props.syncStatus.processedCount)
    parts.push(`同步${phaseLabel} (${progress}) · +${props.syncStatus.newCount}`)
  }

  if (props.downloadStatus.isRunning) {
    const processed =
      props.downloadStatus.completedIllusts +
      props.downloadStatus.skippedIllusts +
      props.downloadStatus.failedIllusts
    parts.push(
      `下载中 ${processed}/${props.downloadStatus.totalIllusts} · 失败 ${props.downloadStatus.failedIllusts}`,
    )
  }

  if (parts.length > 0) {
    return parts.join(' ｜ ')
  }

  if (props.syncStatus.lastCompletedAt) {
    return `上次同步：新增 ${props.syncStatus.newCount} · 更新 ${props.syncStatus.updatedCount}`
  }
  return '就绪'
})

const isBusy = computed(() => props.syncStatus.isRunning || props.downloadStatus.isRunning)
</script>

<template>
  <header class="toolbar">
    <div class="toolbar-row">
      <div class="toolbar-left">
        <div class="brand">
          <span class="brand-dot" aria-hidden="true" />
          <span>Pixiv 收藏管理器</span>
          <span class="version-badge">v{{ appVersion }}</span>
        </div>

        <div class="segmented" role="tablist" aria-label="视图切换">
          <button
            type="button"
            role="tab"
            :aria-selected="viewMode === 'flat'"
            :class="{ active: viewMode === 'flat' }"
            @click="emit('update:viewMode', 'flat')"
          >
            平铺视图
          </button>
          <button
            type="button"
            role="tab"
            :aria-selected="viewMode === 'grouped'"
            :class="{ active: viewMode === 'grouped' }"
            @click="emit('update:viewMode', 'grouped')"
          >
            按画师分组
          </button>
        </div>

        <div class="status-pill" :class="{ running: isBusy }" :title="statusText">
          <span v-if="isBusy" class="pulse" aria-hidden="true" />
          <span>{{ statusText }}</span>
        </div>
      </div>

      <div class="toolbar-right">
        <button
          v-if="syncStatus.isRunning"
          type="button"
          class="btn btn-danger"
          @click="emit('sync-cancel')"
        >
          停止同步
        </button>
        <template v-else>
          <button type="button" class="btn btn-primary" @click="emit('sync-incremental')">
            增量同步
          </button>
          <button type="button" class="btn" @click="emit('sync-full')">
            全量同步
          </button>
        </template>

        <button
          v-if="downloadStatus.isRunning"
          type="button"
          class="btn btn-danger"
          @click="emit('download-cancel')"
        >
          停止下载
        </button>

        <button type="button" class="btn" @click="emit('open-folder')">
          打开下载目录
        </button>
        <button type="button" class="btn" @click="emit('reconcile')">
          一致性检查
        </button>
        <button type="button" class="btn" @click="emit('open-settings')">
          登录 / 设置
        </button>
      </div>
    </div>

    <div class="toolbar-row">
      <div class="toolbar-left">
        <label class="filter-label">
          <span>可见性</span>
          <select v-model="visibilityValue" class="control-select">
            <option value="all">全部</option>
            <option value="show">公开</option>
            <option value="hide">私密</option>
          </select>
        </label>

        <label class="filter-label">
          <span>分级</span>
          <select v-model="restrictValue" class="control-select">
            <option value="all">全部</option>
            <option value="0">全年龄</option>
            <option value="1">R-18</option>
            <option value="2">R-18G</option>
          </select>
        </label>

        <label class="filter-label">
          <span>状态</span>
          <select v-model="downloadedValue" class="control-select">
            <option value="all">全部</option>
            <option value="no">未下载</option>
            <option value="yes">已下载</option>
          </select>
        </label>

        <label class="filter-label">
          <span>有效性</span>
          <select v-model="availabilityValue" class="control-select" title="隐藏或查看已删除/非公开占位作品">
            <option value="available">隐藏失效/非公开</option>
            <option value="all">显示全部（含失效）</option>
            <option value="unavailable">仅看已失效/非公开</option>
          </select>
        </label>

        <label class="filter-label">
          <span>排序</span>
          <select v-model="sortValue" class="control-select">
            <option value="bookmark_desc">收藏时间（新→旧）</option>
            <option value="bookmark_asc">收藏时间（旧→新）</option>
            <option value="create_desc">发布时间（新→旧）</option>
            <option value="artist_asc">画师名（A→Z）</option>
          </select>
        </label>

        <button
          v-if="query.artistId !== null && query.artistId !== undefined"
          type="button"
          class="chip include"
          :title="`清除画师筛选：${selectedArtistName || query.artistId}`"
          @click="emit('clear-artist')"
        >
          <span>画师：{{ selectedArtistName || `UID ${query.artistId}` }}</span>
          <span aria-hidden="true">×</span>
        </button>
      </div>

      <div class="toolbar-right">
        <input
          v-model="searchValue"
          type="search"
          class="control-input search-input"
          placeholder="搜索标题、画师名或 ID..."
          aria-label="搜索标题、画师名或 ID"
        />
      </div>
    </div>
  </header>
</template>
