# PdfDesk 架构

## 分层

| 层 | 项目 | 职责 |
|---|---|---|
| 引擎/纯逻辑 | `src/PdfDesk.Core` | PDFium P/Invoke、文档/文本/搜索、布局、瓦片缓存、调度、状态持久化 |
| UI/编排 | `src/PdfDesk.App` | WinUI 3 外壳、Win2D 画布、标签页、侧栏、对话框、快捷键 |
| 验证 | `tests/*`、`tools/PdfDesk.Bench` | 纯逻辑单测、真实 PDFium 集成测试、性能基线 |

## 渲染管线

1. `PageLayoutEngine` 根据页面显示尺寸、用户旋转、缩放计算每页 DIP 位置与总高度。
2. `DocumentTabViewModel.UpdateViewport` 只对可见页（含上下各一页预取）生成 `TileKey`：
   `(page, scaleBucket, rotationQuarter, tileX, tileY)`，比例按 1/1024 精度分桶（`ZoomMath.BucketUnitsPerScale`）。
   同时为每个可见页排一个**整页低清占位**（1×1 瓦片、比例缩到 512² 内、`RenderPriority.Placeholder = -1` 优先出队）；
   它不随缩放变化，只在旋转后重算，画布把它铺在页面底色之上、高清瓦片之下。
3. `RenderQueue` 按优先级出队（可见 0 > 可见页剩余 1 > 邻页 2 > 缩略图 3 > 预取 4）。
4. 每个 worker 持有独立 `PdfDocument` 与 `TileRenderer`（页句柄 LRU 8）。
5. 瓦片渲染：512×512 BGRA，白底，`FPDF_RenderPageBitmap(bitmap, page, -tileX*512, -tileY*512, fullW, fullH, userRotation, flags)`。
6. 结果进入 `TileCache`（默认 128 MB，按字节计账 LRU），worker 通过事件通知 UI 失效重绘。
7. `PdfCanvasHost` 只把可见瓦片上传为 `CanvasBitmap`（GPU 窗口 ≤64 张），离屏即释放。
8. 暗色阅读用 `ColorMatrixEffect`（`-0.9·c + 0.95`）在 GPU 反色，不重渲染、不复制缓存。

## 搜索

- `DocumentTabViewModel.SearchAsync(SearchOptions, IProgress<SearchProgress>, ct)`：在 `Task.Run` 里**新开一个文档**逐页
  `PdfTextPage.Find(query, matchCase, wholeWord, limit)`，每页最多 200 条、全局最多 5000 条（到达上限置 `Truncated`，
  状态栏显示「结果已截断」）。
- 进度按 16 页节流上报；`PdfTabView` 再用 180ms 时间节流写 `SearchStatus`，避免刷爆 LiveRegion。
- 结果放在 `ObservableCollection<SearchHit>`（`SearchHit.PageText` 给列表显示页码），直接作为搜索栏下方 ListView 的数据源；
  点行 → `MoveSearchTo(index)` → 触发 `SearchHitActivated` → 按命中 char box 的 y 滚动到命中行。
- F3 / ↑↓ / Enter（关键字未变时）都是「下一处」，Shift+F3 是「上一处」；Enter 在关键字变化后重新全文搜索。
- 高亮矩形按页缓存在 `_highlightCache`（key = 搜索版本 + unitsPerPoint），换命中只清缓存不重搜文本。

## 链接

- `PdfDocument.GetLinks(pageIndex)` 用 `FPDFLink_Enumerate` 列出页面链接，取 `FPDFLink_GetAnnotRect` 的**页面坐标**（PDF 用户空间，原点左下）；
  目标先看 `FPDFLink_GetDest`，没有再看 `FPDFLink_GetAction`（1=GoTo 取 `FPDFAction_GetDest`，3=URI 取 `FPDFAction_GetURIPath`）。
- 命中判断在 Core（`PdfLink.FindAt`）：链接按 z 序自底向上枚举，取**最后一个**命中（即视觉最上层）；退化矩形不算命中。
- UI 侧 `TryGetPagePoint` 把屏幕点换算成页面坐标后命中；悬停画一层淡蓝底并提供手型光标，单击（位移 ≤4 DIP）才跳转，
  按下后拖开视为拖动，避免选词时误触发。链接列表按页缓存在 `PdfCanvasHost._linkCache`，`Close()` 清空。
- 光标用 Win32 `LoadCursor`/`SetCursor`：WinUI 3 的 `ScrollViewer` 是 sealed，没有公开的 Cursor 属性，
  而指针始终落在它上面，`ProtectedCursor` 设在画布上不生效。
