<script setup lang="ts">
import { computed } from 'vue'
import type { TagFacetsResponse, TagMode } from '../types/api'

const props = defineProps<{
  tagSearch: string
  tagMode: TagMode
  includeTags: string[]
  excludeTags: string[]
  facets: TagFacetsResponse
}>()

const emit = defineEmits<{
  'update:tagSearch': [value: string]
  'update:tagMode': [mode: TagMode]
  'toggle-include': [name: string]
  'toggle-exclude': [name: string]
  'clear-tags': []
}>()

const hasActiveTags = computed(() => props.includeTags.length > 0 || props.excludeTags.length > 0)
</script>

<template>
  <aside class="sidebar" aria-label="标签筛选栏">
    <div class="sidebar-header">
      <div class="sidebar-title-row">
        <span class="sidebar-title">标签筛选</span>
        <button
          type="button"
          class="btn btn-ghost btn-sm"
          :disabled="!hasActiveTags"
          @click="emit('clear-tags')"
        >
          清空标签
        </button>
      </div>

      <input
        :value="tagSearch"
        type="search"
        class="control-input"
        placeholder="搜索 Tag（支持中/日文）"
        aria-label="搜索标签"
        @input="emit('update:tagSearch', ($event.target as HTMLInputElement).value)"
      />

      <div class="segmented" style="width: 100%" role="group" aria-label="标签组合逻辑">
        <button
          type="button"
          style="flex: 1"
          :class="{ active: tagMode === 'AND' }"
          @click="emit('update:tagMode', 'AND')"
        >
          AND 交集
        </button>
        <button
          type="button"
          style="flex: 1"
          :class="{ active: tagMode === 'OR' }"
          @click="emit('update:tagMode', 'OR')"
        >
          OR 并集
        </button>
      </div>

      <div class="sidebar-meta">
        <span>命中 {{ facets.matchedIllustCount }} 张</span>
        <span>{{ facets.totalDistinctTags }} 个标签</span>
      </div>

      <div v-if="hasActiveTags" class="chip-group">
        <button
          v-for="tag in includeTags"
          :key="`inc-${tag}`"
          type="button"
          class="chip include"
          :title="`移除包含标签：${tag}`"
          @click="emit('toggle-include', tag)"
        >
          <span>+ {{ tag }}</span>
          <span aria-hidden="true">×</span>
        </button>
        <button
          v-for="tag in excludeTags"
          :key="`exc-${tag}`"
          type="button"
          class="chip exclude"
          :title="`移除排除标签：${tag}`"
          @click="emit('toggle-exclude', tag)"
        >
          <span>− {{ tag }}</span>
          <span aria-hidden="true">×</span>
        </button>
      </div>
    </div>

    <div class="tag-list">
      <div v-if="facets.tags.length === 0" class="empty-state" style="padding: 28px 12px; border: none">
        <p style="font-size: 12.5px">暂无匹配标签</p>
      </div>

      <div
        v-for="tag in facets.tags"
        :key="tag.tagId"
        class="tag-row"
        :class="{ selected: tag.selected }"
      >
        <button
          type="button"
          class="tag-main-btn"
          :title="tag.nameZh ? `${tag.name} (${tag.nameZh})` : tag.name"
          @click="emit('toggle-include', tag.name)"
        >
          <span class="tag-names">
            <span class="tag-name-primary">{{ tag.name }}</span>
            <span v-if="tag.nameZh" class="tag-name-zh">{{ tag.nameZh }}</span>
          </span>
          <span class="tag-count">{{ tag.count }}</span>
        </button>
        <button
          type="button"
          class="tag-exclude-btn"
          :aria-label="`排除标签 ${tag.name}`"
          :title="`排除 ${tag.name} (NOT)`"
          @click="emit('toggle-exclude', tag.name)"
        >
          −
        </button>
      </div>
    </div>
  </aside>
</template>
