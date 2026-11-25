# 冗余清理计划

> 依据 2026-11-25 的全仓代码审查（Core + App + tests + tools，约 6000 行非生成代码）。
> 目标是消除「死代码 / 同一逻辑多套实现 / 配置分裂」，**不改变任何可见行为**。
> 每步完成即回归，任何一步把测试或启动搞坏就回退该步再继续。

## 约束（来自 AGENTS.md）

- `PdfDocument` 线程亲和，渲染 worker 保持 1 个 —— 本次不动渲染线程模型。
- 坐标/旋转约定、`/Rotate` 与用户旋转的分工不得改变语义。
- 缓存上限、优先级、瓦片大小只能有一个来源；本计划的方向是**收敛**，不是新增开关。
- 不新增抽象层，只做合并/删除；能复用现有类型就不新建类型。
- 截图只写 `%TEMP%\PdfDesk-verify\`，不落盘归档。

## 验证基线（步骤 0，已完成）

| 项 | 命令 | 结果 |
|---|---|---|
| Core 构建 | `dotnet build src/PdfDesk.Core/PdfDesk.Core.csproj` | 0 警告 0 错误 |
| App 构建 | `dotnet build src/PdfDesk.App/PdfDesk.App.csproj` | 0 警告 0 错误 |
| 单元测试 | `dotnet test tests/PdfDesk.Core.Tests/...` | 33 通过 / 0 失败 |

## 步骤

| # | 内容 | 涉及文件 | 风险 | 状态 |
|---|---|---|---|---|
| 1 | 删除死代码（Core 层 interop / 缓存 / 查询 API） | `PdfiumNative.cs` `PageTransform.cs` `PdfTextPage.cs` `PdfDocument.cs` `TileCache.cs` `RenderQueue.cs` `TileKey.cs` `RenderTrace.cs` | 低（零引用，编译器可证） | ✅ |
| 2 | 删除死代码（App 层 ViewModel / Window / App） | `DocumentTabViewModel.cs` `MainWindow.xaml.cs` `App.xaml.cs` `PdfTabView.xaml.cs` | 低 | ✅ |
| 3 | 收敛暗色反相矩阵 + 旋转合成 + 瓦片网格算法 | `PdfCanvasHost.xaml.cs` `DocumentTabViewModel.cs` `PdfPageInfo.cs` `TileGrid.cs`(新，Core) | 中（绘制与调度必须共用同一算法） | ✅ |
| 4 | 收敛 Ctrl+C 三条通路，统一「焦点在输入框」判断 | `MainWindow.xaml.cs` | 中（复制/粘贴类交互，需真机确认） | ✅ |
| 5 | 合并标签页创建/关闭样板，消除 `AppWindow` 取句柄重复 | `MainWindow.xaml.cs` | 中（打开/重载/关闭标签页） | ✅ |
| 6 | 配置单一来源：缩放档位、瓦片尺寸、选页上限、渲染像素上限、`PDFDESK_DIAG` | `ZoomMath.cs` `MainWindow.xaml.cs` `MainWindow.xaml` `DocumentTabViewModel.cs` `TileRenderer.cs` `PdfCanvasHost.xaml.cs` | 中（档位顺序影响 ComboBox 索引） | ✅ |
| 7 | tools 脚本去重：共享 P/Invoke + 公共函数 + `$PSScriptRoot` | `tools/verify-common.ps1`(新) + 10 个 `*-verify.ps1` | 低（只在验证时执行） | ✅ |
| 8 | 全量回归 + 启动实测 | — | — | ✅ |

## 每步的回归方式

- 步骤 1–6：`dotnet build`（Core + App）+ `dotnet test`（Core.Tests + Integration.Tests）。
- 步骤 3–6 涉及 UI 行为：追加一次 `tools/smoke.ps1`（启动 + 窗口截图进 `%TEMP%` + 检查 `startup.log` 无异常）。
- 步骤 7：改完后跑 `tools/smoke.ps1` 以及至少一个 `*-verify.ps1`，确认 dot-source 后的公共函数可用。

## 明确不做的事

- 不为「可能将来要用」保留死代码：删除即删除，需要时从 git 历史取回。
- 不合并 `PdfTextPage` 的两次 `Marshal.AllocHGlobal`（UTF-16 vs UTF-8 marshalling 不同，合并要加分支）。
- 不合并 `App.xaml` 里两个 95% 相同的 ControlTemplate（`BasedOn` 不支持跨 TargetType）。
- 不动渲染 worker 数、瓦片缓存记账方式、PDFium 全局锁。
- 不重排 `MainWindow.xaml` 的视觉层级与配色。

## 记录

### 执行结果（2026-11-25）

`git diff --shortstat`：**32 个文件，+411 / −1108**。`src` 下 C# 代码从 6900 行降到 6720 行，
`tools` 验证脚本从 1921 行降到 1451 行（其中新增 `verify-common.ps1` 166 行，10 个脚本净减 470 行）。

**步骤 1–2（死代码）**：删除 `FS_MATRIX`/`RenderPageBitmapWithMatrix`/`GetPageWidthF`/`GetPageHeightF`/
`FPDF_ERR_*`/`FPDFBitmap_BGRx`/`PageToDevice`/`GetBoundedText`/`IsOwnerThread`/`Permissions`/
`IsEncrypted`/`SecurityHandlerRevision`/`TileCache.Hits|Misses|Remove|TrimExcept`/`RenderQueue.Clear`/
`TileRequest.PageIndex`/`RenderPriority.Prefetch`/`RenderTrace.Enabled`/`DocumentTabViewModel.Open`/
`SetDarkReading`/`CurrentThumbBorderBrush`/`App.Instance`/`LogCrash`/`PdfTabView.CurrentZoom`，
以及 `FindZoomPreset` 里永远走不到的 `1.0` 特判和 `OnPageBoxKeyDown` 的空 `await`。

**步骤 3（同一逻辑多套实现）**：
- `DarkInvertMatrix` 成为唯一一份反相矩阵，`GetEffect`/`GetPlaceholderEffect` 改为共用
  `GetDarkEffect<TKey>`（缓存查找也只剩一份）。
- 新增 `PdfPageInfo.TotalRotation(userRotation)`，替换 8 处手写 `(Rotation + user) & 3`。
- 新增 Core 的 `TileGrid`（`Columns/Rows/DipPerTilePixel/DipPerTile`），绘制与调度共用；
  顺带消掉 `DocumentTabViewModel` 里的 `512.0` 字面量。新增 3 个单测 + 5 个旋转用例。
- `Rotate()` 不再重复排瓦片（`ScrollToPage` 已经做过）。

**步骤 4（按键通路）**：删掉 `PreviewKeyDown` 的转发（同一处理器被挂两次，Ctrl+C 会走两遍），
保留「加速键 + 根 KeyDown 兜底」两条，焦点判断统一为 `IsTextInputFocused()`。

**步骤 5（样板代码）**：新增 `CreateTabView`/`TeardownTab`/`GetAppWindow`，
打开与重载共用装配逻辑，关闭标签与关窗共用拆卸顺序（先关视图再释放 PDFium 文档）。

**步骤 6（配置单一来源）**：`FindZoomPreset` 直接读 ComboBox 实际项（档位只在 XAML 定义一次，
删掉硬编码 `+2` 和重复数组）；`TileRenderer.MaxRenderPixelsPerSide = 16000` 同时供渲染端与档位压制端使用；
`SelectionRange.MaxPages` 供选择逻辑与 PdfCanvasHost 共用；`App.Diagnostics` 成为 `PDFDESK_DIAG`
唯一读取点。

**步骤 7（tools）**：新增 `tools/verify-common.ps1` 承载统一 P/Invoke 类 `PdfDeskWin32`
与 `Find-ById`/`Force-Foreground`/`Save-Shot`/`Click-At`/`Count-Tabs`；10 个脚本改为 dot-source，
`$base` 全部由 `$PSScriptRoot` 派生。另外给所有 `tools/*.ps1` 补了 UTF-8 BOM——
Windows PowerShell 5.1 会把无 BOM 的 UTF-8 按 GBK 解码，中文注释会吞掉后续字节（本次就因此让
here-string 提前结束、解析报错）。

### 验证

| 项 | 结果 |
|---|---|
| `dotnet build` Core / App | 0 警告 0 错误 |
| `PdfDesk.Core.Tests` | 41 通过（原 33 + 新增 8） |
| `PdfDesk.Integration.Tests` | 17 通过（1 条既有 CS8604 警告，非本次引入） |
| `tools/smoke.ps1` | 启动正常，`startup.log` 到 `First draw`，截图落 `%TEMP%\PdfDesk-verify\window.png`，无 crash.log |
| 截图肉眼确认 | 页面正文（Hello PdfDesk 2026 / Second line for search / Another search hit）正常渲染，状态栏「第 1 / 2 页 · 100%」 |
| `tools/password-verify.ps1` | 密码框出现 → 错密码仍弹出 → 对密码进入，三张截图写出，说明共享函数可用 |
| 15 个 tools 脚本 | PowerShell 解析器全部 ok |

### 需要真机确认的交互点

1. **Ctrl+C / Ctrl+Insert 复制选区**：确认焦点在画布时能复制、焦点在页码框或搜索框时不会误复制。
2. **Ctrl+A 全选**：焦点判断改成统一的 `IsTextInputFocused()` 后，在搜索框里应仍由输入框处理。
3. **旋转按钮**：`Rotate()` 去掉重复重绘后，确认旋转后页面立即重绘、瓦片不错位（截图与状态栏缩放比例）。
4. **缩放菜单**：选择 25%/100%/150% 后下拉框回显正确（档位改为读实际项），「适应宽度」仍显示真实百分比占位。
5. **关闭标签 / 关窗**：确认续读位置仍被保存（关掉重开回到原页），且无 PDFium 释放顺序相关崩溃。
6. **大文档**：2000 页样本滚动时瓦片不出现整屏空白（`TileGrid` 与调度共用算法后的核心风险点）。

