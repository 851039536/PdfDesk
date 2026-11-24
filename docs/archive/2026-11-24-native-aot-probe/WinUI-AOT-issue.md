# WinUI 3 on .NET 10: `PublishAot=true` fails in `MarkupCompilePass1` (XamlCompiler.exe exits 1, no diagnostics)

Investigation report prepared 2026-11-24. Written to be forwarded as-is (GitHub issue or support ticket).
A minimal six-file reproduction (csproj, manifest, App.xaml(.cs), MainWindow.xaml(.cs)) and the raw build logs are included in this folder.

---

## TL;DR

* `dotnet publish -p:PublishAot=true` cannot build a **stock, unpackaged WinUI 3 app** on this machine. The build
  stops inside `MarkupCompilePass1`: `XamlCompiler.exe` returns **exit code 1 and prints nothing**, so MSBuild only
  reports the generic `MSB3073`.
* The same project publishes successfully **without** `PublishAot`, and also with `PublishTrimmed=true`. The
  linker/ILC stage is never reached — the XAML compiler fails first.
* The failure reproduces in a **minimal WinUI 3 project** — 6 files, one `TextBlock`, no Win2D, no PDFium, no
  third-party packages, only `Microsoft.WindowsAppSDK 2.0.1`.
* We could not find any documented way to surface the compiler's own diagnostics, so we cannot tell whether this
  is an unsupported configuration, a missing property, or a toolchain regression.

## Environment

| Item | Value |
|---|---|
| OS | Windows 10 Pro 22H2, 10.0.19045 (x64) |
| .NET SDK | `11.0.100-rc.3.26522.148` (only usable SDK on the machine; see note below) |
| Target framework | `net10.0-windows10.0.19041.0` |
| `TargetPlatformMinVersion` | `10.0.17763.0` |
| Windows App SDK | `Microsoft.WindowsAppSDK 2.0.1` (resolves `Microsoft.WindowsAppSDK.WinUI 2.0.12`) |
| Packaging | unpackaged (`WindowsPackageType=None`), `WindowsAppSDKSelfContained=true` |
| Architecture | x64, `RuntimeIdentifier=win-x64` |
| Locale | zh-CN (MSBuild messages are localized; the command line is quoted verbatim below) |

Note: `dotnet --list-sdks` also shows `8.0.101`, `9.0.310` and `10.0.100-rc.1`, but the 10.0.100-rc.1 install is
broken on this machine (`The type initializer for 'Microsoft.DotNet.Cli.Parser' threw an exception ...
Microsoft.Extensions.Logging.Abstractions, Version=9.0.0.0`), so a clean SDK bisect was not possible.

## Steps to reproduce

Repro project: [`minimal-repro/MinimalRepro`](minimal-repro/MinimalRepro) — `MinimalRepro.csproj`, `app.manifest`,
`App.xaml(.cs)`, `MainWindow.xaml(.cs)`. Nothing else; the window shows one `TextBlock`.

```bat
cd minimal-repro\MinimalRepro

:: works
dotnet publish -c Release -r win-x64 -p:SelfContained=true -o out

:: fails
dotnet publish -c Release -r win-x64 -p:PublishAot=true -p:SelfContained=true -o out-aot
```

## Expected result

