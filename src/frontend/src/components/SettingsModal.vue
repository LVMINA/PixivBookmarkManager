<script setup lang="ts">
import { onBeforeUnmount, reactive, ref, watch } from 'vue'
import { apiClient } from '../api/client'
import type { CacheStatsDto, ConnectionTestResult, SettingsDto } from '../types/api'

const props = defineProps<{
  open: boolean
  appVersion: string
}>()

const emit = defineEmits<{
  close: []
  saved: []
  'cache-cleared': []
}>()

const form = reactive<SettingsDto>({
  phpSessId: '',
  proxyUrl: '',
  downloadRoot: '',
  folderTemplate: '{UserId}_{UserName}',
  fileTemplate: '{IllustId}_p{PageIndex}',
  ffmpegPath: 'ffmpeg',
  ugoiraFormat: 'mp4',
  downloadConcurrency: 2,
  syncDelayMinMs: 800,
  syncDelayMaxMs: 1600,
  listenPort: 18765,
  hasCookie: false,
  clearCookie: false,
})

const loading = ref(false)
const saving = ref(false)
const testing = ref(false)
const loggingIn = ref(false)
const loggingOut = ref(false)
const interactiveLoginSupported = ref(false)
const loadError = ref<string | null>(null)
const testResult = ref<ConnectionTestResult | null>(null)

const cacheStats = ref<CacheStatsDto | null>(null)
const cacheLoading = ref(false)
const clearingCache = ref(false)
const clearCacheConfirmOpen = ref(false)
const cacheNotice = ref<string | null>(null)