- URI 只放行 http/https/mailto/file（`LinkLauncher`），目录（大纲）里的 URI 条目走同一入口。

## 选区与复制

- 指针按下时记录 `(page, charIndex)` 锚点，拖动时把目标位置归一化为 `SelectionRange`：
  - 同页：闭区间；跨页：锚点页尾段 + 中间整页 + 目标页头段；倒序拖动自动纠正为阅读顺序。
  - 单次最多 100 页，避免超长拖拽加载过多文本页。
- 双击选词走 `SelectionRange.ExpandToWord`（字母/数字/下划线为词字符，CJK 汉字属字母，故连续中文算一个词）；
  Shift+点击保留锚点只改目标；Ctrl+A 从第 1 页选到第 100 页（受 `MaxSelectionPages` 限制）。
- 拖选过程中只重建高亮矩形，文本在松手/复制时才拼接，避免每次 pointer move 跑 O(字符) 次原生调用。
- 拖到视口上下边缘 28 DIP 内会按 20 ms/帧自动滚动（每帧最多 24 DIP），选区目标跟着滚动后的指针位置走。
  **踩坑**：指针停在边缘时 WinUI 会随内容滚动不断补发 `PointerMoved`，每次都 `DispatcherQueueTimer.Start()`
  会重置计时相位、永远等不到 tick —— 必须先判断 `IsRunning`，且 delta 未变时直接返回。
- 每页选区矩形按行合并，经与渲染相同的 `PageTransform` 映射；复制文本由 `SelectionTextBuilder` 按页顺序以 `\n` 拼接。
- 文本页按需创建并在新选择/切换文档时释放。
- 纯逻辑（范围、文本拼接）有单测/集成测试；鼠标拖选到剪贴板已用 `tools/selection-v2.ps1`（SendInput + 工具栏复制按钮）实测，剪贴板得到整页文本。
- `PDFDESK_DIAG=1` 时输出指针/选区诊断到 `startup.log`，便于排查注入或命中问题。

## 水平/垂直平移与续读

- 画布绘制坐标 = `rect.Left + centerPad - HorizontalOffset`；内容窄于视口时居中，宽于视口时可水平滚动。
- 瓦片调度也接收水平偏移，避免高倍缩放时只渲染中心列。
- 续读：保存的偏移在布局产生足够 `ScrollableHeight` 后才应用；否则用 60 ms 定时器重试，避免 `ChangeView` 被旧 extent 夹回 0。

## 线程模型

PDFium 官方只保证“并行处理多个文档”，不保证多线程共享同一文档。因此：

- UI 文档：界面线程，负责页信息、大纲、文本选择、搜索高亮矩形。
- 渲染 worker ×1：打开自己的 `PdfDocument`。**不要改回多 worker**：实测两个并发 worker 访问非嵌入字体时，PDFium 系统字体回退会互相干扰，所有瓦片变空白（中文整页丢失）。
- 缩略图线程 ×1：独立文档，结果经 `DispatcherQueue` 回到 UI 创建 `WriteableBitmap`。
- 搜索：`Task.Run` 内独立文档，整段在同一个线程池线程上执行。

## 已验证的 PDFium 行为（避免回归）

- `FPDF_GetPageSizeByIndexF` **已经应用** `/Rotate`：/Rotate 90 的 612×792 页返回 792×612。不要再交换一次。
- `FPDF_RenderPageBitmap` **自动应用**页面 `/Rotate`，`rotate` 参数只表示额外旋转。
- `FPDF_RenderPageBitmapWithMatrix` 在本机实测输出空白（矩阵/clip 约定不兼容当前绑定），已改用 `FPDF_RenderPageBitmap` + 负起点偏移分块。
- `FPDFText_GetCharBox` 参数顺序为 `(left, right, bottom, top)`，且坐标为 PDF 用户空间（原点左下、y 向上）。
- `FPDF_FILEACCESS.m_GetBlock` 返回非 0 表示成功，必须填满请求长度；回调委托必须保持根引用。
- 非嵌入中文字体（SimSun + UniGB-UCS2-H）在**单**渲染线程下可正常回退渲染；并发 worker 会渲染空白。该结论已用 `tools/PdfDesk.Bench --make-cjk` + UI 截图验证。

## WinUI / Win2D 约束

