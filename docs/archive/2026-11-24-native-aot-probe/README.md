# 探测记录：Native AOT 可行性（2026-11-24）

问题：当前 PdfDesk（WinUI 3 + Win2D + PDFium，.NET 10 / WindowsAppSDK 2.0.1 / WinUI 包 2.0.12）
能不能用 `PublishAot=true` 出原生 AOT 包？

> 要给 WinUI 团队看的英文报告在 [WinUI-AOT-issue.md](WinUI-AOT-issue.md)（含环境、复现步骤、证据、待问问题）。
> 本文件是中文过程记录。

## 结论

**现在跑不通**，卡在 WinUI 的 XAML 编译器（`MarkupCompilePass1`），不是业务代码的问题。
同一个项目**只开裁剪不 AOT 可以正常发布**，说明 IL2026/IL3050 这类分析告警不是拦路虎。

补充：用一个**只有 6 个文件的空白 WinUI 3 工程**（`minimal-repro/`，无 Win2D、无 PDFium、无任何第三方包）
同样失败，说明与本项目的依赖无关。

## 实测矩阵（完整应用 / 最小工程）

| # | 组合 | 结果 |
|---|---|---|
| 1 | 默认 Release publish（`PublishReadyToRun=true`） | ✅ 85 MB，运行正常 |
| 2 | `-p:PublishTrimmed=true` | ✅ 能出包，仅 2 条 `IL2026`（`AppStateStore` 的反射式 `JsonSerializer`） |
| 3 | `-p:PublishAot=true`（干净 obj） | ❌ `MarkupCompilePass1` → `XamlCompiler.exe` 退出码 1，**零输出** |
| 4 | AOT + `PublishReadyToRun=false` | ❌ 同上 |
| 5 | AOT + `EnableBindingDiagnostics=false` | ❌ 同上（`input.json` 里该开关确实已消失，所以**它不是原因**） |
| 6 | AOT + `PublishTrimmed=false` | ❌ 同上 |
| 7 | AOT + `DebugType=none -p:DebugSymbols=false` | ❌ 同上 |
| 8 | AOT + `Microsoft.Windows.CsWinRT 2.3.1` + `EnableUnsafeBlocks=true`（完整应用） | ❌ 同上 |
| 9 | AOT（最小 6 文件工程） | ❌ **同样失败**，报错行完全一致 |
| 10 | 最小工程普通 publish | ✅ 成功 |
| 11 | 单独 `dotnet build -t:MarkupCompilePass1` | ❌ 同样 MSB3073（该 target 依赖完整构建的增量状态，不能单独跑） |

## 已经排除的方向

- **不是代码问题**：最小工程空窗口照样失败；裁剪单独使用可正常出包。
- **不是绑定诊断开关**：`EnableBindingDiagnostics` 是 WinUI targets 里唯一对 `PublishAot` 做出反应的地方
  （`Microsoft.UI.Xaml.Markup.Compiler.interop.targets:96`），但强行关掉后仍失败。
- **不是 ILC 阶段**：报错发生在 XAML 编译，`ilc.exe` 根本没被调用。
- **不是 XamlCompiler 崩溃**：Windows 事件日志里没有 `Application Error` / `.NET Runtime` 记录，
  手动执行同一条命令也是静默退出 1。

## 仍未确定

- 同项目 AOT / 非 AOT 的 `input.json` 存在差异（`ReferenceAssemblies` 为空、`CompileMode=RealBuildPass1`、
  `DisableXbfLineInfo` 取值不同），但无法判断哪一项是决定性的——编译器不吐任何诊断。
- 本机 10.0.100-rc.1 SDK 安装损坏（`Microsoft.DotNet.Cli.Parser` 初始化异常），没法做 SDK 版本二分，
  因此也不能排除「SDK 11 RC + WASDK 2.0.x」组合特有的问题。

## 官方口径

Windows App SDK 1.6 发行说明称已支持 `PublishAot`，要求：引用 `Microsoft.Windows.CsWinRT`（≥2.1.1）、
把需要 AOT 的类标 `partial`、必要时开 `EnableUnsafeBlocks`。第 8 条按此配置仍失败。

## 就算编译器过了，剩下的坑

| 位置 | 问题 | 处理 |
|---|---|---|
| `PdfDesk.Core/Storage/AppStateStore.cs` | `JsonSerializer.Serialize/Deserialize<T>` 反射序列化，AOT 下失效（IL3050） | 改 `JsonSerializerContext` 源生成 |
| Win2D `CanvasControl` | 通过 WinRT 投影 + XAML 激活创建，AOT 兼容性未验证 | 需实测 `CreateResources`/`OnDraw` |
| PDFium P/Invoke | 结构体均为 blittable，代码中没有 `GetDelegateForFunctionPointer` | 基本无风险 |
| `AppInstance` / `FileOpenPicker` | WinRT 激活依赖元数据注册 | 需实测 |

## 建议

1. 继续用 `PublishReadyToRun`（已开），冷启动 0.5–0.9 s，AOT 的主要收益已拿到大半。
2. 想减体积再考虑 `PublishTrimmed`（实测可行），前提是先把 JSON 改成源生成，避免设置丢失。
3. AOT 等 WinUI 侧确认；届时先拿 Win2D 的最小样例验证，再动主工程。

## 目录内容

| 路径 | 说明 |
|---|---|
| `WinUI-AOT-issue.md` | 给 WinUI 团队的英文问题报告（可直接当 issue 正文） |
| `minimal-repro/MinimalRepro/` | 6 文件最小复现工程 |
| `logs/aot-publish.log` | 最小工程 AOT 发布失败原始日志 |
| `logs/publish-normal.log` | 同工程普通发布成功日志 |
| `logs/aot-*.log` | 关闭绑定诊断 / 关闭裁剪 / 关闭调试符号等变体日志 |
