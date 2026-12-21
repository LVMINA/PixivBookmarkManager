# Pixiv Bookmark Manager

面向个人的 Pixiv 收藏夹本地管理工具（只读同步、平铺 / 按画师 ID 分组双视图、动态联动 Tag 覆盖数筛选、按发布者 ID 分目录批量下载）。

## 技术栈

- **宿主与后端**：C# (.NET 10) 双模宿主（WPF + WebView2 桌面窗口 + 内置 ASP.NET Core Kestrel HTTP API，同时支持外部浏览器访问 `http://127.0.0.1:18765`）
- **数据层**：SQLite + Entity Framework Core（开启 WAL 模式与联合覆盖索引）
- **前端**：Vue 3 + TypeScript + Vite（构建产物输出至 `src/PixivBookmarkManager.Host/wwwroot` 并内嵌）

## 目录结构

```text
PixivBookmarkManager/
├── PixivBookmarkManager.sln
├── src/
│   ├── PixivBookmarkManager.Core/   # 领域模型、EF Core SQLite、Pixiv API 客户端、动态 Tag 统计、同步与下载引擎
│   ├── PixivBookmarkManager.Host/   # WPF + WebView2 窗口 + 内置 Kestrel 服务 + REST API + 内嵌 wwwroot
│   └── frontend/                    # Vue 3 + TS + Vite 前端源码
└── tests/
    └── PixivBookmarkManager.Core.Tests/ # xUnit 单元测试（目录防分裂、命名清洗、SQLite 动态 Tag 联动计数）
```

## 快速开发与运行

### 1. 构建前端（首次需安装依赖）
```powershell
cd src/frontend
npm install
npm run build
```

### 2. 开发联调（前端热更新 + 后端本地 API）
终端 1（启动 Vite 开发服务器，自动将 `/api` 代理到 `127.0.0.1:18765`）：
```powershell
cd src/frontend
npm run dev
```

终端 2（以开发模式启动 C# 宿主，WebView2 指向 `http://localhost:5173`）：
```powershell
dotnet run --project src/PixivBookmarkManager.Host -- --dev
```

### 3. 运行核心单元测试
```powershell
dotnet test tests/PixivBookmarkManager.Core.Tests
```
