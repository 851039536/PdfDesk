# PdfDesk 验证矩阵（v1）

对照已批准的 [计划](file:///C:/Users/ch190006/.qoder-cn/plans/slim-grove-sandpiper.md) 与 v1 范围逐项列出证据。凡标记“真机”的项，均为当前无交互桌面环境无法自动注入的交互。

## 功能

| 需求 | 证据 | 状态 |
|---|---|---|
| 连续滚动 + 分块渲染 | 2000 页/300 MB UI 跳转末页并渲染：页面内容正确、无白页、无整屏灰 | 已验证 |
| 缩放：预设 / 适应宽度 / 整页 / Ctrl+滚轮 / 400% | UIA 实测各档位生效：50%、适应宽度 152%、整页 61%、Ctrl+滚轮 100%→115%、400% 下文字仍清晰 | 已验证 |
| 旋转 | UIA 旋转 90° 后内容按 /Rotate 正确重排，重开文档仍按该旋转渲染 | 已验证 |
| 文本选择 + 复制 | SendInput 拖选 + 工具栏复制，剪贴板得到整页文本；Ctrl+Insert 键盘路径实测；跨页拼接集成测试 | 已验证 |
| 全文搜索 + 高亮 + 下一处 + F3 | UIA 实测 2 处命中：下一处跳到 2/2，F3 回到 1/2，当前命中橙色高亮 | 已验证 |
| 大纲 / 缩略图 + 跳页 | 大纲项（Chapter One）可点击跳转；点缩略图跳到 2/2 | 已验证 |
| 多标签 / 单实例 | 进程数=1，双标签共存，Ctrl+W 由 2 个标签变为 1 个 | 已验证 |
| 最近文件菜单 | UIA 找到 `sample.pdf` 并点击 | 已验证 |
| 记忆缩放/旋转/页码 | 重开文档回到第 2 页；125% + 旋转组合同样恢复 | 已验证 |
| 密码 PDF | 集成测试 + UIA：错误密码保持弹窗、正确密码正常打开 | 已验证 |
| 暗色阅读 / 应用主题 / 设置 | UIA 切换暗色阅读与系统主题；缓存 128→64→128 落盘 | 已验证 |
| 打开：命令行 / 最近 / 文件选择框 | 冒烟命令行打开；最近项；Ctrl+O 选择框输入路径打开新标签 | 已验证 |
| 打开：拖放 | 真实 Explorer 拖拽 `sample-drop.pdf` 进入窗口，标签 1→2，日志 `drop received/open` | 已验证 |
| 非嵌入中文 | SimSun + UniGB-UCS2-H 页面渲染正常（非空页），文本抽取正确 | 已验证 |
| Ctrl+C 键盘复制 | 合成 Ctrl+C 被安全软件/系统拦截；Ctrl+Insert 与复制按钮已验证同一路径；已注册 Accelerator + KeyDown 兜底 | 已验证（Ctrl+Insert）/ 真机（Ctrl+C 键） |
| 快捷键提示不再卡在页面上 | 根因：加速键挂在铺满窗口的根 Grid 上，WinUI 会把「Ctrl+O」提示画在鼠标处、文件框关闭后不消失。`KeyboardAcceleratorPlacementMode="Hidden"` 后，同一脚本轮询 30 次（4.5 s）无弹出窗口（修复前持续 ≥2 s）；Ctrl+O / Ctrl+F / Ctrl+1 行为不变 | 已验证 |
| 滚轮平滑滚动 | 诊断日志：单格 4→132.5，约 220 ms 收敛，无内置分步滚动叠加与回弹；Spacer 层拦截 | 已验证（合成输入） |
| Mac 风极简 UI | 工具栏按钮改无边框透明底、悬停浮出圆角底色；分组用留白替代竖线；画布背景对齐系统色、页面阴影改多层衰减软投影、边框降到几乎不可见；状态栏去底色块。33 单测 + 17 集成测试通过，Debug/Release smoke 无崩溃 | 已验证 / 真机（主题切换、悬停手感） |
| 启动闪退（pdfium CHECK） | 崩溃转储定位到 `pdfium!FPDF_LoadPage`，且同时有另一线程在 pdfium 内（文件读取回调）。所有 PDFium 入口加进程级锁 `PdfiumGate`（文档/文本页/渲染/初始化/销毁）；`PDFDESK_TRACE=1` 可输出渲染轨迹到 `%LOCALAPPDATA%\PdfDesk\render-trace.log`。33 单测 + 17 集成测试、Debug/发布版 smoke 通过；问题 PDF 真实打开 4 次未复现，间歇性问题待真机继续观察 | 部分验证（需真机复测） |
| 翻页连续、无灰屏空档 | 根因：可见页范围把视口底边所在的页又减了 1（`FirstPageIntersecting(bottom)-1`），视口横跨两页时下一页整个不画。修复为「最后一个 top 早于视口底边的页」；同时给 ±1 页预取低清整页与靠视口那一屏瓦片、保留相邻页低清 GPU 图、续读位置改为停稳 700 ms 后落盘。2000 页文档连续滚轮录帧对比：修复前页尾到下一页之间整屏只剩背景色（页面区白像素 0%、背景 100%），修复后两页同时可见且下一页文字已渲染（白 92.5%、背景 6.3% 即正常页间距）。4 个新单测覆盖跨页/边界/分块加载尺寸更新 | 已验证（合成输入）/ 真机（连续快速滚动手感） |
| 文字清晰度 | 瓦片桶精度 1/1024；偏移 0 与 46.5 两帧对齐后逐像素 diff=0 | 已验证 |
| PDF“打开方式”注册 | HKCU 下 ProgID / Applications / OpenWithProgids / RegisteredApplications 写入正确，卸载可完整回滚 | 已验证（注册表）/ 真机（菜单中点选） |

## 性能与安全

| 指标 | 结果 |
|---|---|
| 冷启动（发布版） | 进程启动 → 窗口激活约 0.5–0.9 s，首帧 < 1.4 s |
| 2000 页文档打开 | 75 ms（553 KB）/ 1745 ms（300 MB） |
| 2000 页直接跳末页 | 缓存 112 MB，PrivateBytes 274 MB，内容正确 |
| 滚动模拟 100 tiles | 27 ms，缓存 77/128 MB |
| 单页像素上限 | 16000 px 硬上限（渲染 + 缩放桶双重钳制） |
| 线程模型 | 单渲染线程（规避 PDFium 非嵌入字体并发回退失效） |
| 崩溃处理 | startup.log / crash 日志、RegisterApplicationRestart、翻页即保存位置 |

## 自动化命令

```bash
dotnet build PdfDesk.slnx
dotnet test tests/PdfDesk.Core.Tests/PdfDesk.Core.Tests.csproj
dotnet test tests/PdfDesk.Integration.Tests/PdfDesk.Integration.Tests.csproj
powershell -File tools/ui-verify.ps1
powershell -File tools/password-verify.ps1
powershell -File tools/restore-verify.ps1
powershell -File tools/selection-v2.ps1 -Configuration Debug
powershell -File tools/large-doc-verify.ps1
powershell -File tools/picker-verify.ps1
powershell -File tools/publish.ps1
powershell -File tools/smoke.ps1 -ExePath dist/PdfDesk-win-x64/Release/PdfDesk.exe
```

测试：101 单测 + 21 集成测试全绿。发布包：`dist/PdfDesk-win-x64-Release.zip`（约 106 MB）。

## 真实文档验证：HDT578 Quokka FW Release Note P0.0.B（2026-12-11/12）

用外部真实文档（16 页、混合横竖版、带目录链接与大纲、标 Top Secret，**未入库**）做了一轮真实操作验证：
UIA + SendInput 驱动窗口，像素/剪贴板/日志校验，关键页人工看图。截图只在 `%TEMP%\PdfDesk-verify\`。

### 文档画像（决定测试点）

| 属性 | 值 |
|---|---|
| 页数/尺寸 | 16 页；p1–p14 595.32×841.92，p15–p16 841.92×595.32（改 MediaBox，无 `/Rotate`） |
| 字体 | 12 个内嵌 TrueType 子集（Arial/Times/Calibri），Identity-H + WinAnsi |
| 链接/大纲 | p2 上 23 个 `/Subtype /Link`（全部目录项，目标含 p15/p16）；大纲 14 个顶级 + 9 个子项（13.1–13.5、14.1–14.4） |
| 特殊内容 | `Top Secret` 红块是 355×57 带 SMask 的图片，**不是文字**（不可搜索/复制，属文档本身） |
| 路径 | 含中文、空格、全角括号与 `2.` 前缀 |

### 通过项（关键数值）

| 项目 | 结果 |
|---|---|
| 打开 | 文档头 11–36 ms，首批页信息 16/16 用 47–55 ms，首帧 < 1.4 s；无 crash.log |
| 渲染 | p1 logo 透明底正常；p2 目录点线；p3/p13 表格边框+灰表头+红色图片；p15/p16 横版 1122×793（100%） |
| 链接/大纲/缩略图 | 目录首条 p2→p3；大纲展开后 23 项，`13.1`→p13；缩略图 16 项，p15/16 为 88×62 横版，点第 15 项→p15 |
| 搜索 | `Firmware` 29、`P0.0.B` 6、`0x03F0` 2、`To be update in the next release.` 5、`T3001/T4001` 1；大小写敏感 `firmware` 2；全词 `Issue` 12 vs 22；p16 命中高亮 187 px |
| 复制 | p3 首行拖选得到 41 字符（`P0.0.1 T3001/T4001 09/17/2026 EVT release`）；Ctrl+A 18,155 字符、0 个 U+FFFD、页序 p1→p16 |
| 翻译/识别 | 选中 `FIRMWARE` 2.1 s 出“飞行”；整页 17.2 s/468 字；双语 17.9 s；OCR p3 1 s/787 字；全文识别对纯文字层文档正确提示“没有可识别的页” |
| 暗色/旋转/滚动 | 暗底亮字无残留白页；旋转 4 次内容不裁切；100% 滚 p1→p16 无整屏灰帧 |
| 单实例转发 | 先开 `sample.pdf`，再用带空格中文路径启动第二实例：标签 1→2、进程仍 1 |

### 发现并修复的问题

| 严重度 | 问题（复现） | 根因 | 修复后证据 |
|---|---|---|---|
| P1 | p14 在 100% 按 400% 跳到 p4；p15 旋转后跳到 p11 | `ScrollViewer` extent 未更新就 `ChangeView`，目标被旧范围夹住；旋转先被夹再读 `CurrentPage` | 修复后 p14 100%→400% 仍第 14 页；p15 连转 4 次仍第 15 页 |
| P1 | 旋转 90°/270° 后“适应宽度/整页”算错；混合页宽文档“适应宽度”把当前页横向挤出视口 | `FitWidth/FitPage` 未叠加用户旋转；页面按全篇最宽页居中，但适配后未横向定位 | 旋转后 p15 整页 75%、全页可见（131–974）；p3 适应宽度 234%，页面 20–1875 填满 |
| P1 | 第二实例转发带空格路径只激活窗口、不开标签 | 激活参数用 `Split(' ')` 拆，把带引号路径拆碎 | 新增引号感知解析 + 8 单测；端到端标签 1→2 |
| P2 | 大纲只显示 14 个顶级项，子项全丢 | `TreeView.ItemTemplate` 没把 `Children` 接到子 `TreeViewItem` | 展开后 23 项，子项可点击跳页 |
| P2 | 表格行选区高亮偏深（同一行画了两遍） | 单元格基线差 <0.5 pt，按 bottom 分桶产生两个重叠矩形 | 合并纵向重叠矩形后高亮色 (145,197,238) 单层 |

### 回归

- `dotnet build PdfDesk.slnx` 0 错误；101 单测 + 21 集成测试全绿。
- `tools/smoke.ps1`（Debug 与发布版 dist exe，真实文档）通过；`ui-verify.ps1`、`selection-v2.ps1`、`link-verify.ps1` 通过。
- `tools/publish.ps1` 产出 106 MB zip；发布版打开同一文档 11 ms / 首批 54 ms。

### 模型内存与释放（2026-12-12 复核）

`翻译 + OCR` 的峰值内存和关闭标签后的释放此前只是观察项，现做了实测与修复：

| 场景 | 修复前 | 修复后 |
|---|---|---|
| OCR 当前页（Tiny） | 226 → 517 MB（+291） | 175 → 478 MB（+303） |
| 关闭标签后 | 1083 MB，+62 s 仍是 1083 MB（**完全不释放**） | 478 → 397 MB（-81），+62 s 397 MB |
| 整页离线翻译（p2，946 MB 峰值） | — | 916 → 224 MB（-692） |
| OCR + 整页翻译同时用 | 1093 MB，关标签 1083 MB | 1372 → 622 MB（-750） |
| 连续 3 次“OCR→关标签→重开” | — | 关闭后 415/396/410 MB，稳定不增长 |
| 连续 3 次“翻译→关标签→重开” | — | 关闭后 201/210/218 MB，稳定不增长 |

- 根因：`OfflineTranslationService` 按方向缓存 3 个 ONNX session，`OcrEngine.Shared` 是进程单例，二者都没有随标签关闭释放；`OcrEngine.ReleaseIfIdle` 虽然实现了，但**全仓没有任何调用方**（README 的“空闲 5 分钟释放”此前没有落地）。
- 修复：最后一个标签关闭时释放离线翻译 session 与 OCR 引擎（翻译用活跃计数延迟到进行中的翻译结束，避免 Dispose 正在 Run 的 session）；OCR 增加每分钟检查、空闲 5 分钟自动释放；释放后强制一次 LOH 压缩回收。
- 残留：释放后托管堆仅 3 MB、`loaded=False`，但进程 PrivateBytes 仍比空载高约 220 MB（OCR）/ 75 MB（翻译）。这部分是 Sdcb/ONNX 的原生分配，Windows 堆保留、下次加载会复用；3 轮循环不增长，属有界保留而非泄漏。要完全归还只能把识别/翻译放进可结束的子进程。
- 未采用：关闭 ONNX CPU arena（`EnableCpuMemArena=false`）后整页翻译从 17.9 s 掉到 36.9 s，而关闭后的残留没有改善，已回退。

### 观察项 / 未覆盖

- 标签与窗口标题取 PDF 元数据标题（繁体长标题、会截断），是否改成文件名属产品取舍。
- 空载 PrivateBytes 146–200 MB；缩放/旋转 5 轮后 367 MB 稳定；模型内存见上一节（关闭最后一个标签会释放，另有约 220 MB OCR 原生分配保留到进程退出）。
- 合成 Ctrl+C 仍被本环境拦截（Ctrl+Insert/按钮已验）；跨显示器 DPI 未复测。