- `CanvasControl` 必须在 ScrollViewer 下层；ScrollViewer 透明背景 + 透明占位 Border 提供滚动与命中。
- 文字发虚的两个来源（已修，勿回退）：瓦片比例若用 0.25 粗分桶，96 DPI 下 100% 缩放的 1.333 会被舍成 1.25，整页被放大 6.7%；并且 `ScrollViewer` 偏移常为小数（续读偏移如 706.5787），瓦片落在非整数物理像素上会被 D2D 双线性重采样。绘制前必须把瓦片原点 `Snap` 到物理像素网格。已用偏移 0/46.5 两张截图逐像素比对：对齐后 diff=0。
- 滚轮缓动必须挂在滑动内容元素 `Spacer` 上并以 `handledEventsToo:false` 监听；挂在 `ScrollViewer` 或 UserControl 上时内置分步滚动已经发生，会和自定义缓动叠加成“过冲后回弹”。实测单格滚轮 4→132.5，约 220 ms 收敛，无过冲。
- `TabView` 默认只按标签条高度布局，必须显式 `VerticalAlignment=Stretch`，否则文档区高度为 0（已踩）。
- `TabViewItem` 需显式 `Horizontal/VerticalContentAlignment=Stretch`。
- 不要在窗口未拿到 `XamlRoot` 时调用 `FocusManager.GetFocusedElement` 或 `ContentDialog.ShowAsync`：初始打开加密 PDF 时对话框会抛 E_INVALIDARG。`MainWindow.EnsureXamlRootAsync` 会等待布局完成后再弹框。
- 发布版密码流程已用 `tools/password-verify.ps1` 验证：无/错密码保持弹窗，正确密码进入阅读页。
- `tools/ui-verify.ps1` 已覆盖：搜索（2 命中）、下一处、F3（keybd_event）、50% 缩放、适应宽度 152%、整页 61%、Ctrl+滚轮 100%→115%、页码跳到第 2 页、大纲/缩略图跳页、Ctrl+G、Ctrl+0/1、Ctrl+W、暗色、主题切换、缓存设置 128→64→128、最近文件菜单、旋转、单实例双标签。
- 合成 Ctrl+C 在本环境被安全软件/系统拦截（其他快捷键正常），复制已用工具栏按钮实测；应用同时注册 KeyboardAccelerator 与 KeyDown 兜底。
- Ctrl+O 文件选择框已验证：将选择框置前后输入完整路径并回车可打开新标签（`tools/picker-verify.ps1`）。
- 拖放已验证：真实 Explorer 作为拖源，`sample-drop.pdf` 拖入窗口后标签 1→2，日志 `drop received/open`（`tools/dragdrop-verify.ps1`）。
- Ctrl+Insert 已验证可复制选区；Ctrl+C 与按钮走同一 CopySelection，仅合成 Ctrl+C 被本环境拦截。
- `tools/large-doc-verify.ps1` 已验证：2000 页 / 300 MB 文档直接跳到第 2000 页，缓存 112 MB、PrivateBytes 274 MB，页面内容正确渲染。
- 状态栏与搜索状态使用 `AutomationProperties.LiveSetting=Polite`；工具栏、页码框、标签页、画布均补充 AutomationId/Name。
- 拖放已实现 `AllowDrop` + `OnDrop`，但本环境的 OLE 拖源无法稳定模拟（DoDragDrop 阻塞），需真机复核；Drop 时会写 `drop received/open` 到 `startup.log`。
- `CanvasControl.Draw` 在尺寸为 0 时不会触发；排障先看 `startup.log` 中的画布尺寸。
- **跨显示器 DPI 变化不会触发 `SizeChanged`**（DIP 尺寸不变），但 Win2D 会按新 Dpi 重绘。`PdfCanvasHost.TrackDpi` 在 `OnDraw` 里比较 Dpi，变化时先 `DisposeGpuResources` 再 `RequestTiles`；去掉这段会让页面在换屏后整页空白直到用户滚动。
- 低清占位与瓦片共用同一个 `TileCache`：占位键的桶比例极小，小页时可能与真实瓦片键重合（此时像素本就相同），因此不需要第二个缓存；占位随可见页剪枝，切页即释放 GPU 位图。

## 翻译

- 入口：选中文字（`PdfCanvasHost.GetSelectionText`）→ `PdfTabView.TranslateAsync`；无选区时取当前页文字层（`DocumentTabViewModel.GetPageText`）。
- 路由：`PdfDesk.Core/Translation/TranslationRouter` 是唯一决策点，三条隐私规则必须保持：
  离线模式**绝不回退云端**；官方端点需要用户明确同意；接口地址非法时**不回退**官方端点。
