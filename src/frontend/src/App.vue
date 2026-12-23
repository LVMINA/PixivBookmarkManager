<script setup lang="ts">
import { onMounted } from 'vue'
import ArtistGroupedView from './components/ArtistGroupedView.vue'
import FlatGalleryView from './components/FlatGalleryView.vue'
import IllustLightbox from './components/IllustLightbox.vue'
import SelectionActionBar from './components/SelectionActionBar.vue'
import SettingsModal from './components/SettingsModal.vue'
import TagFilterSidebar from './components/TagFilterSidebar.vue'
import TopToolbar from './components/TopToolbar.vue'
import { useGalleryState } from './composables/useGalleryState'

const state = useGalleryState()

function handleSettingsSaved() {
  state.bumpThumbRefresh()
  state.infoBanner.value = '设置已保存'
}

onMounted(() => {
  void state.refreshStatuses()
  void state.refreshAll()
})
</script>

<template>
  <div class="app-shell">
    <TopToolbar
      :view-mode="state.viewMode.value"
      :query="state.query"
      :selected-artist-name="state.selectedArtistName.value"
      :app-version="state.appVersion.value"
      :sync-status="state.syncStatus.value"
      :download-status="state.downloadStatus.value"
      @update:view-mode="state.setViewMode"
      @update:visibility="state.setVisibility"
      @update:x-restrict="state.setXRestrict"
      @update:is-downloaded="state.setIsDownloaded"
      @update:availability="state.setAvailability"
      @update:sort-by="state.setSortBy"
      @update:search="state.setSearch"
      @clear-artist="state.setArtistFilter(null)"
      @sync-incremental="state.startSync(true)"
      @sync-full="state.startSync(false)"
      @sync-cancel="state.cancelSync"
      @download-cancel="state.cancelDownloads"
      @reconcile="state.reconcileLocal"
      @open-folder="state.openDownloadFolder"
      @open-settings="state.settingsOpen.value = true"
    />

    <div v-if="state.errorBanner.value" class="notice-banner error" role="alert">
      <span>{{ state.errorBanner.value }}</span>
      <button type="button" class="btn btn-ghost btn-sm" @click="state.errorBanner.value = null">
        关闭
      </button>
    </div>

    <div v-else-if="state.infoBanner.value" class="notice-banner info" role="status">
      <span>{{ state.infoBanner.value }}</span>
      <button type="button" class="btn btn-ghost btn-sm" @click="state.infoBanner.value = null">
        关闭
      </button>
    </div>

    <div class="app-body">
      <TagFilterSidebar
        :tag-search="state.tagSearch.value"
        :tag-mode="state.query.tagMode"
        :include-tags="state.query.includeTags"
        :exclude-tags="state.query.excludeTags"
        :facets="state.tagFacets.value"
        @update:tag-search="state.setTagSearch"
        @update:tag-mode="state.setTagMode"
        @toggle-include="state.toggleIncludeTag"
        @toggle-exclude="state.toggleExcludeTag"
        @clear-tags="state.clearTagFilters"
      />

      <main class="gallery-main">
        <FlatGalleryView
          v-if="state.viewMode.value === 'flat'"
          :result="state.illustsResult.value"
          :loading="state.loading.value"
          :selected-ids="state.selectedIds.value"
          :selection-mode="state.isSelectionMode.value"
          :active-tags="state.query.includeTags"
          :thumb-refresh-key="state.thumbRefreshKey.value"
          @open-viewer="state.openViewer"
          @toggle-select="state.toggleSelect"
          @toggle-tag="state.toggleIncludeTag"
          @filter-artist="state.setArtistFilter"
          @page-change="state.setPage"
          @open-settings="state.settingsOpen.value = true"
          @sync-incremental="state.startSync(true)"
        />

        <ArtistGroupedView
          v-else
          :result="state.artistGroupsResult.value"
          :loading="state.loading.value"
          :selected-ids="state.selectedIds.value"
          :selection-mode="state.isSelectionMode.value"
          :active-tags="state.query.includeTags"
          :thumb-refresh-key="state.thumbRefreshKey.value"
          @open-viewer="state.openViewer"
          @toggle-select="state.toggleSelect"
          @toggle-select-artist="state.toggleSelectArtist"
          @toggle-tag="state.toggleIncludeTag"
          @filter-artist="state.setArtistFilter"
          @page-change="state.setPage"
          @open-settings="state.settingsOpen.value = true"
        />
      </main>
    </div>

    <SelectionActionBar
      :selected-count="state.selectedCount.value"
      :hidden-selected-count="state.hiddenSelectedCount.value"
      :all-visible-selected="state.allVisibleSelected.value"
      :is-downloading="state.downloadStatus.value.isRunning"
      @toggle-select-all="state.toggleSelectAllVisible"
      @clear="state.clearSelection"
      @download="state.startDownloadSelected"
    />

    <IllustLightbox
      :illust="state.activeViewerIllust.value"
      :can-prev="state.canPrevViewer.value"
      :can-next="state.canNextViewer.value"
      :selected="
        state.activeViewerIllust.value
          ? state.selectedIds.value.has(state.activeViewerIllust.value.illustId)
          : false
      "
      :active-tags="state.query.includeTags"
      :download-status="state.downloadStatus.value"
      @close="state.closeViewer"
      @prev="state.openPrevViewer"
      @next="state.openNextViewer"
      @toggle-select="state.toggleSelect"
      @toggle-tag="state.toggleIncludeTag"
      @filter-artist="state.setArtistFilter"
      @download-one="(id, skip) => state.downloadSingleIllust(id, skip)"
    />

    <SettingsModal
      :open="state.settingsOpen.value"
      :app-version="state.appVersion.value"
      @close="state.settingsOpen.value = false"
      @saved="handleSettingsSaved"
      @cache-cleared="state.bumpThumbRefresh()"
    />
  </div>
</template>
