# 阅读体验批次 · 改动清单（2026-11-23）

一轮以「阅读器基本体验」为目标的连续改造，共 7 个批次。所有改动都已构建、单测/集成测试、UIA 脚本验证。

- 起点：v1 已可用（连续滚动、缩放/旋转、搜索、大纲/缩略图、暗色、密码、单实例）
- 收尾：29 个单测 + 17 个集成测试全过；新增 3 个 UIA 验证脚本；`dotnet build` 0 警告 0 错误

---

## 批次 1：界面显示优化

| 改动 | 文件 |
|---|---|
| 低清整页占位：缩放/旋转/首次打开先铺模糊整页，再被高清瓦片覆盖（`RenderPriority.Placeholder = -1`，1×1 瓦片比例缩到 512² 内，与真实瓦片共用 `TileCache`） | `Core/Rendering/TileKey.cs`、`App/ViewModels/DocumentTabViewModel.cs`、`App/Controls/PdfCanvasHost.xaml.cs` |
| 跨显示器 DPI 变化自动重排瓦片（DIP 尺寸不变 → `SizeChanged` 不触发，原来换屏后整页空白直到滚动） | `PdfCanvasHost.TrackDpi` |
| 页面柔和投影；页面边框改到最后绘制（原来被瓦片压住半像素） | `PdfCanvasHost.DrawPageShadow` |
| 搜索命中定位到命中行（`GetCharOffsetInPage` + `ScrollToPage(page, offsetInPageDip)`） | VM / Canvas / `PdfTabView` |
| 缩略图按 88 DIP 实际像素渲染、按 `(页, 旋转)` 缓存（上限 400）、切标签不再重建 | VM / `MainWindow` |
| 状态栏拆分：左侧页/缩放/标题（文本不变就不赋值，LiveRegion 不再逐帧刷），右侧缓存占用由 700 ms 计时器刷新 | `MainWindow` |
| 窗口标题显示文件名；恢复窗口尺寸按 `DisplayArea.WorkArea` 夹取并居中（原来 1412×1099 会把状态栏顶出 1080p 屏幕） | `MainWindow` |
| 拖选只在松手时拼文本（原来每个 pointer move 跑 O(字符) 次原生调用） | `PdfCanvasHost` |
| 补 `Ctrl+=` / `Ctrl+-`（OEM 0xBB/0xBD），与 tooltip 一致 | `MainWindow` |

## 批次 2：链接跳转 + 文本选择增强

- 新增 `FPDFLink_Enumerate` / `FPDFLink_GetAnnotRect` / `FPDFLink_GetDest` / `FPDFLink_GetAction` / `FPDFAction_GetDest` / `FPDFDest_GetLocationInPage`
- `PdfLink` + `PdfDocument.GetLinks(page)`（页面坐标 + 目标页 + 目标 y + URI）；`PdfLink.FindAt` 按 z 序取最上层，退化矩形不算命中
- 悬停淡蓝高亮 + 手型光标（Win32 `LoadCursor`/`SetCursor`，因为 `ScrollViewer` 是 sealed）；按下位移 ≤4 DIP 才跳转
- URI 白名单 http/https/mailto/file（`LinkLauncher`），大纲里的 URI 条目同入口
- 双击选词（`SelectionRange.ExpandToWord`，汉字算词字符）、Shift+点击扩展、`Ctrl+A` 全选（受 100 页上限约束）

## 批次 3：搜索面板

- `SearchAsync(SearchOptions, IProgress<SearchProgress>, ct)` → `SearchResultSet(Hits, PagesScanned, Truncated)`
- 区分大小写 / 全词匹配；上限 5000 条 / 每页 200 条，超限显示「结果已截断」
- 搜索栏下方结果列表（页码 + 片段，点击跳转，与画布橙色当前命中联动）
- Enter：关键字未变走「下一处」，改了才重搜；↑↓ 也能跳；进度「搜索中… 128/2000 页 · 34 处」按 180 ms 节流

## 批次 4：文件变更检测 + F5 重载