- 云端：OpenAI 兼容，默认 `deepseek-flash`；只上传文字，不传 PDF/图片/文件名；思考模式仅对官方端点下发 `thinking: disabled`；
  8000 字截断、echo 检测后强调指令重发一次、429/503 退避重试一次。
- 本机：任意 http(s) 地址（Ollama / LM Studio），不需要 Key，按「不出网」对待。
- 离线：`PdfDesk.Ml/Translation` 的 OPUS-MT（encoder + decoder + decoder_with_past 三 session，按方向缓存约 170 MB/方向）；
  `MarianText.SplitSentences` 先切句，`VocabBridge` 负责 spm id ↔ vocab.json id；引擎加载必须在后台线程。
- Key：`SecretStore` 用 DPAPI（entropy `PdfDesk.Translate.v1`）加密后写入 settings.json；解密失败只能重新输入，绝不回退明文。
- 缓存：`TranslationService` 内存 LRU（200 条），key = 引擎 + 地址 + 模型 + 目标语言 + 原文 SHA256；同文第二次不发请求。

## 识别与 OCR 搜索

- 引擎：`PdfDesk.Ml/Ocr/OcrEngine` 进程内单例，Sdcb.SimdPaddleOCR 3.0（PP-OCRv6）。Tiny 模型内嵌（约 6 MB）；
  Medium 从 `%LOCALAPPDATA%\PdfDesk\models\ocr\medium`（4 个文件）加载，由 `OcrModelPack` 下载/导入并校验 SHA256。
- 线程：每个标签一个 `OcrPageWorker`，自己 `PdfDocument.Open` + `TileRenderer.RenderWholePage`（均在 `PdfiumGate` 内），
  **推理在锁外**；不要复用渲染 worker（会拖慢翻页），也不要把文档句柄跨线程传。
- 坐标：只按页面自身 `/Rotate` 渲染（`userRotation = 0`），行框先除缩放再按 0/90/180/270 逆映射回**用户空间**；
  之后缩放/旋转都用现有 `PageTransform`，不需要重新识别。
- 缓存：`OcrStore` 每文档一个 JSON（`ocr\<sha256(path|length|mtime|pageCount|engine|dpi)>.json`），
  原子写、每 10 页落盘、目录上限 64 MB/50 文档；文件变化/换模型/换 DPI 自动失效。
- 搜索：`SearchAsync` 先搜文字层；页面文字层为空时再搜 OCR 缓存，`SearchHit` 带 `Source=Ocr` 与行号，
  `PdfCanvasHost.SetOcrHighlight` 用绿色画出命中行。
- 整篇识别：按页串行、跳过已有文字层与已识别页；可取消，已识别的页保留；再次点「识别全文」是取消。
- 打开疑似扫描件（第 1 页无文字层）时弹 `ScanBar`，只提示一次/标签。

## ONNX 与发布

- `Microsoft.ML.OnnxRuntime` 1.32.0 的原生 `onnxruntime.dll`（约 20 MB）是离线翻译的硬依赖。
- `tools/publish.ps1` 只删 Windows App SDK 带的 `DirectML.dll`；发布后用 NuGet 缓存里的 1.32.0 原生库**覆盖**输出，
  并校验 `onnxruntime.dll`、`PdfDesk.Ml.dll`、`Sdcb.SimdPaddleOCR.dll`、Tiny 模型程序集都存在，缺一个就失败。
- 不要退回「删掉 onnxruntime.dll」的旧逻辑：离线翻译会在运行时抛入口点缺失。

## 发布打包

- `tools/publish.ps1`：Release 自包含发布 + zip。
- **WinUI 非打包 publish 会漏掉** `App.xbf`、`MainWindow.xbf`、`Views/`、`Controls/`、`PdfDesk.pri`；脚本从 `bin/Release/.../win-x64` 复制补齐。缺这些文件时进程会在 `App constructed` 后崩溃（0x80004005）。
- 发布后必须用 `smoke.ps1 -ExePath <dist exe>` 实测，不要只以 publish 成功为准。
- 发布版冷启动实测：进程启动 → 窗口激活约 0.87 s。

## 文件变更与重载

- 打开文档时记录 `(LastWriteTimeUtc, Length)` 快照；`MainWindow` 每 2 秒用 `FileInfo` 轮询一次（每标签一次 stat，成本可忽略），
  不用 `FileSystemWatcher`：编辑器「写临时文件再改名」的替换方式会产生一串无关事件。
