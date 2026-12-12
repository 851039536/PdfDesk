# PdfDesk

Windows 高性能 PDF 阅读器：.NET 10 + WinUI 3 + PDFium + Win2D。

## 特性（v1）

- 连续滚动阅读，512² 分块渲染 + 字节计账 LRU（默认 128 MB/文档，可在设置切换 64/128/256）；单渲染线程，规避 PDFium 字体回退竞态
- 大文档按需打开：先读头部与首批页信息即可阅读，其余页信息在后台低优先级分块补齐（状态栏显示「解析页信息 x/y」）
- 低清整页占位：缩放/旋转/首次打开先铺模糊整页再覆盖高清瓦片，不再看到白屏；跨显示器 DPI 变化会自动重排瓦片
- 滚轮带缓动的平滑滚动（约 200 ms 到位，不叠加系统分步滚动），Ctrl+滚轮锚点缩放不受影响
- 缩放（适应宽度、整页、25%–400%、Ctrl+滚轮锚点缩放）、旋转、水平/垂直滚动
- 多标签、拖放/文件对话框/命令行打开、单实例转发、最近文件菜单
- 文本选择与复制（跨页选择输出按阅读顺序；双击选词、Shift+点击扩展、Ctrl+A 全选、拖到视口边缘自动滚动；Ctrl+C 或工具栏复制按钮）
- 链接跳转（页内 /GoTo 与外部 URI；悬停高亮 + 手型光标，单击跳转）
- 文件变更检测：磁盘上的 PDF 被替换时弹出提示，可一键重新加载（F5 也可），保留缩放/旋转/页码
- 全文搜索（Ctrl+F；Enter 搜索/下一处、F3 上/下一处；区分大小写与全词匹配；结果列表点击跳转、命中定位到行；搜索中显示页进度）
- 大纲与缩略图侧栏（按需渲染；缩略图按显示尺寸渲染并按文档缓存，当前页高亮）
- 暗色阅读（GPU 反色，不重渲染）、主题跟随系统/浅色/深色
- 最近文件、按文件记住缩放/旋转/页码（翻页即保存）
- 密码 PDF、启动日志、异常日志、崩溃后自动重启并续读最近文件
- 非嵌入中文字体验证（SimSun fallback）
- 加密 PDF 已验证：缺失/错误密码提示，正确密码打开并渲染
- **划词翻译**（Ctrl+Shift+T）：选中文字翻译到右侧译文栏，无选区时翻译本页；支持 DeepSeek 官方端点、任意 OpenAI 兼容本机地址（Ollama / LM Studio）与离线 OPUS-MT 中↔英模型；首次云端翻译需明确同意，API Key 用 DPAPI 加密
- **扫描件识别**（Ctrl+Shift+O 当前页 / Ctrl+Shift+R 全文）：内置 PaddleOCR Tiny（约 6 MB，完全离线），可选下载 Medium 高精度包；识别结果可复制/翻译，并纳入 Ctrl+F 搜索（重启后仍可搜）
- **双语对照**（Ctrl+Shift+B）：整页左原文右译文，按页翻译并缓存，支持扫描页（先识别再翻译）

不做（v1）：注释编辑/表单/签名、打印、arm64 发布。

搜索单次最多返回 5000 条（每页 200 条），到达上限时状态栏会标「结果已截断」。

## 翻译与识别

- **划词翻译**：Ctrl+Shift+T（或工具栏「翻译」）→ 右侧译文栏；没有选区时翻译本页。
  目标语言默认「自动」（中文→English / 英文→简体中文），可固定为其他语言。
- **翻译通道**（设置 →「翻译与识别…」）：
  - 云端：DeepSeek 官方端点（`deepseek-flash`），首次使用需勾选同意；只发送文字，
    不上传 PDF/图片/文件名；思考模式显式关闭。
  - 本机：任意 OpenAI 兼容地址（Ollama / LM Studio），不需要 Key，文字不出本机。
  - 离线：OPUS-MT 中↔英 int8 模型（约 345 MB，按需下载到 `models\translate`）；
    开启后**绝不回退云端**，包缺失会明确报错。
  - API Key 用 Windows DPAPI（当前账户）加密保存；接口地址非法时不会静默回退官方端点。
