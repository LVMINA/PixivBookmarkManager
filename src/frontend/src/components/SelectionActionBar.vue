<script setup lang="ts">
defineProps<{
  selectedCount: number
  hiddenSelectedCount: number
  allVisibleSelected: boolean
  isDownloading: boolean
}>()

const emit = defineEmits<{
  'toggle-select-all': []
  clear: []
  download: []
}>()
</script>

<template>
  <div v-if="selectedCount > 0" class="selection-bar" role="region" aria-label="批量操作栏">
    <span class="selection-count">
      已选择 {{ selectedCount }} 张作品
      <span v-if="hiddenSelectedCount > 0" class="selection-hidden-note">
        （含 {{ hiddenSelectedCount }} 张未在当前视图）
      </span>
    </span>
    <button type="button" class="btn btn-sm" @click="emit('toggle-select-all')">
      {{ allVisibleSelected ? '取消全选当前页' : '全选当前页' }}
    </button>
    <button type="button" class="btn btn-ghost btn-sm" @click="emit('clear')">
      清空选择
    </button>
    <button
      type="button"
      class="btn btn-primary btn-sm"
      :disabled="isDownloading"
      @click="emit('download')"
    >
      {{ isDownloading ? '下载进行中...' : '按画师分目录批量下载' }}
    </button>
  </div>
</template>
