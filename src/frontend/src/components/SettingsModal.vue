<script setup lang="ts">
import { onBeforeUnmount, reactive, ref, watch } from 'vue'
import { apiClient } from '../api/client'
import type { ConnectionTestResult, SettingsDto } from '../types/api'

const props = defineProps<{
  open: boolean
}>()

const emit = defineEmits<{
  close: []
  saved: []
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
const loadError = ref<string | null>(null)
const testResult = ref<ConnectionTestResult | null>(null)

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

function handleClearCookie() {
  form.phpSessId = ''
  form.clearCookie = true
  form.hasCookie = false
}

function handleCookieInput() {
  if (form.phpSessId.trim().length > 0) {
    form.clearCookie = false
  }
}

async function fetchSettings() {
  loading.value = true
  loadError.value = null
  testResult.value = null
  try {
    const data = await apiClient.getSettings()
    applySettings(data)
  } catch (err) {
    loadError.value = err instanceof Error ? err.message : '加载设置失败'
  } finally {
    loading.value = false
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
  if (event.key === 'Escape' && props.open) {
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
    }
  },
)

onBeforeUnmount(() => {
  window.removeEventListener('keydown', handleKeydown)
})
</script>

<template>
  <div v-if="open" class="modal-backdrop" role="dialog" aria-modal="true" aria-label="系统设置" @click.self="emit('close')">
    <div class="modal-panel">
      <div class="modal-header">
        <h2>系统设置</h2>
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

        <div class="form-grid">
          <div class="form-field full">
            <div style="display: flex; align-items: center; justify-content: space-between; gap: 8px">
              <label for="setting-cookie">PHPSESSID Cookie</label>
              <button
                v-if="form.hasCookie && !form.clearCookie"
                type="button"
                class="btn btn-ghost btn-sm"
                @click="handleClearCookie"
              >
                清除已保存 Cookie
              </button>
              <span v-else-if="form.clearCookie" class="form-hint" style="color: var(--danger)">
                保存后将清除已存储的 Cookie
              </span>
            </div>
            <input
              id="setting-cookie"
              v-model="form.phpSessId"
              type="password"
              class="control-input"
              :placeholder="form.hasCookie ? '已安全加密存储 Cookie（留空则保持不变）' : '请输入浏览器中的 PHPSESSID'"
              autocomplete="off"
              @input="handleCookieInput"
            />
            <span class="form-hint">使用 Windows DPAPI 本地加密存储，仅在访问 pixiv.net 时携带，不会向图片 CDN 或第三方泄露。</span>
          </div>

          <div class="form-field full">
            <label for="setting-proxy">代理地址（Proxy URL）</label>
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
        </div>

        <div
          v-if="testResult"
          class="test-result"
          :class="testResult.success ? 'ok' : 'fail'"
        >
          <strong>{{ testResult.success ? '连接成功' : '连接失败' }}：</strong>
          <span>{{ testResult.message }}</span>
          <span v-if="testResult.userName">
            （{{ testResult.userName }} / UID {{ testResult.userId }}）
          </span>
        </div>
      </div>

      <div class="modal-footer">
        <button type="button" class="btn" :disabled="testing || loading" @click="handleTest">
          {{ testing ? '测试中...' : '测试连接' }}
        </button>

        <div class="modal-footer-right">
          <button type="button" class="btn btn-ghost" @click="emit('close')">
            取消
          </button>
          <button type="button" class="btn btn-primary" :disabled="saving || loading" @click="handleSave">
            {{ saving ? '保存中...' : '保存设置' }}
          </button>
        </div>
      </div>
    </div>
  </div>
</template>
