import type {
  ArtistGroupsResponse,
  AuthCapabilitiesDto,
  BatchDownloadRequest,
  CacheStatsDto,
  ClearCacheResultDto,
  ConnectionTestResult,
  DownloadStatusDto,
  HealthResponse,
  IllustDto,
  IllustMediaDetailDto,
  IllustQueryRequest,
  PagedResult,
  ReconcileResultDto,
  SettingsDto,
  SyncRequest,
  SyncStatusDto,
  TagFacetsResponse,
} from '../types/api'

export class ApiError extends Error {
  readonly status: number

  constructor(status: number, message: string) {
    super(message)
    this.name = 'ApiError'
    this.status = status
  }
}

async function request<T>(url: string, init?: RequestInit): Promise<T> {
  const headers: Record<string, string> = {
    Accept: 'application/json',
  }
  if (init?.body !== undefined) {
    headers['Content-Type'] = 'application/json'
  }

  const response = await fetch(url, {
    ...init,
    headers: {
      ...headers,
      ...(init?.headers as Record<string, string> | undefined),
    },
  })

  if (!response.ok) {
    let message = `请求失败 (${response.status})`
    try {
      const contentType = response.headers.get('content-type') ?? ''
      if (contentType.includes('application/json')) {
        const body = (await response.json()) as { message?: string; error?: string; title?: string }
        message = body.message ?? body.error ?? body.title ?? message
      } else {
        const text = (await response.text()).trim()
        if (text) message = text
      }
    } catch {
      // keep fallback error message
    }
    throw new ApiError(response.status, message)
  }

  if (response.status === 204) {
    return undefined as T
  }

  return (await response.json()) as T
}

export function getThumbUrl(illustId: number): string {
  return `/api/media/thumb/${illustId}`
}

export const apiClient = {
  getHealth(): Promise<HealthResponse> {
    return request<HealthResponse>('/api/health')
  },

  getAuthCapabilities(): Promise<AuthCapabilitiesDto> {
    return request<AuthCapabilitiesDto>('/api/auth/capabilities')
  },

  startInteractiveLogin(proxyUrl?: string): Promise<ConnectionTestResult> {
    return request<ConnectionTestResult>('/api/auth/login', {
      method: 'POST',
      body: JSON.stringify({ proxyUrl: proxyUrl ?? null }),
    })
  },

  logout(): Promise<{ success: boolean }> {
    return request<{ success: boolean }>('/api/auth/logout', {
      method: 'POST',
    })
  },

  getIllustMedia(illustId: number): Promise<IllustMediaDetailDto> {
    return request<IllustMediaDetailDto>(`/api/illusts/${illustId}/media`)
  },

  getSettings(): Promise<SettingsDto> {
    return request<SettingsDto>('/api/settings')
  },

  updateSettings(settings: SettingsDto): Promise<SettingsDto> {
    return request<SettingsDto>('/api/settings', {
      method: 'PUT',
      body: JSON.stringify(settings),
    })
  },

  testConnection(settings?: Partial<SettingsDto>): Promise<ConnectionTestResult> {
    return request<ConnectionTestResult>('/api/settings/test', {
      method: 'POST',
      body: settings ? JSON.stringify(settings) : undefined,
    })
  },

  getSyncStatus(): Promise<SyncStatusDto> {
    return request<SyncStatusDto>('/api/sync/status')
  },

  startSync(payload: SyncRequest): Promise<SyncStatusDto> {
    return request<SyncStatusDto>('/api/sync/start', {
      method: 'POST',
      body: JSON.stringify(payload),
    })
  },

  cancelSync(): Promise<SyncStatusDto> {
    return request<SyncStatusDto>('/api/sync/cancel', {
      method: 'POST',
    })
  },

  queryIllusts(query: IllustQueryRequest): Promise<PagedResult<IllustDto>> {
    return request<PagedResult<IllustDto>>('/api/illusts/query', {
      method: 'POST',
      body: JSON.stringify(query),
    })
  },

  queryArtistGroups(query: IllustQueryRequest): Promise<ArtistGroupsResponse> {
    return request<ArtistGroupsResponse>('/api/artists/groups', {
      method: 'POST',
      body: JSON.stringify(query),
    })
  },

  queryTagFacets(
    query: IllustQueryRequest,
    tagSearch = '',
    limit = 200,
  ): Promise<TagFacetsResponse> {
    const params = new URLSearchParams()
    if (tagSearch.trim()) {
      params.set('tagSearch', tagSearch.trim())
    }
    params.set('limit', String(limit))
    return request<TagFacetsResponse>(`/api/tags/facets?${params.toString()}`, {
      method: 'POST',
      body: JSON.stringify(query),
    })
  },

  getDownloadStatus(): Promise<DownloadStatusDto> {
    return request<DownloadStatusDto>('/api/downloads/status')
  },

  startDownloads(payload: BatchDownloadRequest): Promise<DownloadStatusDto> {
    return request<DownloadStatusDto>('/api/downloads/start', {
      method: 'POST',
      body: JSON.stringify(payload),
    })
  },

  cancelDownloads(): Promise<DownloadStatusDto> {
    return request<DownloadStatusDto>('/api/downloads/cancel', {
      method: 'POST',
    })
  },

  reconcileDownloads(): Promise<ReconcileResultDto> {
    return request<ReconcileResultDto>('/api/downloads/reconcile', {
      method: 'POST',
    })
  },

  openDownloadFolder(): Promise<{ path: string }> {
    return request<{ path: string }>('/api/downloads/open-folder', {
      method: 'POST',
    })
  },

  getCacheStats(): Promise<CacheStatsDto> {
    return request<CacheStatsDto>('/api/cache/stats')
  },

  clearAllCache(): Promise<ClearCacheResultDto> {
    return request<ClearCacheResultDto>('/api/cache/clear', {
      method: 'POST',
    })
  },

  openDataDirectory(): Promise<{ path: string }> {
    return request<{ path: string }>('/api/cache/open-data-dir', {
      method: 'POST',
    })
  },
}
