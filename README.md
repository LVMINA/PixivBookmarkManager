# Pixiv Bookmark Manager

运行在本地的 Pixiv 收藏夹管理工具（当前版本 **v1.3**），支持把公开和私密收藏同步到本地，方便离线浏览、按 Tag/画师筛选、直接看大图以及按画师分文件夹批量下载。

![Pixiv Bookmark Manager 界面预览](docs/preview.jpg)

---

## 主要功能

- **查看大图**：单击卡片即可查看大图，不用跳转浏览器；已下载的作品直接读本地原图/动图，未下载的按需在线加载并缓存；多页作品支持翻页和长图滚动，支持滚轮缩放、拖拽和键盘切换。
- **筛选/分组**：支持按公开/私密、全年龄/R-18/R-18G、下载状态、关键词（标题/画师/ID）以及多 Tag（支持中/日/英搜索及 AND/OR/NOT 组合，实时更新标签作品数）筛选；支持平铺和按画师分组两种视图，默认隐藏已删除或非公开的失效作品。
- **批量下载**：勾选多张作品或一键全选某位画师后即可批量下载原图，按画师 UID 自动分目录存放（画师改名不会建重复文件夹），支持多页全量下载、FFmpeg 动图转码（MP4/WebM/GIF）、自定义命名模板；支持「本地对账」，扫描下载目录自动更新数据库里的已下载状态。
- **选择模式**：平时单击图片打开大图；点击复选框、长按图片或 `Ctrl` + 单击进入选择模式，之后单击整张图就能勾选或取消，按 `Esc` 或取消全部勾选自动退出。
- **内置登录**：在窗口内直接打开 Pixiv 官方登录页输入账号密码登录，不存明文密码，会话通过 Windows DPAPI 加密存在本地数据库里，只读同步。
- **默认隐藏已删除 / 非公开作品**：自动过滤 `削除済み もしくは 非公開`（`UID: 0` / `-----`）占位条目，需要时也可随时切出来查看。
- **数据与缓存管理**：数据与缓存默认保存在主程序同级 `data/` 目录，可在设置中查看缓存占用、一键打开数据目录，或二次确认一键清除预览缓存（不删除已下载原图，避免已有文件重复下载）。
- **桌面窗口 + 浏览器双用**：自带深色桌面窗口（WPF + WebView2），同时提供本地 HTTP 服务（默认 `http://127.0.0.1:18765`，可在设置里改端口），也可以直接在外部浏览器打开使用。

---

## 使用方式

### 直接运行 Release 包
1. **环境要求**：
   - Windows 10 / 11 (x64)
   - [.NET 10 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/10.0) 和 ASP.NET Core 10 Runtime
   - Microsoft Edge WebView2 Runtime（Win11 自带）
   - 可选：[FFmpeg](https://ffmpeg.org/)（只有下载转码动图时需要）
2. 下载并解压 `PixivBookmarkManager-v1.3-win-x64.zip`，双击运行 `PixivBookmarkManager.exe`。
3. 点击右上角 **「登录 / 设置」**：
   - 需要代理的话先填好代理地址（如 `http://127.0.0.1:7890` 或 `socks5://127.0.0.1:7891`）；
   - 点击 **「使用 Pixiv 账号密码安全登录」**，在弹出的 Pixiv 官方页面完成登录；
   - 保存设置后点击 **「增量同步」** 或 **「全量同步」** 即可拉取收藏。

### 从源码运行 / 开发
```powershell
# 1. 构建前端（首次需要 npm install）
cd src/frontend
npm install
npm run build

# 2. 启动桌面程序
cd ../..
dotnet run --project src/PixivBookmarkManager.Host
```

开发联调时可以在 `src/frontend` 运行 `npm run dev`，后端加 `--dev` 参数启动：
```powershell
dotnet run --project src/PixivBookmarkManager.Host -- --dev
```

运行单元测试：
```powershell
dotnet test tests/PixivBookmarkManager.Core.Tests
```

---

## 常用快捷键

- **列表页**
  - 单击图片：打开大图（选择模式下为勾选 / 取消勾选）
  - 点击复选框 / 长按图片 / `Ctrl` + 单击：进入选择模式
  - `Esc`：退出选择模式并清空已选
- **查看大图时**
  - `←` / `→`：切换上一张 / 下一张作品
  - `↑` / `↓` 或 `A` / `D`：多页作品翻页
  - 滚轮 / `+` / `-` / `0` / 双击：缩放、重置或切换 `1:1` 原尺寸
  - `Space`：勾选 / 取消勾选当前作品
  - `I`：展开或收起右侧信息栏
  - `Esc`：关闭大图

---

## 启动参数与数据位置

默认数据目录位于**主程序所在目录的 `data/` 文件夹下**（方便直接查看、备份和管理；只有当程序目录不可写如 `Program Files` 时才自动回退到 `%LocalAppData%\PixivBookmarkManager`）。设置弹窗内可直接查看路径、打开目录或清除预览缓存。

| 参数 / 环境变量 | 作用 |
| :--- | :--- |
| `--dev` | 开发模式，界面加载 Vite 开发服务器（`http://localhost:5173`） |
| `--headless` | 无窗口模式，只启动本地网页和 API 服务 |
| `--appdata` | 改为将数据存放在 `%LocalAppData%\PixivBookmarkManager` |
| `--port <端口>` | 指定本次启动监听的端口 |
| `PIXIV_DATA_DIR` | 环境变量，自定义数据目录位置 |

---

## 项目结构与技术栈

- **后端 / 桌面壳**：C# (.NET 10)、WPF + WebView2、ASP.NET Core Kestrel、SQLite + EF Core
- **前端**：Vue 3 + TypeScript + Vite（构建后内嵌进桌面程序）

```text
PixivBookmarkManager/
├── Directory.Build.props                    # 版本号与统一编译配置
├── docs/preview.jpg                         # 界面预览图
├── src/
│   ├── PixivBookmarkManager.Core/           # 数据库、Pixiv API、同步/下载/查询/媒体缓存
│   ├── PixivBookmarkManager.Host/           # WPF 窗口、官方登录弹窗、本地 API 与内嵌前端
│   └── frontend/                            # Vue 3 前端源码
└── tests/
    └── PixivBookmarkManager.Core.Tests/     # 单元测试
```

---

## 版本规则

版本按提交类型递增：`1.0` 为首个完整可用版，小修复 `+0.01`，功能新增 `+0.1`，大改版 `+1`。

---

## 说明

仅用于个人整理和备份自己的 Pixiv 收藏，请遵守 Pixiv 使用条款并尊重画师版权。
