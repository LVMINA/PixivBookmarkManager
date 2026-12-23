<script setup lang="ts">
import { computed } from 'vue'
import type { IllustDto, PagedResult } from '../types/api'
import IllustCard from './IllustCard.vue'

const props = defineProps<{
  result: PagedResult<IllustDto>
  loading: boolean
  selectedIds: Set<number>
  selectionMode: boolean
  activeTags: string[]
  thumbRefreshKey: number
}>()

const emit = defineEmits<{
  'open-viewer': [illustId: number]
  'toggle-select': [illustId: number]
  'toggle-tag': [tagName: string]
  'filter-artist': [artistId: number, artistName: string]
  'page-change': [page: number]
  'open-settings': []
  'sync-incremental': []
}>()

const totalPages = computed(() =>
  Math.max(1, Math.ceil(props.result.totalCount / Math.max(1, props.result.pageSize))),
)
</script>

<template>
  <section aria-label="平铺作品列表">
    <div class="gallery-toolbar-info">
      <span>共 {{ result.totalCount }} 张作品</span>
      <span v-if="loading">正在加载...</span>
    </div>

    <div v-if="!loading && result.items.length === 0" class="empty-state">
      <h3>暂无符合条件的作品</h3>
      <p>
        如果是首次使用，请点击「登录 / 设置」通过官方窗口安全登录 Pixiv 账号，再执行「增量同步」或「全量同步」拉取收藏列表。
      </p>
      <div style="display: flex; gap: 8px; margin-top: 6px">
        <button type="button" class="btn btn-primary" @click="emit('open-settings')">
          登录 / 设置
        </button>
        <button type="button" class="btn" @click="emit('sync-incremental')">
          立即增量同步
        </button>
      </div>
    </div>

    <div v-else class="illust-grid">
      <IllustCard
        v-for="illust in result.items"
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

    <nav v-if="totalPages > 1" class="pagination" aria-label="分页导航">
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
