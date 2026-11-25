# 归档：2026-11-23 阅读体验批次

这一批工作的存档：改动清单与验证记录（截图按仓库规则不落盘，结论均为文字与数值）。

## 内容

| 文件 | 说明 |
|---|---|
| `CHANGELOG.md` | 7 个批次的改动清单、验证汇总、已知限制 |

当年随批次保存的窗口截图（日常界面、搜索面板、文件变更提示条、拖选边缘自动滚动、2000 页跳末页、页内链接跳转）已按「截图不入库」规则删除；结论保留在 `docs/verification.md`。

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

验证脚本仍会 `PrintWindow` 抓图做断言（仅 PdfDesk 窗口），输出只写到 `%TEMP%\PdfDesk-verify\`，不进版本库。