A Native AOT publish, as described for Windows App SDK 1.6+ ("Native AOT support — the .NET `PublishAot`
project property now supports native ahead-of-time compilation").

## Actual result

```
Microsoft.UI.Xaml.Markup.Compiler.interop.targets(594,9): error MSB3073:
命令"…\tools\net472\XamlCompiler.exe "obj\Release\net10.0-windows10.0.19041.0\win-x64\input.json"
"obj\Release\net10.0-windows10.0.19041.0\win-x64\output.json""已退出，代码为 1。
```

(translated: *the command `XamlCompiler.exe input.json output.json` exited with code 1*)

* `output.json` is **not** written, so the compiler gives no `MSBuildLogEntries`, no error code, no hint.
* No `Application Error` / `.NET Runtime` event is recorded in the Windows event log, i.e. the process exits
  rather than crashing.
* Re-running the exact command by hand (same working directory, same `input.json`) also returns 1 with empty
  stdout/stderr, so there is nothing to attach beyond the inputs.
* Exit happens **before** any ILC/`ilc.exe` invocation; the failure is not in the AOT compiler itself.

Full log: [`logs/aot-publish.log`](logs/aot-publish.log). Successful control run: [`logs/publish-normal.log`](logs/publish-normal.log).

## What we tested (all on the same minimal repro unless noted)

| # | Command line (in addition to `-c Release -r win-x64`) | Result |
|---|---|---|
| 1 | *(plain publish)* | ✅ succeeds |
| 2 | `-p:PublishTrimmed=true -p:PublishAot=false` | ✅ succeeds (only `IL2026`/`IL3050` from app code in the full app) |
| 3 | `-p:PublishAot=true -p:SelfContained=true` | ❌ `MSB3073`, `XamlCompiler.exe` exit 1 |
| 4 | #3 + `-p:PublishReadyToRun=false` | ❌ same |
| 5 | #3 + `-p:EnableBindingDiagnostics=false` | ❌ same (the flag really is removed from `input.json`, see below) |
| 6 | #3 + `-p:PublishTrimmed=false` | ❌ same |
| 7 | #3 + `-p:DebugType=none -p:DebugSymbols=false` | ❌ same |
| 8 | #3 + `Microsoft.Windows.CsWinRT 2.3.1` reference + `EnableUnsafeBlocks=true` (on the full PdfDesk app) | ❌ same |
| 9 | `dotnet build -t:MarkupCompilePass1` alone (no AOT) | ❌ `MSB3073` as well — this target is apparently only valid as part of a full build |

Observations from the generated `obj\...\input.json` (AOT run vs. working non-AOT run of the same project):

| Field | AOT run | non-AOT run |
|---|---|---|
| `CompileMode` | `RealBuildPass1` | `RealBuildPass2` (captured after a full build) |
| `FeatureControlFlags` | `…;UsingCSWinRT;EnableBindingDiagnostics` | `…;UsingCSWinRT` |
| `DisableXbfLineInfo` | `false` | `true` |
| `ReferenceAssemblies` | `[]` (0 entries) | 204 entries (pass 2) |

`EnableBindingDiagnostics` is injected by the WinUI targets themselves:

```xml
<!-- Microsoft.UI.Xaml.Markup.Compiler.interop.targets, line 96 -->
<EnableBindingDiagnostics Condition="'$(EnableBindingDiagnostics)' == '' and
    ('$(IsAotCompatible)' == 'true' or '$(PublishAot)' == 'true')">true</EnableBindingDiagnostics>
```

This is the **only** place in the whole `Microsoft.WindowsAppSDK.WinUI 2.0.12` package that looks at `PublishAot`
(no `IsAotCompatible` declarations exist in any `Microsoft.WindowsAppSDK.*` package). Forcing
`EnableBindingDiagnostics=false` removes the flag from `input.json` but does not change the failure, so it is
**not** the trigger — we report it only because it is currently the sole AOT-dependent code path in the targets.

## Questions

1. **Is `PublishAot` supported for C# WinUI 3 on Windows App SDK 2.0.x with .NET 10?** The 1.6 release notes describe
   the feature and list requirements (CsWinRT ≥ 2.1.1, `partial` classes, `EnableUnsafeBlocks`); we applied them and
   still fail. If 2.0 changed the recipe, what is the supported property set?
2. **How can `XamlCompiler.exe` diagnostics be surfaced?** `MSB3073` hides the reason completely. An environment
   variable, log switch, or a written `output.json` with `MSBuildLogEntries` in the failure path would make this
   debuggable.
3. Is `MarkupCompilePass1` known to misbehave when `PublishAot` implies a different reference-assembly set for
   `net10.0-windows…` (our `input.json` shows `ReferenceAssemblies: []` in the AOT path)? Is
   `CompileMode=RealBuildPass1` the expected input for that pass in a publish?
4. Is there an **official C# WinUI 3 sample that is published with `PublishAot=true`** that we can diff against? A
   known-good `.csproj` + `.binlog` would settle this in minutes.

## Impact

For a C# WinUI 3 desktop app this blocks the documented AOT path entirely; the fallback is
`PublishReadyToRun` (already used, cold start ≈ 0.5–0.9 s) or trimming (works, but requires replacing reflection
based `System.Text.Json` usage with source-generated contexts).

Secondary data point from the full app (not needed for the repro): with `PublishTrimmed=true` the only warnings are
`IL2026`/`IL3050` in `AppStateStore` (`JsonSerializer.Serialize/Deserialize<T>`), so the app-side AOT work is
well understood and small.

## Attachments in this folder

| Path | Content |
|---|---|
| `minimal-repro/MinimalRepro/` | 4-file WinUI 3 project that reproduces the failure |
| `logs/aot-publish.log` | raw output of the failing `PublishAot` publish |
| `logs/publish-normal.log` | raw output of the succeeding publish from the same project |
| `logs/aot-diagoff.log`, `logs/aot-notrim.log`, `logs/aot-noline.log`, `logs/aot-nodebug.log` | variants #5–#7 |
| `README.md` | Chinese write-up of the same investigation, including the full app's test matrix |
