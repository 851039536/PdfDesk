# AGENTS.md — PdfDesk

Windows 高性能 PDF 阅读器（.NET 10 + WinUI 3 + PDFium + Win2D）。
本文件只写改代码的代理需要知道的规则；用户文档见 [README.md](README.md)，架构细节见 [docs/architecture.md](docs/architecture.md)。

## 构建与验证

```bash
dotnet build src/PdfDesk.Core/PdfDesk.Core.csproj
dotnet build src/PdfDesk.App/PdfDesk.App.csproj
dotnet test tests/PdfDesk.Core.Tests/PdfDesk.Core.Tests.csproj
dotnet test tests/PdfDesk.Integration.Tests/PdfDesk.Integration.Tests.csproj
```

- 允许代理执行上述构建/测试（本项目无“禁止构建”约定）。
- UI 改动必须至少跑一次 `tools/smoke.ps1`（启动 + 窗口截图 + `startup.log`），并列出用户需要真机确认的交互点。
- 不要为验证 UI 去改全局设施；截图只截 PdfDesk 窗口，不截整个桌面。
- **截图一律不落盘归档**：验证脚本的截图只写 `%TEMP%\PdfDesk-verify\`（`tools/smoke.ps1` 与各 `*-verify.ps1` 已改为如此），
  不要复制进仓库、不要新建 `docs/archive/*/` 截图目录、不要往 `samples/` 放截图。
  要留证据就写文字结论 + 关键数值（窗口尺寸、耗时、白/灰像素比例等）；
  需要对比前后差异时用文字描述「改前什么样、改后什么样」，不要贴图。

## 硬性约束

- **PDFium 线程模型**：`PdfDocument` 线程亲和。渲染 worker、搜索 Task、缩略图线程各自打开文档；不要把文档句柄跨线程传递。**渲染 worker 必须保持 1 个**：并发 worker 会让非嵌入字体回退失效（整页空白）。
- **坐标约定**：`PdfPageInfo.WidthPoints/HeightPoints` 已是 `/Rotate` 后的显示尺寸；`RawWidthPoints/RawHeightPoints` 才是 PDF 用户空间。文本/选区用 Raw + 总旋转。
- **旋转**：`FPDF_RenderPageBitmap` 会自动应用页面 `/Rotate`，其 `rotate` 参数只传“用户额外旋转”。
- **渲染路径**：瓦片用 `FPDF_RenderPageBitmap` + 负起点偏移；不要改回 `RenderPageBitmapWithMatrix`（已实测空白）。
- **缓存**：CPU 瓦片缓存按字节计账；GPU 位图只为可见瓦片创建，并在离屏后释放。新增缓存必须给上限。
- **冷启动**：启动路径不做 PDFium 初始化、不建 CanvasControl、不扫描最近文件。
- **配置单一来源**：缓存上限、优先级、瓦片大小只在一个常量/设置处定义，展示与调度自动派生。
- **异常边界**：PDFium 原生崩溃不可捕获；托管调用必须 try/catch 并写 `%LOCALAPPDATA%\PdfDesk\startup.log`，不要让 UI 线程异常直接崩掉。
- **程序图标**：唯一来源是 `src/PdfDesk.App/Assets/AppIcon.ico`（由 `tools/make-icon.py` 生成，默认 `fold-bare` = 透明背景白纸+红折角），csproj 的 `ApplicationIcon` 管 exe 资源、`MainWindow.ApplyWindowIcon` 管标题栏/任务栏；改图标后要重新 publish，并用资源查看确认 exe 里 `RT_GROUP_ICON` 已更新。透明图标**不要加描边/底板**（用户明确否掉过），浅色背景靠淡投影区分，20 px 以下不投影以免缩放后变成灰边。
- **加速键提示**：快捷键统一注册在 `RootLayout.KeyboardAccelerators`，该 Grid 铺满窗口，WinUI 会把「Ctrl+O」这类提示画在鼠标处、且文件对话框关闭后会卡住不消失。根 Grid 必须保持 `KeyboardAcceleratorPlacementMode="Hidden"`；快捷键说明只写在按钮自己的 `ToolTipService.ToolTip` 里。
- **初始打开弹框**：窗口刚激活时 `XamlRoot` 可能为空；弹 ContentDialog 前必须 `await EnsureXamlRootAsync()`（密码框、错误提示都走这里）。
- **OCR 线程**：识别必须走每标签一个的 `OcrPageWorker`（独立线程 + 独立 `PdfDocument` + `TileRenderer.RenderWholePage`），
  推理在 `PdfiumGate` 锁外；不要复用唯一渲染 worker，不要把文档句柄跨线程传。识别只按页面自身 `/Rotate` 渲染，
  行框逆映射回用户空间后再交给 `PageTransform`。
- **翻译隐私**：只发送文字；离线模式绝不回退云端；接口地址非法绝不回退官方端点；官方端点必须先取得同意；
  原文/译文不得写进 `startup.log`；API Key 只能以 DPAPI 密文落盘。
- **ONNX 发布**：离线翻译依赖 `Microsoft.ML.OnnxRuntime` 1.32.0 的原生 `onnxruntime.dll`；`publish.ps1` 必须保留并覆盖成该版本，
  并校验 `PdfDesk.Ml.dll`/Sdcb 程序集存在。不要恢复「删掉 onnxruntime.dll」的旧逻辑。
- **OCR 缓存上限**：每文档 JSON 缓存上限 64 MB、最多 50 个文档；键含文件 (length, mtime)、引擎、DPI、schema，
  任何一项变化都要失效。新增缓存同样必须给上限。


## 发布

- 用 `tools/publish.ps1` 发布；它会补齐 WinUI publish 漏掉的 `.xbf`/`.pri`。
- 发布后必须用 `tools/smoke.ps1 -ExePath <dist exe>` 启动实测，publish 成功不等于可运行。
- 不要手工移动/删除 `App.xbf`、`MainWindow.xbf`、`Views/`、`Controls/`、`PdfDesk.pri`。

## 布局/续读

- 画布绘制必须扣除 `HorizontalOffset` 并加水平居中偏移；瓦片调度同样要传水平偏移。
- 可见页范围用「last = 最后一个 top < 视口底边的页」，**不要**用 `FirstPageIntersecting(bottom) - 1`：后者在视口横跨两页时会漏掉下一页，造成翻页时整屏灰屏空档。绘制和瓦片调度必须共用这个范围；相邻页要提前备好低清整页和靠视口那一屏的瓦片。
- `PageLayoutEngine` 必须持有页信息的活引用，不能 `ToArray()` 快照：页尺寸是分块加载的，快照会让补齐后的尺寸永远进不来。
- 续读滚动必须等 `ScrollableHeight` 足够后再 `ChangeView`，并用定时器重试；否则会被旧 extent 夹回 0。
- 续读位置不要每次翻页都同步写盘；延后到滚动停稳后写一次，关闭标签/窗口时立即 flush。
- `TabView` 必须显式 `VerticalAlignment=Stretch`，`TabViewItem` 内容同样要 Stretch。

## 代码风格

- `if/for/foreach/while` 必须带花括号。
- 纯逻辑放 `PdfDesk.Core` 并配单测；UI/编排放 `PdfDesk.App`。
- 不为假想需求加抽象；能用现有类就复用。