- 每标签记录 `(LastWriteTimeUtc, Length)`，2 秒轮询（不用 `FileSystemWatcher`：编辑器「写临时文件再改名」会产生无关事件）
- 变化 → 顶部 `InfoBar`「文件已变更」+ 重新加载；关闭即刷新快照防重复弹；F5 等价
- `ReloadTabAsync`：先建新 VM（沿用缩放/旋转/页码/偏移）再换 `Content`，最后 `oldView.Close()` → `oldDocument.Dispose()`；失败保留旧视图

## 批次 5：大文档分块打开

- `PdfDocument.OpenLazy` 只读头部；`LoadPageInfos(count)` / `PageInfosComplete` 分块补页信息，未加载页用第 1 页尺寸占位
- `DocumentTabViewModel.OpenIncremental`：首批 160 页后立即建标签，其余按 `DispatcherQueuePriority.Low` 每 128 页一块，每 512 页刷布局
- 状态栏在未补完时显示「解析页信息 x/y」
- 实测 2000 页 / 553 KB：头部 28 ms、首批 4 ms、首屏绘制约 0.41 s、页信息全量 478 ms（在首帧之后完成）

## 批次 6：渲染路线实测（结论：不改）

`tools/PdfDesk.Bench --make-vector` + `--tile-bench` 对比「逐瓦片」与「整页渲染再切块」：

| 场景 | 逐瓦片 | 整页 + 切块 |
|---|---|---|
| 4000 ops / 2x（12 瓦片） | 58 ms | 57 + 5 ms |
| 20000 ops / 4x（35 瓦片） | **851 ms** | 952 + 12 ms |

逐瓦片更快 12%，且不需要 29 MB 整页缓冲。原因：`TileRenderer` 按页缓存 `FPDF_PAGE`（LRU 8），显示列表复用、栅格化按 bitmap 裁剪。

## 批次 7：拖选边缘自动滚动

- 指针进入上下边缘 28 DIP → 每 20 ms 滚动一帧（≤24 DIP），滚动后按指针位置延伸选区；松手/丢捕获/关标签停止
- 坑：指针停在边缘时 WinUI 随滚动不断补发 `PointerMoved`，每次 `DispatcherQueueTimer.Start()` 会重置相位导致 tick 永不到来 → 必须 `IsRunning` 判断 + delta 未变直接返回

---

## 验证汇总

| 项目 | 结果 |
|---|---|
| `dotnet build` | 0 警告 0 错误 |
| 单测 | 29 通过（新增选词扩词 5、链接命中 4） |
| 集成测试 | 17 通过（新增链接注释、搜索大小写/全词、延迟打开一致性），串行执行后连跑稳定 |
| `tools/ui-verify.ps1` | 搜索/缩放/翻页/大纲/缩略图/旋转/暗色/单实例/Ctrl+W 全通过 |
| `tools/link-verify.ps1` | 页内链接跳转（`follow link page=1 offset=656`）、Ctrl+A 跨 2 页复制 |
| `tools/reload-verify.ps1` | 2 页→3 页覆盖后弹提示、重载成功、页码变 3 |
| `tools/autoscroll-verify.ps1` | 拖到视口底边保持 → 滚动到 1497、选中到第 2 页文字 |
| `tools/large-doc-verify.ps1` | 2000 页跳末页正常，PrivateBytes 274 MB → 178 MB |
| `tools/smoke.ps1` | 启动、首帧、无 crash.log |

## 新增文件

```
src/PdfDesk.Core/Pdf/PdfLink.cs
src/PdfDesk.App/LinkLauncher.cs
tests/PdfDesk.Integration.Tests/AssemblyInfo.cs        # 关闭测试并行（PDFium 原生库）
tools/link-verify.ps1
tools/reload-verify.ps1
tools/autoscroll-verify.ps1
samples/links.pdf  samples/reload-test.pdf  samples/reload-test-3p.pdf  samples/vector-4000.pdf
```

## 已知限制

- 补齐页信息前，页标签/尺寸是占位值（侧栏尺寸文案稍后才准）；混合尺寸文档在补齐过程中滚动条范围会变
- `/GoToR`（跳到其他文件）与命名目标不处理；链接命中只取当前页
- 搜索上限 5000 条，超出截断；Ctrl+A 上限 100 页
- 边缘自动滚动只处理鼠标（触控板/触摸未单独适配）
- 注释编辑/表单/签名、打印、OCR 按 v1 范围不做