- **识别**：Ctrl+Shift+O 当前页 / Ctrl+Shift+R 全文（再按一次取消）。默认 Tiny 模型内嵌在
  程序集里（约 6 MB）；Medium（约 96 MB 下载、139 MB 解压）在设置里下载或从本地 zip 导入。
  识别在独立线程 + 独立 PDFium 文档上运行，按 150/200/300 DPI 栅格化，结果只保留文本与行框。
- **扫描件搜索**：识别结果按文件 (length, mtime) 缓存到 `%LOCALAPPDATA%\PdfDesk\ocr\`，
  Ctrl+F 会命中扫描页并跳到命中行（画布上绿色高亮）；换文件/换模型/换 DPI 自动失效。
- **双语对照**：Ctrl+Shift+B，整页左原文右译文；扫描页会先识别再翻译，每页一次请求并缓存。
- 发布包不包含 Medium/OPUS 模型；实测 zip 85 → 106 MB、解压 231 → 284 MB（Tiny 模型 + ONNX 原生库 + 引擎程序集）。



## 构建与运行

```bash
dotnet build PdfDesk.slnx
dotnet test tests/PdfDesk.Core.Tests/PdfDesk.Core.Tests.csproj
dotnet test tests/PdfDesk.Integration.Tests/PdfDesk.Integration.Tests.csproj
dotnet run --project tools/PdfDesk.Bench -- samples/sample.pdf
```

应用输出：`src/PdfDesk.App/bin/Debug/net10.0-windows10.0.19041.0/win-x64/PdfDesk.exe`。
`pdfium.dll` 由 `bblanchon.PDFium.Win32` 自动复制到输出目录。

## 打包

一键打包（构建 → 单测 → 集成测试 → 发布 → 带版本号的 zip + sha256 → 用发布版 exe 做冒烟启动）：

```bash
package.cmd                                                # 双击也可以
powershell -NoProfile -ExecutionPolicy Bypass -File tools\package.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File tools\package.ps1 -SkipTests -OpenFolder
```

产物：

- `dist/PdfDesk-<version>-win-x64.zip`（约 85 MB）+ 同名 `.sha256`
- `dist/PdfDesk-win-x64/Release/`（约 231 MB，解压即用）

版本号取自 `PdfDesk.App.csproj` 的 `<Version>`；脚本会读它来命名 zip。任一环节失败（构建/测试/发布/冒烟）都会以非零退出码结束，可用于 CI。

只做发布、不做测试与冒烟：

```bash
powershell -NoProfile -ExecutionPolicy Bypass -File tools/publish.ps1
```

`publish.ps1` 负责：`dotnet publish -r win-x64 --self-contained`、补齐 WinUI 漏掉的 `.xbf`/`.pri`、去掉 Windows App SDK 带入的
`onnxruntime.dll`/`DirectML.dll`（约省 40 MB）、写入包内 `README.txt`、打 zip。
WinUI 非打包发布可能漏掉编译后的 XAML，所以必须用 `smoke.ps1 -ExePath <发布版 exe>` 验证。

## 注册到 PDF 的“打开方式”

发布包根目录自带 `register-file-association.bat`，双击即可；仓库内也可手动执行：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools\register-file-association.ps1 -ExePath "D:\Apps\PdfDesk\PdfDesk.exe"
```

- 只写当前用户（HKCU）：ProgID、`Applications\PdfDesk.exe`、`.pdf\OpenWithProgids`、默认应用能力，不抢占默认程序。
- 之后右键 PDF → 打开方式 → 选择其他应用 → PdfDesk → 勾选“始终使用”。
- 加 `-Unregister` 可撤销；`-MakeDefault` 会顺带写入 HKCU 的 `.pdf` 默认值并打开默认应用设置（Windows 仍以用户在设置里的选择为准）。
- 移动了 `PdfDesk.exe` 所在目录后需重新运行脚本。

## 验证工具

