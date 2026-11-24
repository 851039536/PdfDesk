# 探测记录：Native AOT 可行性（2026-11-24）

问题：当前 PdfDesk（WinUI 3 + Win2D + PDFium，.NET 10 / WindowsAppSDK 2.0.1 / WinUI 包 2.0.12）
能不能用 `PublishAot=true` 出原生 AOT 包？

## 结论

**现在跑不通**，卡在 WinUI 的 XAML 编译器（`MarkupCompilePass1`），不是业务代码的问题。
同一个项目**只开裁剪不 AOT 可以正常发布**，说明 IL2026/IL3050 这类分析告警不是拦路虎。

## 实测矩阵

| # | 组合 | 结果 |
|---|---|---|
| 1 | 默认 Release publish（`PublishReadyToRun=true`） | ✅ 85 MB，运行正常 |
| 2 | `-p:PublishTrimmed=true` | ✅ 能出包，附 2 条 `IL2026`（`AppStateStore` 的反射式 `JsonSerializer`） |
| 3 | `-p:PublishAot=true`（干净 obj） | ❌ `MarkupCompilePass1` → `XamlCompiler.exe` 退出码 1，**零输出** |
| 4 | AOT + `PublishReadyToRun=false` | ❌ 同上 |
| 5 | AOT + `EnableBindingDiagnostics=false` | ❌ 同上 |
| 6 | AOT + `Microsoft.Windows.CsWinRT 2.3.1` + `EnableUnsafeBlocks=true` | ❌ 同上 |
| 7 | AOT + `DisableXbfLineInfo=true` | ❌ 同上 |
| 8 | 单独 `dotnet build -t:MarkupCompilePass1`（非 AOT） | ❌ 同样 MSB3073（该 target 依赖增量状态，不具独立性） |

## 关键证据

- 对比 AOT 与非 AOT 的 `input.json`：**唯一差异**是 `FeatureControlFlags` 多了 `EnableBindingDiagnostics`。
  来源是 `Microsoft.UI.Xaml.Markup.Compiler.interop.targets:96`：
  `IsAotCompatible=='true' or PublishAot=='true'` 时自动打开绑定诊断——即使命令行传 `false` 也没绕过。
- `Microsoft.WindowsAppSDK.WinUI 2.0.12` 的全部 targets/props 里，只有这一处出现 `PublishAot`，
  没有任何 AOT 专用代码生成开关；`Microsoft.WindowsAppSDK*` 系列包也没有 `IsAotCompatible` 声明。
- 环境：.NET SDK 11.0.100-rc.3（目标 `net10.0-windows10.0.19041.0`），`Microsoft.WindowsAppSDK 2.0.1`。

## 官方口径

Windows App SDK 1.6 发行说明称已支持 `PublishAot`，但要求：
引用 `Microsoft.Windows.CsWinRT`（≥2.1.1）、把需要 AOT 的类标 `partial`、必要时开 `EnableUnsafeBlocks`。
本仓库试到第 6 条仍失败，说明在本机这套 SDK/包组合上，WinUI 侧 AOT 链路没打通（工具链问题，非代码问题）。

## 就算编译器过了，剩下的坑

| 位置 | 问题 | 处理 |
|---|---|---|
| `PdfDesk.Core/Storage/AppStateStore.cs` | `JsonSerializer.Serialize/Deserialize<T>` 反射序列化，AOT 下直接失效（IL3050） | 改 `JsonSerializerContext` 源生成 |
| Win2D `CanvasControl` | 通过 WinRT 投影 + XAML 激活创建，AOT 兼容性未验证 | 需实测 `CreateResources`/`OnDraw` |
| PDFium P/Invoke | 结构体均为 blittable，代码中没有 `GetDelegateForFunctionPointer` | 基本无风险 |
| `AppInstance` / `FileOpenPicker` | WinRT 激活依赖元数据注册 | 需实测 |

## 建议

1. 继续用 `PublishReadyToRun`（已开），冷启动 0.5–0.9 s，AOT 的主要收益已拿到大半。
2. 想减体积再考虑 `PublishTrimmed`（实测可行），前提是先把 JSON 改成源生成，避免设置丢失。
3. AOT 等 WinUI 侧修好再用；届时先拿 Win2D 的最小样例验证，再动主工程。
