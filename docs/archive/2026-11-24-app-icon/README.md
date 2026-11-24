# 归档：2026-11-24 程序图标

PdfDesk 之前没有自带图标（`Assets` 为空、csproj 无 `ApplicationIcon`），exe 一直是 .NET 默认图标。
这一批把图标补齐，并在第二轮里把设计方案从「纸张 + 书签」换成「折角纸」——小尺寸辨识度明显更好。

## 内容

| 文件 | 说明 |
|---|---|
| `variants-dark.png` / `variants-light.png` | 三个候选方案（paper / fold / stack）在 256→16 px 的对比 |
| `icon-preview-dark.png` / `icon-preview-light.png` | 最终方案（fold）从 ico 里回读的各尺寸实际渲染 |
| `corner-zoom.png` | 256 px 右上角 4× 放大，用于检查折角与描边 |
| `icon-window-check.png` | 发布版启动截图（整窗） |
| `icon-titlebar-check.png` | 标题栏左上角 3× 放大，确认 16 px 图标已生效 |

## 方案取舍

| 方案 | 结果 |
|---|---|
| `paper`：白纸 + 折角 + 红书签 + 三行灰线 | 256 px 好看，但 16/20 px 的书签只剩一条红竖线，和折角挤在一起 |
| `fold`：白纸 + 大红折角 + 两行灰线（**采用**） | 折角本身就是色块，16 px 仍能一眼看出「白纸 + 红角」，和背景板对比最强 |
| `stack`：两页叠放 + 书签 | 300% 缩小时叠页变成灰边，24 px 以下糊成一团，弃用 |

## 实现要点

- `tools/make-icon.py` 按 16/20/24/32/40/48/64/96/128/256 逐尺寸绘制（8× 超采样再 LANCZOS 缩），
  再打包成多分辨率 ico；`--compare <dir>` 可重出候选对比图。
- < 28 px 使用「贴边」版式（背景板满幅、纸张外扩、去掉正文灰线），否则 16 px 会糊成白团。
- 坑：抠折角时若裁剪多边形刚好落在纸张右边线上，会残留 1 px 纸色竖线（256 px 下明显），
  裁剪顶点要向外多给 2 px、并配合矩形补刀。
- 接线：csproj `ApplicationIcon` 管 exe 资源；`MainWindow.ApplyWindowIcon()` 用 `AppWindow.SetIcon`
  管标题栏/任务栏；ico 还会 `CopyToOutputDirectory` 复制到输出目录。

## 验证

- `pefile` 读发布版 exe：`RT_GROUP_ICON = 32512`、`RT_ICON = 10`；`Assets/AppIcon.ico` 与仓库内 sha1 一致。
- 发布版启动后截图：标题栏左上角已是新图标，`startup.log` 无 `SetIcon failed` / `App icon missing`。
- 旧图标残留属于 Windows 图标缓存：`ie4uinit.exe -show`；任务栏固定项需重新固定，
  「打开方式」里的图标要重跑 `tools/register-file-association.ps1`。