- 发现变化弹出 `InfoBar`（标题「文件已变更」+ 文件名 + 重新加载按钮）；关闭提示即把当前状态记成新快照，避免每 2 秒重复弹。
- `ReloadTabAsync`：先构造新的 view-model（沿用旧缩放/旋转/页码/滚动偏移），成功后才替换 `TabViewItem.Content`，
  再 `oldView.Close()` → `oldDocument.Dispose()`（顺序不能反：原生文本页与 GPU 位图必须在文档关闭前释放）。
  构造失败（文件被删/加密变了）保留旧视图并提示，加密场景走同一条密码重试循环。
- F5 等价于点「重新加载」；关闭标签时清掉该标签的快照与待处理状态。

## 渲染性能实测（瓦片路线是否要改）

`tools/PdfDesk.Bench --tile-bench <pdf> <bucket>` 对比「每瓦片一次 `FPDF_RenderPageBitmap`」与
「整页渲染一次再切片」，用 `--make-vector <pdf> [ops]` 生成矢量压力页：

| 场景 | 逐瓦片 | 整页 + 切块 | 结论 |
|---|---|---|---|
| 4000 个矢量操作，2x（12 瓦片，1224×1584） | 58 ms | 57 + 5 ms | 持平 |
| 20000 个矢量操作，4x（35 瓦片，2448×3168） | **851 ms** | 952 + 12 ms | 逐瓦片快 12% |

- 逐瓦片并没有「每块重解析页面」的代价：`TileRenderer` 按页缓存 `FPDF_PAGE`（LRU 8），
  页面显示列表在句柄内复用，栅格化按 bitmap 裁剪。**不要改成整页渲染再切块**：
  更慢，还要额外 29 MB 的整页缓冲。
- 单像素成本随缩放上升（2x 约 33 ns/px，4x 约 110 ns/px）是矢量几何密度决定的，与瓦片大小无关；
  512² 保持不动。
- 页面句柄 LRU 8 足够：调度按视口逐页出队，同一时刻最多 3 页在轮转。

## 冷启动

- 启动只做：App ctor → MainWindow（空态）→ Activate。
- PDFium 在首个 `PdfDocument.Open` 时初始化；空态不创建 CanvasControl。
- 单实例检查是 `OnLaunched` 第一步。
- 发布不开 Trimmed / SingleFile；Debug 启动约 0.3–0.5 s，文档打开与首块渲染在 `sample.pdf` 上为毫秒级。

## 大文档打开（页信息分块）

- `PdfDocument.OpenLazy` 只读头部：`FPDF_LoadCustomDocument` + 页数 + 元数据 + 第 1 页尺寸/旋转/标签；
  其余页先用第 1 页尺寸占位（绝大多数文档同尺寸，补齐时布局不跳）。
- `DocumentTabViewModel.OpenIncremental` 再同步读 160 页（约 4 ms / 2000 页文档）后立刻建标签，首帧即可渲染。
- 剩余页信息由 `DispatcherQueuePriority.Low` 每 128 页一块补齐；每 512 页 `Layout.Refresh()` + `LayoutChanged`
  刷新滚动范围，并在完成后重算 `_maxPageDimensionPoints`（它决定 16000 px 的缩放上限）。
- 输入与渲染优先于页信息扫描；`Dispose` 后队列里的块直接丢弃。
- 副作用：补齐前页标签/尺寸可能是占位值（侧栏缩略图的尺寸文案会稍后才准）；
  中途关标签不会崩，`_disposed` 守卫 + 文档句柄只在该线程关闭。

## 测试与性能基线

- 单测 29 项：缓存字节计账、LRU、队列优先级、布局、缩放锚点、旋转变换、跨页选区范围、双击选词扩词、链接命中（含重叠取最上层）。
- 集成测试 17 项：进程内生成的 2 页 PDF（含 /Rotate 90、大纲、非嵌入 Helvetica 文本、URI/内部链接）+ 加密 fixture，覆盖打开、密码、文本、搜索（含大小写/全词）、命中、瓦片/整页/缩略图渲染、大纲、链接注释、跨页复制文本、延迟打开与完整打开的页信息一致性。
- 集成测试在 `AssemblyInfo.cs` 里**关闭并行**：PDFium 是原生库，多个测试类并行打开/关闭文档偶发让 testhost 原生崩溃（串行后连跑稳定）。
- `PdfDesk.Bench`：2000 页 553 KB 文档打开 75 ms；2000 页 300 MB 文档打开 1745 ms；100 tiles 滚动模拟 27 ms；PrivateBytes 约 93 MB；缓存 77/128 MB。
- 大文件（300 MB / 2000 页）已用生成文档验证打开与内存；真实扫描件仍需抽样验收。
