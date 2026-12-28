import { computed, onBeforeUnmount, reactive, ref } from 'vue'
import { apiClient } from '../api/client'
import type {
  ArtistGroupDto,
  ArtistGroupsResponse,
  AvailabilityFilter,
  DownloadStatusDto,
  IllustDto,
  IllustQueryRequest,
  PagedResult,
  SortBy,
  SyncStatusDto,
  TagFacetsResponse,
  TagMode,
  ViewMode,
  VisibilityFilter,
} from '../types/api'

const POLL_INTERVAL_MS = 1200
const MAX_CONSECUTIVE_POLL_ERRORS = 5

export function useGalleryState() {
  const viewMode = ref<ViewMode>('flat')
  const tagSearch = ref('')
  const selectedArtistName = ref<string | null>(null)
  const loading = ref(false)
  const errorBanner = ref<string | null>(null)
  const infoBanner = ref<string | null>(null)
  const settingsOpen = ref(false)
  const thumbRefreshKey = ref(0)
  const activeViewerIllustId = ref<number | null>(null)
  const appVersion = ref('1.4')

  const query = reactive<IllustQueryRequest>({
    visibility: null,
    xRestrict: null,
    isDownloaded: null,
    availability: 'available',
    artistId: null,
    search: '',
    tagMode: 'AND',
    includeTags: [],
    excludeTags: [],
    sortBy: 'bookmark_desc',
    page: 1,
    pageSize: 60,
  })

  const illustsResult = ref<PagedResult<IllustDto>>({
    items: [],
    totalCount: 0,
    page: 1,
    pageSize: 60,
  })

  const artistGroupsResult = ref<ArtistGroupsResponse>({
    groups: [],
    totalArtists: 0,
    totalIllusts: 0,
    page: 1,
    pageSize: 60,
  })

  const tagFacets = ref<TagFacetsResponse>({
    tags: [],
    matchedIllustCount: 0,
    totalDistinctTags: 0,
  })

  const selectedIds = ref<Set<number>>(new Set())

  const syncStatus = ref<SyncStatusDto>({
    isRunning: false,
    phase: 'idle',
    processedCount: 0,
    totalEstimated: null,
    newCount: 0,
    updatedCount: 0,
    lastError: null,
    lastCompletedAt: null,
  })

  const downloadStatus = ref<DownloadStatusDto>({
    isRunning: false,
    totalIllusts: 0,
    completedIllusts: 0,
    skippedIllusts: 0,
    failedIllusts: 0,
    currentIllustId: null,
    currentFileName: null,
    recentErrors: [],
    downloadRoot: null,
  })

  let pollTimer: number | null = null
  let pollingActive = false
  let pollInFlight = false
  let consecutivePollErrors = 0
  let unmounted = false

  let searchDebounceTimer: number | null = null
  let tagSearchDebounceTimer: number | null = null
  let requestSeq = 0
  let facetRequestSeq = 0

  const selectedCount = computed(() => selectedIds.value.size)
  const isSelectionMode = computed(() => selectedIds.value.size > 0)

  const visibleIllusts = computed<IllustDto[]>(() => {
    if (viewMode.value === 'flat') {
      return illustsResult.value.items
    }
    const list: IllustDto[] = []
    for (const group of artistGroupsResult.value.groups) {
      for (const illust of group.illusts) {
        list.push(illust)
      }
    }
    return list
  })

  const visibleIllustIds = computed<number[]>(() =>
    visibleIllusts.value.map((item) => item.illustId),
  )

  const activeViewerIndex = computed(() => {
    if (activeViewerIllustId.value === null) return -1
    return visibleIllusts.value.findIndex((item) => item.illustId === activeViewerIllustId.value)
  })

  const activeViewerIllust = computed<IllustDto | null>(() => {
    const idx = activeViewerIndex.value
    return idx >= 0 ? visibleIllusts.value[idx] : null
  })

  const canPrevViewer = computed(() => activeViewerIndex.value > 0)
  const canNextViewer = computed(
    () => activeViewerIndex.value >= 0 && activeViewerIndex.value < visibleIllusts.value.length - 1,
  )

  const visibleSelectedCount = computed(() => {
    let count = 0
    for (const id of visibleIllustIds.value) {
      if (selectedIds.value.has(id)) {
        count++
      }
    }
    return count
  })

  const hiddenSelectedCount = computed(() =>
    Math.max(0, selectedIds.value.size - visibleSelectedCount.value),
  )

  const allVisibleSelected = computed(() => {
    const ids = visibleIllustIds.value
    if (ids.length === 0) return false
    return visibleSelectedCount.value === ids.length
  })

  function normalizeQueryPayload(): IllustQueryRequest {
    const trimmedSearch = query.search?.trim() ?? ''
    return {
      visibility: query.visibility ?? null,
      xRestrict: query.xRestrict ?? null,
      isDownloaded: query.isDownloaded ?? null,
      availability: query.availability ?? 'available',
      artistId: query.artistId ?? null,
      search: trimmedSearch.length > 0 ? trimmedSearch : null,
      tagMode: query.tagMode,
      includeTags: [...query.includeTags],
      excludeTags: [...query.excludeTags],
      sortBy: query.sortBy,
      page: query.page,
      pageSize: query.pageSize,
    }
  }

  function extractErrorMessage(err: unknown): string {
    if (err instanceof Error) return err.message
    return '发生未知错误'
  }

  function clearBanners() {
    errorBanner.value = null
    infoBanner.value = null
  }

  function bumpThumbRefresh() {
    thumbRefreshKey.value += 1
  }

  async function refreshFacetsOnly() {
    const currentFacetSeq = ++facetRequestSeq
    try {
      const payload = normalizeQueryPayload()
      const facets = await apiClient.queryTagFacets(payload, tagSearch.value, 200)
      if (currentFacetSeq !== facetRequestSeq) return
      tagFacets.value = facets
    } catch (err) {
      if (currentFacetSeq !== facetRequestSeq) return
      errorBanner.value = `加载标签统计失败：${extractErrorMessage(err)}`
    }
  }

  async function refreshAll(options?: { preserveBanners?: boolean }) {
    const currentSeq = ++requestSeq
    const currentFacetSeq = ++facetRequestSeq
    loading.value = true
    if (!options?.preserveBanners) {
      errorBanner.value = null
    }
    try {
      const payload = normalizeQueryPayload()
      const facetsPromise = apiClient.queryTagFacets(payload, tagSearch.value, 200)

      if (viewMode.value === 'flat') {
        const [paged, facets] = await Promise.all([
          apiClient.queryIllusts(payload),
          facetsPromise,
        ])
        if (currentSeq !== requestSeq) return
        illustsResult.value = paged
        if (currentFacetSeq === facetRequestSeq) {
          tagFacets.value = facets
        }
      } else {
        const [groups, facets] = await Promise.all([
          apiClient.queryArtistGroups(payload),
          facetsPromise,
        ])
        if (currentSeq !== requestSeq) return
        artistGroupsResult.value = groups
        if (currentFacetSeq === facetRequestSeq) {
          tagFacets.value = facets
        }
      }
    } catch (err) {
      if (currentSeq !== requestSeq) return
      errorBanner.value = `加载收藏列表失败：${extractErrorMessage(err)}`
    } finally {
      if (currentSeq === requestSeq) {
        loading.value = false
      }
    }
  }

  async function refreshStatuses() {
    try {
      const [sync, dl, health] = await Promise.all([
        apiClient.getSyncStatus(),
        apiClient.getDownloadStatus(),
        apiClient.getHealth().catch(() => null),
      ])
      syncStatus.value = sync
      downloadStatus.value = dl
      if (health?.version) {
        appVersion.value = health.version
      }
      if (sync.isRunning || dl.isRunning) {
        ensurePolling()
      }
    } catch {
      // ignore initial status errors if backend is still starting
    }
  }

  function scheduleNextPoll() {
    if (!pollingActive || unmounted) return
    if (pollTimer !== null) {
      window.clearTimeout(pollTimer)
    }
    pollTimer = window.setTimeout(() => {
      pollTimer = null
      void runPollTick()
    }, POLL_INTERVAL_MS)
  }

  async function runPollTick() {
    if (!pollingActive || pollInFlight || unmounted) return
    pollInFlight = true

    const wasSyncRunning = syncStatus.value.isRunning
    const wasDlRunning = downloadStatus.value.isRunning

    try {
      const [sync, dl] = await Promise.all([
        apiClient.getSyncStatus(),
        apiClient.getDownloadStatus(),
      ])
      consecutivePollErrors = 0
      syncStatus.value = sync
      downloadStatus.value = dl

      const syncFinished = wasSyncRunning && !sync.isRunning
      const dlFinished = wasDlRunning && !dl.isRunning

      if (syncFinished) {
        if (sync.lastError) {
          errorBanner.value = `同步结束但出现错误：${sync.lastError}`
          infoBanner.value = null
        } else {
          infoBanner.value = `同步完成：新增 ${sync.newCount}，更新 ${sync.updatedCount}`
          errorBanner.value = null
          bumpThumbRefresh()
        }
        await refreshAll({ preserveBanners: true })
      }

      if (dlFinished) {
        const pathText = dl.downloadRoot ? `｜保存目录：${dl.downloadRoot}` : ''
        if (dl.failedIllusts > 0 || dl.recentErrors.length > 0) {
          const firstErr = dl.recentErrors[0] ?? '部分作品下载失败'
          errorBanner.value = `下载结束（存在异常）：成功 ${dl.completedIllusts}，跳过 ${dl.skippedIllusts}，失败 ${dl.failedIllusts}｜原因：${firstErr}${pathText}`
          infoBanner.value = null
        } else {
          infoBanner.value = `下载任务结束：成功 ${dl.completedIllusts}，跳过 ${dl.skippedIllusts}，失败 0${pathText}`
          errorBanner.value = null
        }
        await refreshAll({ preserveBanners: true })
      }

      if (!sync.isRunning && !dl.isRunning) {
        stopPolling()
      }
    } catch {
      consecutivePollErrors += 1
      if (consecutivePollErrors >= MAX_CONSECUTIVE_POLL_ERRORS) {
        stopPolling()
        errorBanner.value = '轮询本地服务状态连续失败，请检查服务运行状态后刷新页面。'
      }
    } finally {
      pollInFlight = false
      if (pollingActive) {
        scheduleNextPoll()
      }
    }
  }

  function ensurePolling() {
    if (pollingActive || unmounted) return
    pollingActive = true
    consecutivePollErrors = 0
    scheduleNextPoll()
  }

  function stopPolling() {
    pollingActive = false
    if (pollTimer !== null) {
      window.clearTimeout(pollTimer)
      pollTimer = null
    }
  }

  function resetPageAndRefresh() {
    query.page = 1
    void refreshAll()
  }

  // Unidirectional filter action methods
  function setVisibility(value: VisibilityFilter) {
    if (query.visibility === value) return
    query.visibility = value
    resetPageAndRefresh()
  }

  function setXRestrict(value: number | null) {
    if (query.xRestrict === value) return
    query.xRestrict = value
    resetPageAndRefresh()
  }

  function setIsDownloaded(value: boolean | null) {
    if (query.isDownloaded === value) return
    query.isDownloaded = value
    resetPageAndRefresh()
  }

  function setAvailability(value: AvailabilityFilter) {
    if (query.availability === value) return
    query.availability = value
    resetPageAndRefresh()
  }

  function openViewer(illustId: number) {
    activeViewerIllustId.value = illustId
  }

  function closeViewer() {
    activeViewerIllustId.value = null
  }

  function openPrevViewer() {
    const idx = activeViewerIndex.value
    if (idx > 0) {
      activeViewerIllustId.value = visibleIllusts.value[idx - 1].illustId
    }
  }

  function openNextViewer() {
    const idx = activeViewerIndex.value
    if (idx >= 0 && idx < visibleIllusts.value.length - 1) {
      activeViewerIllustId.value = visibleIllusts.value[idx + 1].illustId
    }
  }

  function setSortBy(value: SortBy) {
    if (query.sortBy === value) return
    query.sortBy = value
    resetPageAndRefresh()
  }

  function setSearch(value: string) {
    query.search = value
    if (searchDebounceTimer !== null) {
      window.clearTimeout(searchDebounceTimer)
    }
    searchDebounceTimer = window.setTimeout(() => {
      searchDebounceTimer = null
      resetPageAndRefresh()
    }, 280)
  }

  function setTagMode(mode: TagMode) {
    if (query.tagMode === mode) return
    query.tagMode = mode
    resetPageAndRefresh()
  }

  function setTagSearch(value: string) {
    tagSearch.value = value
    if (tagSearchDebounceTimer !== null) {
      window.clearTimeout(tagSearchDebounceTimer)
    }
    tagSearchDebounceTimer = window.setTimeout(() => {
      tagSearchDebounceTimer = null
      void refreshFacetsOnly()
    }, 220)
  }

  function setArtistFilter(artistId: number | null, artistName?: string | null) {
    if (query.artistId === artistId) return
    query.artistId = artistId
    selectedArtistName.value = artistId !== null ? (artistName ?? `UID ${artistId}`) : null
    resetPageAndRefresh()
  }

  function toggleIncludeTag(name: string) {
    const includeIdx = query.includeTags.indexOf(name)
    if (includeIdx >= 0) {
      query.includeTags.splice(includeIdx, 1)
    } else {
      const excludeIdx = query.excludeTags.indexOf(name)
      if (excludeIdx >= 0) {
        query.excludeTags.splice(excludeIdx, 1)
      }
      query.includeTags.push(name)
    }
    resetPageAndRefresh()
  }

  function toggleExcludeTag(name: string) {
    const excludeIdx = query.excludeTags.indexOf(name)
    if (excludeIdx >= 0) {
      query.excludeTags.splice(excludeIdx, 1)
    } else {
      const includeIdx = query.includeTags.indexOf(name)
      if (includeIdx >= 0) {
        query.includeTags.splice(includeIdx, 1)
      }
      query.excludeTags.push(name)
    }
    resetPageAndRefresh()
  }

  function clearTagFilters() {
    if (query.includeTags.length === 0 && query.excludeTags.length === 0) return
    query.includeTags = []
    query.excludeTags = []
    resetPageAndRefresh()
  }

  function toggleSelect(illustId: number) {
    const next = new Set(selectedIds.value)
    if (next.has(illustId)) {
      next.delete(illustId)
    } else {
      next.add(illustId)
    }
    selectedIds.value = next
  }

  function toggleSelectArtist(group: ArtistGroupDto) {
    const ids = group.illusts.map((item) => item.illustId)
    if (ids.length === 0) return
    const next = new Set(selectedIds.value)
    const allSelected = ids.every((id) => next.has(id))
    for (const id of ids) {
      if (allSelected) {
        next.delete(id)
      } else {
        next.add(id)
      }
    }
    selectedIds.value = next
  }

  function toggleSelectAllVisible() {
    const ids = visibleIllustIds.value
    if (ids.length === 0) return
    const next = new Set(selectedIds.value)
    if (allVisibleSelected.value) {
      for (const id of ids) {
        next.delete(id)
      }
    } else {
      for (const id of ids) {
        next.add(id)
      }
    }
    selectedIds.value = next
  }

  function clearSelection() {
    if (selectedIds.value.size === 0) return
    selectedIds.value = new Set()
  }

  function setViewMode(mode: ViewMode) {
    if (viewMode.value === mode) return
    viewMode.value = mode
    query.page = 1
    void refreshAll()
  }

  function setPage(page: number) {
    const total =
      viewMode.value === 'flat'
        ? illustsResult.value.totalCount
        : artistGroupsResult.value.totalArtists
    const maxPage = Math.max(1, Math.ceil(total / Math.max(1, query.pageSize)))
    const target = Math.min(Math.max(1, page), maxPage)
    if (target === query.page) return
    query.page = target
    void refreshAll()
  }

  async function startSync(incremental: boolean) {
    clearBanners()
    try {
      const status = await apiClient.startSync({
        incremental,
        includePublic: true,
        includePrivate: true,
      })
      syncStatus.value = status
      infoBanner.value = incremental ? '已启动增量同步任务' : '已启动全量同步任务'
      ensurePolling()
    } catch (err) {
      errorBanner.value = `启动同步失败：${extractErrorMessage(err)}`
    }
  }

  async function cancelSync() {
    try {
      syncStatus.value = await apiClient.cancelSync()
    } catch (err) {
      errorBanner.value = `取消同步失败：${extractErrorMessage(err)}`
    }
  }

  async function startDownloadSelected() {
    if (selectedIds.value.size === 0) return
    clearBanners()
    try {
      const status = await apiClient.startDownloads({
        illustIds: Array.from(selectedIds.value),
        skipExisting: true,
      })
      downloadStatus.value = status
      infoBanner.value = `已提交 ${selectedIds.value.size} 张作品至按画师分目录下载队列`
      ensurePolling()
    } catch (err) {
      errorBanner.value = `启动下载失败：${extractErrorMessage(err)}`
    }
  }

  async function downloadSingleIllust(illustId: number, skipExisting = true) {
    clearBanners()
    try {
      const status = await apiClient.startDownloads({
        illustIds: [illustId],
        skipExisting,
      })
      downloadStatus.value = status
      infoBanner.value = `已提交作品 #${illustId} 至下载队列`
      ensurePolling()
    } catch (err) {
      errorBanner.value = `启动下载失败：${extractErrorMessage(err)}`
    }
  }

  async function cancelDownloads() {
    try {
      downloadStatus.value = await apiClient.cancelDownloads()
    } catch (err) {
      errorBanner.value = `取消下载失败：${extractErrorMessage(err)}`
    }
  }

  async function reconcileLocal() {
    clearBanners()
    try {
      const result = await apiClient.reconcileDownloads()
      infoBanner.value = `一致性检查完成：扫描 ${result.scannedFiles} 个文件，完整匹配 ${result.matchedIllusts} 作品，新标记已下载 ${result.newlyMarkedDownloaded}，标记缺失 ${result.markedMissing}`
      await refreshAll({ preserveBanners: true })
    } catch (err) {
      errorBanner.value = `一致性检查失败：${extractErrorMessage(err)}`
    }
  }

  async function openDownloadFolder() {
    try {
      const res = await apiClient.openDownloadFolder()
      infoBanner.value = `已打开下载目录：${res.path}`
    } catch (err) {
      errorBanner.value = `打开下载目录失败：${extractErrorMessage(err)}`
    }
  }

  function handleGlobalKeydown(event: KeyboardEvent) {
    if (event.key !== 'Escape') return
    if (activeViewerIllustId.value !== null || settingsOpen.value) return
    if (selectedIds.value.size === 0) return

    event.preventDefault()
    clearSelection()
  }

  window.addEventListener('keydown', handleGlobalKeydown)

  onBeforeUnmount(() => {
    unmounted = true
    window.removeEventListener('keydown', handleGlobalKeydown)
    stopPolling()
    if (searchDebounceTimer !== null) window.clearTimeout(searchDebounceTimer)
    if (tagSearchDebounceTimer !== null) window.clearTimeout(tagSearchDebounceTimer)
  })

  return {
    viewMode,
    query,
    tagSearch,
    selectedArtistName,
    loading,
    errorBanner,
    infoBanner,
    settingsOpen,
    thumbRefreshKey,
    appVersion,
    activeViewerIllustId,
    activeViewerIllust,
    activeViewerIndex,
    canPrevViewer,
    canNextViewer,
    illustsResult,
    artistGroupsResult,
    tagFacets,
    selectedIds,
    selectedCount,
    isSelectionMode,
    hiddenSelectedCount,
    visibleIllusts,
    visibleIllustIds,
    allVisibleSelected,
    syncStatus,
    downloadStatus,
    clearBanners,
    bumpThumbRefresh,
    refreshAll,
    refreshStatuses,
    resetPageAndRefresh,
    setVisibility,
    setXRestrict,
    setIsDownloaded,
    setAvailability,
    setSortBy,
    setSearch,
    setTagMode,
    setTagSearch,
    setArtistFilter,
    setViewMode,
    setPage,
    openViewer,
    closeViewer,
    openPrevViewer,
    openNextViewer,
    toggleIncludeTag,
    toggleExcludeTag,
    clearTagFilters,
    toggleSelect,
    toggleSelectArtist,
    toggleSelectAllVisible,
    clearSelection,
    startSync,
    cancelSync,
    startDownloadSelected,
    downloadSingleIllust,
    cancelDownloads,
    reconcileLocal,
    openDownloadFolder,
  }
}
