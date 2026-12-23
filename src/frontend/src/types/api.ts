export type ViewMode = 'flat' | 'grouped'
export type VisibilityFilter = 'show' | 'hide' | null
export type AvailabilityFilter = 'available' | 'all' | 'unavailable'
export type TagMode = 'AND' | 'OR'
export type SortBy = 'bookmark_desc' | 'bookmark_asc' | 'create_desc' | 'artist_asc'

export interface HealthResponse {
  status: string
  app: string
  url: string
  version?: string
}

export interface IllustTagDto {
  tagId: number
  name: string
  nameZh?: string | null
  nameEn?: string | null
}

export interface IllustDto {
  illustId: number
  userId: number
  userName: string
  title: string
  illustType: number
  pageCount: number
  xRestrict: number
  visibility: 'show' | 'hide' | string
  bookmarkId: number
  thumbUrl: string
  width: number
  height: number
  isAvailable: boolean
  isDownloaded: boolean
  createDate: string
  tags: IllustTagDto[]
}

export interface IllustQueryRequest {
  visibility?: 'show' | 'hide' | null
  xRestrict?: number | null
  isDownloaded?: boolean | null
  availability?: AvailabilityFilter
  artistId?: number | null
  search?: string | null
  tagMode: TagMode
  includeTags: string[]
  excludeTags: string[]
  sortBy: SortBy
  page: number
  pageSize: number
}

export interface PagedResult<T> {
  items: T[]
  totalCount: number
  page: number
  pageSize: number
}

export interface ArtistGroupDto {
  userId: number
  userName: string
  folderName?: string | null
  matchedCount: number
  totalCount: number
  downloadedCount: number
  illusts: IllustDto[]
}

export interface ArtistGroupsResponse {
  groups: ArtistGroupDto[]
  totalArtists: number
  totalIllusts: number
  page: number
  pageSize: number
}

export interface TagFacetItemDto {
  tagId: number
  name: string
  nameZh?: string | null
  nameEn?: string | null
  count: number
  selected: boolean
  excluded: boolean
}

export interface TagFacetsResponse {
  tags: TagFacetItemDto[]
  matchedIllustCount: number
  totalDistinctTags: number
}

export interface SettingsDto {
  phpSessId: string
  proxyUrl: string
  downloadRoot: string
  folderTemplate: string
  fileTemplate: string
  ffmpegPath: string
  ugoiraFormat: 'mp4' | 'gif' | 'webm' | string
  downloadConcurrency: number
  syncDelayMinMs: number
  syncDelayMaxMs: number
  listenPort: number
  hasCookie: boolean
  clearCookie?: boolean
}

export interface ConnectionTestResult {
  success: boolean
  userId?: number | null
  userName?: string | null
  message: string
}

export interface SyncRequest {
  incremental: boolean
  includePublic: boolean
  includePrivate: boolean
}

export interface SyncStatusDto {
  isRunning: boolean
  phase: string
  processedCount: number
  totalEstimated?: number | null
  newCount: number
  updatedCount: number
  lastError?: string | null
  lastCompletedAt?: string | null
}

export interface BatchDownloadRequest {
  illustIds: number[]
  skipExisting: boolean
}

export interface DownloadStatusDto {
  isRunning: boolean
  totalIllusts: number
  completedIllusts: number
  skippedIllusts: number
  failedIllusts: number
  currentIllustId?: number | null
  currentFileName?: string | null
  recentErrors: string[]
  downloadRoot?: string | null
}

export interface ReconcileResultDto {
  scannedFiles: number
  matchedIllusts: number
  newlyMarkedDownloaded: number
  markedMissing: number
}

export interface IllustPageMediaDto {
  pageIndex: number
  mediaUrl: string
  source: 'local' | 'remote' | string
  mediaKind: 'image' | 'video' | string
  contentType?: string | null
}

export interface IllustMediaDetailDto {
  illustId: number
  illustType: number
  pageCount: number
  isAvailable: boolean
  isDownloaded: boolean
  pages: IllustPageMediaDto[]
  note?: string | null
}

export interface AuthCapabilitiesDto {
  interactiveLoginSupported: boolean
}

export interface CacheStatsDto {
  dataDirectory: string
  thumbCacheDir: string
  thumbFileCount: number
  thumbTotalBytes: number
  pageCacheDir: string
  pageFileCount: number
  pageTotalBytes: number
  totalFileCount: number
  totalBytes: number
}

export interface ClearCacheResultDto {
  deletedFiles: number
  freedBytes: number
  failedFiles: number
  remaining: CacheStatsDto
}
