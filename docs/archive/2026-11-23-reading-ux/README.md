# 归档：2026-11-23 阅读体验批次

这一批工作的存档：改动清单、验证记录、关键截图。

## 内容

| 文件 | 说明 |
|---|---|
| `CHANGELOG.md` | 7 个批次的改动清单、验证汇总、已知限制 |
| `screenshots/window.png` | 日常阅读界面（状态栏左右分栏、页面投影、工具栏分组） |
| `screenshots/ui-search.png` | 搜索面板：Aa / 全词开关、结果列表、当前命中橙色高亮 |
| `screenshots/ui-reload-bar.png` | 文件变更提示条「文件已变更 · 重新加载」 |
| `screenshots/ui-autoscroll.png` | 拖选到视口底边后自动滚动：回到第 1 页可见整页文字被选中（选区实际已延伸到第 2 页） |
| `screenshots/ui-large-page2000.png` | 2000 页文档跳到末页（分块打开后正常渲染） |
| `screenshots/ui-link.png` | 点击页内链接跳转到第 2 页 |

## 代码层面的落点

- 渲染/显示：`src/PdfDesk.App/Controls/PdfCanvasHost.xaml.cs`、`src/PdfDesk.App/ViewModels/DocumentTabViewModel.cs`
- PDF 能力：`src/PdfDesk.Core/Pdf/PdfDocument.cs`、`PdfLink.cs`、`Core/Interop/PdfiumNative.cs`
- 交互与窗口：`src/PdfDesk.App/MainWindow.xaml(.cs)`、`Views/PdfTabView.xaml(.cs)`、`LinkLauncher.cs`
- 设计与坑位记录：`docs/architecture.md`（渲染性能实测、页信息分块、链接、选区、文件变更各节）

## 复跑验证

```bash
dotnet build src/PdfDesk.App/PdfDesk.App.csproj
dotnet test  tests/PdfDesk.Core.Tests/PdfDesk.Core.Tests.csproj
dotnet test  tests/PdfDesk.Integration.Tests/PdfDesk.Integration.Tests.csproj

powershell -File tools/smoke.ps1
powershell -File tools/ui-verify.ps1
powershell -File tools/link-verify.ps1
powershell -File tools/reload-verify.ps1
powershell -File tools/autoscroll-verify.ps1
powershell -File tools/large-doc-verify.ps1

# 渲染路线对比（逐瓦片 vs 整页+切块）
dotnet run --project tools/PdfDesk.Bench -- --make-vector samples/vector-4000.pdf 4000
dotnet run --project tools/PdfDesk.Bench -- --tile-bench samples/vector-4000.pdf 2048
```

截图均由 `PrintWindow` 抓取（仅 PdfDesk 窗口），脚本会覆盖写入 `samples/ui-*.png`。