- `tools/smoke.ps1`：启动应用、打开样例、只截取 PdfDesk 窗口、检查启动日志与崩溃。
- `tools/ui-verify.ps1`：UIA 验证搜索、暗色、侧栏、缩略图、旋转、单实例多标签。
- `tools/restore-verify.ps1`：预置阅读位置，验证续读与旋转页渲染。
- `tools/large-doc-verify.ps1`：2000 页/300 MB 文档跳转到末页并截图、记录内存。
- `tools/selection-v2.ps1`：SendInput 鼠标拖选 + 工具栏复制按钮 + 剪贴板校验（已验证复制整页文本）。
- `tools/link-verify.ps1`：生成带链接注释的样例，点击页内链接验证跳页，并用 Ctrl+A/Ctrl+Insert 校验全选复制。
- `tools/reload-verify.ps1`：打开 2 页 PDF 后在磁盘上换成 3 页版本，验证「文件已变更」提示、点击重新加载后页码变 3。
- `tools/autoscroll-verify.ps1`：拖选到视口底边并保持，验证边缘自动滚动把选区延伸到第 2 页。
- `tools/password-verify.ps1`：加密 PDF 密码框（错误密码保持弹窗、正确密码打开）。
- `tools/translate-verify.ps1`：本地 HTTP stub + UIA 验证划词/本页翻译、译文栏与「同文不再请求」缓存。
- `tools/ocr-verify.ps1`：`--make-scan` 生成图片型 PDF，验证当前页识别、译文栏文本与二次点击命中缓存。
- `tools/scan-search-verify.ps1`：识别全文 → 搜索扫描页文字 → 重启后仍能搜到（落盘缓存）。
- `tools/offline-verify.ps1`：下载/复用 OPUS-MT 离线包（约 345 MB）后验证离线翻译（可 `-SkipDownload`）。
- `tools/picker-verify.ps1`：Ctrl+O 文件选择框，前台化后输入路径并打开为新标签。
- `tools/publish.ps1`：自包含发布 + 精简 + 包内说明 + zip。
- `tools/package.ps1`：一键打包（构建/测试/发布/版本化 zip + sha256/冒烟），配套根目录 `package.cmd`。
- `tools/make-icon.py`：重新生成 `src/PdfDesk.App/Assets/AppIcon.ico`（16–256 px 逐尺寸绘制后打包，需 Pillow）；
  `--compare <目录>` 输出各方案对比图。默认 `fold-bare`（**透明背景**：白纸 + 红色折角，无底板无描边，
  浅色背景靠一层很淡的投影撑轮廓，20 px 以下不投影）。同脚本还留着 `fold`（深色圆角底板）与 `paper`/`stack` 备选。

样例生成：

```bash
dotnet run --project tools/PdfDesk.Bench -- --make-sample samples/sample.pdf
dotnet run --project tools/PdfDesk.Bench -- --make-large samples/large-2000.pdf 2000
dotnet run --project tools/PdfDesk.Bench -- --make-vector samples/vector-4000.pdf 4000
dotnet run --project tools/PdfDesk.Bench -- --make-scan samples/scan-1page.pdf
```

识别/离线翻译相关的辅助命令：

```bash
# 生成 Medium OCR 模型包（约 96 MB zip；同时刷新 src/PdfDesk.Ml/Ocr/MediumPackManifest.g.cs）
dotnet run --project tools/PdfDesk.MlExport -- . dist\ocr-medium

# 下载 OPUS-MT 离线翻译包（约 345 MB，两个方向）
dotnet run --project tools/PdfDesk.Bench -- --download-offline "%LOCALAPPDATA%\PdfDesk\models\translate"

# 查看某 PDF 的页数/文字层字符数/100 DPI 渲染的非白像素（排障用）
dotnet run --project tools/PdfDesk.Bench -- --probe samples/sample.pdf
```

渲染路线对比（逐瓦片 vs 整页+切块）：

```bash
dotnet run --project tools/PdfDesk.Bench -- --tile-bench samples/vector-4000.pdf 2048
```

## 实测结果

| 场景 | 结果 |
|---|---|
| 2000 页 / 553 KB | 头部 28 ms，首批 161 页 4 ms，首屏绘制约 0.41 s；页信息全量 478 ms（后台完成，不阻塞阅读） |
| 2000 页 / 553 KB（基准工具） | 打开 75 ms，预览 20 页 8 ms，PrivateBytes 94 MB |
| 2000 页 / 300 MB | 打开 1745 ms，滚动模拟 100 tiles 27 ms，PrivateBytes 93 MB |
| 2000 页 / 300 MB（真实 UI） | 跳到第 2000 页，缓存 112 MB，PrivateBytes 274 MB，页面内容正确渲染 |
| 冷启动（发布版） | 进程启动 → 窗口激活约 0.87 s，首个页面绘制约 1.38 s |
| 瓦片缓存 | 100 个 512² 瓦片后占用 77 MB，未超 128 MB 预算 |

