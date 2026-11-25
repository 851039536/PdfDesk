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

测试：33 单测 + 17 集成测试全绿。发布包：`dist/PdfDesk-win-x64-Release.zip`（约 101 MB）。
