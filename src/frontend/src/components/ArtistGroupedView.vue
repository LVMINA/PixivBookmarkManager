<script setup lang="ts">
import { computed, ref } from 'vue'
import type { ArtistGroupDto, ArtistGroupsResponse } from '../types/api'
import IllustCard from './IllustCard.vue'

const props = defineProps<{
  result: ArtistGroupsResponse
  loading: boolean
  selectedIds: Set<number>
  selectionMode: boolean
  activeTags: string[]
  thumbRefreshKey: number
}>()

const emit = defineEmits<{
  'open-viewer': [illustId: number]
  'toggle-select': [illustId: number]
  'toggle-select-artist': [group: ArtistGroupDto]
  'toggle-tag': [tagName: string]
  'filter-artist': [artistId: number, artistName: string]
  'page-change': [page: number]
  'open-settings': []
}>()

const totalPages = computed(() =>
  Math.max(1, Math.ceil(props.result.totalArtists / Math.max(1, props.result.pageSize || 60))),
)

const collapsedArtistIds = ref<Set<number>>(new Set())

function isCollapsed(userId: number): boolean {
  return collapsedArtistIds.value.has(userId)
}

function toggleCollapse(userId: number) {
  const next = new Set(collapsedArtistIds.value)
  if (next.has(userId)) {
    next.delete(userId)
  } else {
    next.add(userId)
  }
  collapsedArtistIds.value = next
}

function isArtistFullySelected(group: ArtistGroupDto): boolean {
  if (group.illusts.length === 0) return false
  return group.illusts.every((item) => props.selectedIds.has(item.illustId))
}
</script>

<template>
  <section aria-label="按画师分组视图">
    <div class="artist-summary-bar">
      <span>共 {{ result.totalArtists }} 位画师，{{ result.totalIllusts }} 张作品</span>
      <span v-if="loading">正在加载...</span>
    </div>

    <div v-if="!loading && result.groups.length === 0" class="empty-state">
      <h3>暂无画师分组数据</h3>
      <p>尝试放宽筛选条件，或先前往「登录 / 设置」登录 Pixiv 账号并同步收藏。</p>
      <button type="button" class="btn btn-primary" @click="emit('open-settings')">
        登录 / 设置
      </button>
    </div>

    <div v-for="group in result.groups" :key="group.userId" class="artist-group">
      <div class="artist-group-header" @click="toggleCollapse(group.userId)">
        <div class="artist-group-info">
          <span
            class="artist-chevron"
            :class="{ collapsed: isCollapsed(group.userId) }"
            aria-hidden="true"
          >
            ▾
          </span>
          <span class="artist-name">{{ group.userName }}</span>
          <span class="artist-uid">UID: {{ group.userId }}</span>
          <span class="artist-stats">
            命中 {{ group.matchedCount }} / 总计 {{ group.totalCount }} 张（已下载 {{ group.downloadedCount }}）
          </span>
        </div>

        <button
          type="button"
          class="btn btn-sm"
          @click.stop="emit('toggle-select-artist', group)"
        >
          {{ isArtistFullySelected(group) ? '取消全选' : '全选该画师' }}
        </button>
      </div>

      <div v-if="!isCollapsed(group.userId)" class="artist-group-body">
        <div class="illust-grid">
          <IllustCard
            v-for="illust in group.illusts"
            :key="illust.illustId"
            :illust="illust"
            :selected="selectedIds.has(illust.illustId)"
            :selection-mode="selectionMode"
            :active-tags="activeTags"
            :thumb-refresh-key="thumbRefreshKey"
            @open-viewer="emit('open-viewer', $event)"
            @toggle-select="emit('toggle-select', $event)"
            @toggle-tag="emit('toggle-tag', $event)"
            @filter-artist="(uid, name) => emit('filter-artist', uid, name)"
          />
        </div>
      </div>
    </div>

    <nav v-if="totalPages > 1" class="pagination" aria-label="画师分页导航">
      <button
        type="button"
        class="btn btn-sm"
        :disabled="result.page <= 1 || loading"
        @click="emit('page-change', result.page - 1)"
      >
        上一页
      </button>
      <span>第 {{ result.page }} / {{ totalPages }} 页</span>
      <button
        type="button"
        class="btn btn-sm"
        :disabled="result.page >= totalPages || loading"
        @click="emit('page-change', result.page + 1)"
      >
        下一页
      </button>
    </nav>
  </section>
</template>