交互验证方式：用 `tools/ui-verify.ps1` 等脚本通过 UIA 驱动真实窗口操作并断言结果（不再保存截图，逐项结论见 `docs/verification.md`）。

已通过 UIA 实测：搜索（2 处命中）、下一处、F3 跳转、50% 缩放、适应宽度 152%、整页 61%、Ctrl+滚轮 100%→115%、400% 缩放、页码跳转到第 2 页并渲染旋转内容、2000 页文档跳转到末页并渲染、大纲与缩略图跳页、Ctrl+G 聚焦页码、Ctrl+0/1、Ctrl+W 关标签、暗色阅读、应用主题切深色/恢复系统、设置缓存 128→64→128、最近文件菜单、Ctrl+O 文件选择框打开新标签、真实 Explorer 拖放打开新标签、单实例双标签、密码流程、续读（含 125% + 旋转）、鼠标拖选 + 复制整页文本（工具栏与 Ctrl+Insert）、链接注释跳转（`tools/link-verify.ps1`，`follow link page=1`）、Ctrl+A 全选复制（跨 2 页）、文件变更提示与重载（`tools/reload-verify.ps1`，2 页→3 页）。状态栏/搜索状态已设置为 UIA LiveRegion Polite。

## 架构

```
WinUI 3 (TabView / CommandBar / 侧栏)
   └─ PdfCanvasHost (CanvasControl + 透明 ScrollViewer, 水平/垂直平移)
        └─ DocumentTabViewModel (布局、调度、搜索、选区、缩略图、续读)
             ├─ PdfDocument / PdfTextPage  (PDFium P/Invoke, 每线程一个实例)
             ├─ PageLayoutEngine / ZoomMath
             ├─ SelectionRange / SelectionTextBuilder
             └─ RenderScheduler → 1 个渲染线程 → TileCache (LRU)
```

- PDFium 为 BSD-3-Clause、非 V8 构建；PDF 只读打开，不执行 JS。
- 渲染线程各自打开独立 `FPDF_DOCUMENT`，规避 PDFium 线程限制。
- **渲染线程数为 1**：实测两个并发 worker 会让非嵌入中文字体的系统回退互相干扰，整页变空白；单 worker 渲染中文正常。
- CPU 瓦片缓存是唯一权威；GPU 只保留可见窗口（≤64 张位图）。

细节与已踩坑见 [docs/architecture.md](docs/architecture.md)；历史改动归档见 [docs/archive/](docs/archive/)。

## 已知限制 / 待真机确认

- 鼠标拖选与复制已实测（SendInput 拖选 + 工具栏复制 + Ctrl+Insert，剪贴板得到选中文本）；本环境合成 Ctrl+C 被拦截，Ctrl+C 键需真机确认（与 Ctrl+Insert/按钮走同一路径）。
- 非嵌入中文字体已验证可渲染（SimSun 系统回退）；其他字体与复杂 CMap 仍建议用真实文档复核。
- 拖放已用真实 Explorer 拖拽验证（标签 1→2，`drop received/open` 日志）。
- 高倍缩放或旋转后页面宽于视口时可水平滚动，但不会自动适配；可用“适应宽度”。
- 缩略图为按需渲染，超大文档首次打开侧栏会有加载过程。
- 扫描页文字在右栏中复制/翻译/搜索；画布上暂不支持对 OCR 文字拖选（原生文字层不受影响）。
- 双栏排版的扫描件，OCR 按行聚类可能把左右栏交错，翻译顺序会受影响。
- 首次识别会加载 Tiny 引擎（约数百毫秒）；空闲 5 分钟后自动释放，也可在设置里手动释放；关闭最后一个标签时同样会释放。
- 离线翻译引擎按方向缓存（每方向约 700 MB 峰值）；关闭最后一个标签时释放，若关闭时仍有翻译在跑，会等这次翻译结束再释放。
- OCR 引擎释放后仍有约 220 MB 原生分配由第三方库保留到进程退出（下次识别复用，不是持续泄漏）；需要完全归还时只能把识别放到子进程。
- Medium 模型包默认从发布资产下载；仓库不是公开可匿名下载时，请在设置里换地址或从本地 zip 导入。