function formatBytes(bytes: number): string {
  if (!bytes || bytes <= 0) return '0 B'
  if (bytes < 1024) return `${bytes} B`
  if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(1)} KB`
  if (bytes < 1024 * 1024 * 1024) return `${(bytes / (1024 * 1024)).toFixed(2)} MB`
  return `${(bytes / (1024 * 1024 * 1024)).toFixed(2)} GB`
}

function applySettings(data: SettingsDto) {
  form.phpSessId = ''
  form.proxyUrl = data.proxyUrl
  form.downloadRoot = data.downloadRoot
  form.folderTemplate = data.folderTemplate
  form.fileTemplate = data.fileTemplate
  form.ffmpegPath = data.ffmpegPath
  form.ugoiraFormat = data.ugoiraFormat
  form.downloadConcurrency = data.downloadConcurrency
  form.syncDelayMinMs = data.syncDelayMinMs
  form.syncDelayMaxMs = data.syncDelayMaxMs
  form.listenPort = data.listenPort
  form.hasCookie = data.hasCookie
  form.clearCookie = false
}

async function refreshCacheStats() {
  cacheLoading.value = true
  try {
    cacheStats.value = await apiClient.getCacheStats()
  } catch {
    // non-fatal
  } finally {
    cacheLoading.value = false
  }
}

async function fetchSettings() {
  loading.value = true
  loadError.value = null
  testResult.value = null
  cacheNotice.value = null
  clearCacheConfirmOpen.value = false
  try {
    const [data, caps, stats] = await Promise.all([
      apiClient.getSettings(),
      apiClient.getAuthCapabilities().catch(() => ({ interactiveLoginSupported: false })),
      apiClient.getCacheStats().catch(() => null),
    ])
    applySettings(data)
    interactiveLoginSupported.value = caps.interactiveLoginSupported
    cacheStats.value = stats
  } catch (err) {
    loadError.value = err instanceof Error ? err.message : '加载设置失败'
  } finally {
    loading.value = false
  }
}

async function handleInteractiveLogin() {
  loggingIn.value = true
  loadError.value = null
  testResult.value = null
  try {
    const res = await apiClient.startInteractiveLogin(form.proxyUrl)
    testResult.value = res
    if (res.success) {
      form.hasCookie = true
      form.clearCookie = false
      form.phpSessId = ''
    }
  } catch (err) {
    testResult.value = {
      success: false,
      message: err instanceof Error ? err.message : '官方窗口登录失败',
    }
  } finally {
    loggingIn.value = false
  }
}

async function handleLogout() {
  loggingOut.value = true
  loadError.value = null
  testResult.value = null
  try {
    await apiClient.logout()
    form.hasCookie = false
    form.clearCookie = false
    form.phpSessId = ''
    testResult.value = {
      success: true,
      message: '已退出登录并清除本地会话与浏览器登录缓存。',
    }
  } catch (err) {
    loadError.value = err instanceof Error ? err.message : '退出登录失败'
  } finally {
    loggingOut.value = false
  }
}

async function handleOpenDataDir() {
  try {
    const res = await apiClient.openDataDirectory()
    cacheNotice.value = `已打开数据目录：${res.path}`
  } catch (err) {
    loadError.value = err instanceof Error ? err.message : '打开数据目录失败'
  }
}

async function handleConfirmClearCache() {
  clearingCache.value = true
  loadError.value = null
  cacheNotice.value = null
  try {
    const res = await apiClient.clearAllCache()
    cacheStats.value = res.remaining
    clearCacheConfirmOpen.value = false
    const failNote = res.failedFiles > 0 ? `（${res.failedFiles} 个正在读取的文件已跳过）` : ''
    cacheNotice.value = `已清除 ${res.deletedFiles} 个缓存文件，释放 ${formatBytes(res.freedBytes)}${failNote}；已下载原图与数据库已下载记录均未受影响。`
    emit('cache-cleared')
  } catch (err) {
    loadError.value = err instanceof Error ? err.message : '清除缓存失败'
  } finally {
    clearingCache.value = false
  }
}

function handleCookieInput() {
  if (form.phpSessId.trim().length > 0) {
    form.clearCookie = false
  }
}

async function handleTest() {
  testing.value = true
  testResult.value = null
  try {
    testResult.value = await apiClient.testConnection({ ...form })
  } catch (err) {
    testResult.value = {
      success: false,
      message: err instanceof Error ? err.message : '连接测试失败',
    }
  } finally {
    testing.value = false
  }
}

async function handleSave() {
  saving.value = true
  loadError.value = null
  try {
    const saved = await apiClient.updateSettings({ ...form })
    applySettings(saved)
    emit('saved')
    emit('close')
  } catch (err) {
    loadError.value = err instanceof Error ? err.message : '保存设置失败'
  } finally {
    saving.value = false
  }
}

function handleKeydown(event: KeyboardEvent) {
  if (event.key !== 'Escape' || !props.open) return
  if (clearCacheConfirmOpen.value) {
    if (!clearingCache.value) {
      clearCacheConfirmOpen.value = false
    }
    return
  }
  if (!loggingIn.value) {
    emit('close')
  }
}

watch(
  () => props.open,
  (isOpen) => {
    if (isOpen) {
      window.addEventListener('keydown', handleKeydown)
      void fetchSettings()
    } else {
      window.removeEventListener('keydown', handleKeydown)
      clearCacheConfirmOpen.value = false
    }
  },
)

onBeforeUnmount(() => {
  window.removeEventListener('keydown', handleKeydown)
})
</script>

<template>
  <div v-if="open" class="modal-backdrop" role="dialog" aria-modal="true" aria-label="登录与系统设置" @click.self="emit('close')">
    <div class="modal-panel">
      <div class="modal-header">
        <div style="display: flex; align-items: center; gap: 8px">
          <h2>登录与系统设置</h2>
          <span class="version-badge">v{{ appVersion }}</span>
        </div>
        <button type="button" class="btn btn-ghost btn-sm" aria-label="关闭设置弹窗" @click="emit('close')">
          ✕
        </button>
      </div>

      <div class="modal-body">
        <div v-if="loading" style="color: var(--text-secondary); font-size: 13px">
          正在读取当前配置...
        </div>

        <div v-if="loadError" class="test-result fail">
          {{ loadError }}
        </div>

        <!-- Safe Official Pixiv Account Login Card -->
        <section class="auth-card" aria-label="Pixiv 账号登录">
          <div class="auth-card-head">
            <div class="auth-card-title-row">
              <strong>Pixiv 账号登录</strong>
              <span class="auth-status-badge" :class="form.hasCookie ? 'ok' : 'idle'">
                {{ form.hasCookie ? '已安全登录' : '未登录' }}
              </span>
            </div>
            <p class="form-hint" style="margin: 4px 0 0">
              点击下方按钮将打开内置官方网页 <code>accounts.pixiv.net</code>，由您亲自输入账号密码完成正常登录。程序绝不存储明文密码、不模拟提交表单，仅以 Windows DPAPI 加密保存只读会话，最大程度保护账号安全。
            </p>
          </div>

          <div class="auth-card-actions">
            <button
              type="button"
              class="btn btn-primary"
              :disabled="loggingIn || loading || !interactiveLoginSupported"
              :title="interactiveLoginSupported ? '打开官方登录窗口安全登录' : '请在桌面客户端窗口中使用官方登录'"
              @click="handleInteractiveLogin"
            >
              {{ loggingIn ? '请在弹出的官方窗口中完成登录...' : (form.hasCookie ? '重新登录 / 切换账号' : '使用 Pixiv 账号密码安全登录') }}
            </button>

            <button
              v-if="form.hasCookie"
              type="button"
              class="btn btn-danger"
              :disabled="loggingOut || loggingIn || loading"
              @click="handleLogout"
            >
              {{ loggingOut ? '退出中...' : '退出登录并清除会话' }}
            </button>
          </div>

          <p v-if="!interactiveLoginSupported && !loading" class="form-hint" style="margin: 0; color: var(--warning)">
            当前处于无头模式或未启用桌面窗口，请直接启动桌面客户端以使用官方登录窗口，或在下方「高级选项」中手动导入 PHPSESSID。
          </p>
        </section>

        <!-- Data Directory & Cache Management Card -->
        <section class="auth-card" aria-label="数据目录与缓存管理">
          <div class="auth-card-title-row">
            <strong>数据与缓存管理</strong>
            <span v-if="cacheStats" class="version-badge">
              共 {{ cacheStats.totalFileCount }} 个缓存 · {{ formatBytes(cacheStats.totalBytes) }}
            </span>
          </div>

          <div v-if="cacheStats" class="cache-stats-box">
            <div class="cache-path-row">
              <span class="form-hint">当前数据目录：</span>
              <code class="cache-path-code" :title="cacheStats.dataDirectory">{{ cacheStats.dataDirectory }}</code>
            </div>
            <div class="cache-breakdown">
              <span>缩略图缓存：{{ cacheStats.thumbFileCount }} 个（{{ formatBytes(cacheStats.thumbTotalBytes) }}）</span>
              <span>大图预览缓存：{{ cacheStats.pageFileCount }} 个（{{ formatBytes(cacheStats.pageTotalBytes) }}）</span>
            </div>
          </div>

          <div class="auth-card-actions">
            <button
              type="button"
              class="btn btn-sm"
              :disabled="loading"
              @click="handleOpenDataDir"
            >
              打开数据目录
            </button>
            <button
              type="button"
              class="btn btn-sm"
              :disabled="cacheLoading || loading"
              @click="refreshCacheStats"
            >
              {{ cacheLoading ? '统计中...' : '刷新缓存占用' }}
            </button>
            <button
              type="button"
              class="btn btn-danger btn-sm"
              :disabled="clearingCache || loading || !cacheStats || cacheStats.totalFileCount === 0"
              @click="clearCacheConfirmOpen = true"
            >
              清除所有缓存
            </button>
          </div>

          <span class="form-hint">
            清除缓存仅删除缩略图与在线大图预览缓存，不会删除您已下载的原图文件，也不会清除「已下载」状态，避免重复下载。
          </span>

          <div v-if="cacheNotice" class="test-result ok">
            {{ cacheNotice }}
          </div>
        </section>

        <div class="form-grid">
          <div class="form-field full">
            <label for="setting-proxy">代理地址（Proxy URL，登录与同步共用同一代理）</label>
            <input
              id="setting-proxy"
              v-model="form.proxyUrl"
              type="text"
              class="control-input"
              placeholder="例如 http://127.0.0.1:7890 或 socks5://127.0.0.1:7891"
            />
          </div>

          <div class="form-field full">
            <label for="setting-root">下载根目录（Download Root）</label>
            <input
              id="setting-root"
              v-model="form.downloadRoot"
              type="text"
              class="control-input"
              placeholder="例如 D:\PixivBookmarks"
            />
          </div>

          <div class="form-field">
            <label for="setting-folder-tpl">画师目录模板</label>
            <input
              id="setting-folder-tpl"
              v-model="form.folderTemplate"
              type="text"
              class="control-input"
              placeholder="{UserId}_{UserName}"
            />
          </div>

          <div class="form-field">
            <label for="setting-file-tpl">文件名模板</label>
            <input
              id="setting-file-tpl"
              v-model="form.fileTemplate"
              type="text"
              class="control-input"
              placeholder="{IllustId}_p{PageIndex}"
            />
          </div>

          <div class="form-field">
            <label for="setting-ffmpeg">FFmpeg 路径</label>
            <input
              id="setting-ffmpeg"
              v-model="form.ffmpegPath"
              type="text"
              class="control-input"
              placeholder="留空则从 PATH 查找"
            />
          </div>

          <div class="form-field">
            <label for="setting-ugoira">动图输出格式</label>
            <select id="setting-ugoira" v-model="form.ugoiraFormat" class="control-select">
              <option value="mp4">MP4</option>
              <option value="gif">GIF</option>
              <option value="webm">WebM</option>
            </select>
          </div>

          <div class="form-field">
            <label for="setting-concurrency">下载并发数 (1-10)</label>
            <input
              id="setting-concurrency"
              v-model.number="form.downloadConcurrency"
              type="number"
              min="1"
              max="10"
              class="control-input"
            />
          </div>

          <div class="form-field">
            <label for="setting-port">本地监听端口</label>
            <input
              id="setting-port"
              v-model.number="form.listenPort"
              type="number"
              min="1024"
              max="65535"
              class="control-input"
            />
            <span class="form-hint">修改监听端口后需重启应用生效。</span>
          </div>

          <div class="form-field">
            <label for="setting-delay-min">同步最小延迟 (ms)</label>
            <input
              id="setting-delay-min"
              v-model.number="form.syncDelayMinMs"
              type="number"
              min="0"
              step="100"
              class="control-input"
            />
          </div>

          <div class="form-field">
            <label for="setting-delay-max">同步最大延迟 (ms)</label>
            <input
              id="setting-delay-max"
              v-model.number="form.syncDelayMaxMs"
              type="number"
              min="0"
              step="100"
              class="control-input"
            />
          </div>

          <!-- Collapsible Advanced Manual Cookie Fallback -->
          <details class="advanced-details form-field full">
            <summary>高级选项：手动导入 PHPSESSID Cookie（备用方式）</summary>
            <div class="advanced-details-body">
              <label for="setting-cookie">PHPSESSID Cookie</label>
              <input
                id="setting-cookie"
                v-model="form.phpSessId"
                type="password"
                class="control-input"
                :placeholder="form.hasCookie ? '已安全加密存储 Cookie（留空则保持不变）' : '如需手动配置，请粘贴浏览器中的 PHPSESSID'"
                autocomplete="off"
                @input="handleCookieInput"
              />
              <span class="form-hint">
                使用 Windows DPAPI 本地加密存储，仅在访问 pixiv.net 时携带，不会向图片 CDN 或第三方泄露。
              </span>
            </div>
          </details>
        </div>

        <div
          v-if="testResult"
          class="test-result"
          :class="testResult.success ? 'ok' : 'fail'"
        >
          <strong>{{ testResult.success ? '验证成功' : '验证失败' }}：</strong>
          <span>{{ testResult.message }}</span>
          <span v-if="testResult.userName">
            （{{ testResult.userName }} / UID {{ testResult.userId }}）
          </span>
        </div>
      </div>

      <div class="modal-footer">
        <button type="button" class="btn" :disabled="testing || loggingIn || loading" @click="handleTest">
          {{ testing ? '测试中...' : '测试连接' }}
        </button>

        <div class="modal-footer-right">
          <button type="button" class="btn btn-ghost" @click="emit('close')">
            关闭
          </button>
          <button type="button" class="btn btn-primary" :disabled="saving || loggingIn || loading" @click="handleSave">
            {{ saving ? '保存中...' : '保存设置' }}
          </button>
        </div>
      </div>
    </div>

    <!-- Secondary Confirmation Dialog for Clearing All Caches -->
    <div
      v-if="clearCacheConfirmOpen"
      class="confirm-backdrop"
      role="alertdialog"
      aria-modal="true"
      aria-label="确认清除所有缓存"
      @click.self="!clearingCache && (clearCacheConfirmOpen = false)"
    >
      <div class="confirm-panel">
        <h3>确认清除所有缓存？</h3>
        <p class="confirm-desc">
          将删除本地缩略图缓存（{{ cacheStats?.thumbFileCount ?? 0 }} 个文件）与大图在线预览缓存（{{ cacheStats?.pageFileCount ?? 0 }} 个文件），共释放约
          <strong>{{ formatBytes(cacheStats?.totalBytes ?? 0) }}</strong> 磁盘空间。
        </p>
        <ul class="confirm-safe-list">
          <li><strong>不会删除</strong>您已下载到下载目录的原图和动图文件；</li>
          <li><strong>不会清除</strong>收藏库、标签、设置、登录状态和「已下载」标记，不会触发已有文件重复下载；</li>
          <li>后续浏览列表或未下载大图时会按需重新生成预览缓存。</li>
        </ul>
        <div class="confirm-actions">
          <button
            type="button"
            class="btn btn-ghost"
            :disabled="clearingCache"
            @click="clearCacheConfirmOpen = false"
          >
            取消
          </button>
          <button
            type="button"
            class="btn btn-danger"
            :disabled="clearingCache"
            @click="handleConfirmClearCache"
          >
            {{ clearingCache ? '正在清除...' : '确认清除所有缓存' }}
          </button>
        </div>
      </div>
    </div>
  </div>
</template>
