# 归档：2026-11-24 程序图标

PdfDesk 之前没有自带图标（`Assets` 为空、csproj 无 `ApplicationIcon`），exe 一直是 .NET 默认图标。
这一批把图标补齐，并经过三轮调整定了最终形态：**透明背景 + 白纸 + 红色折角，无底板、无描边**。

## 内容

| 文件 | 说明 |
|---|---|
| `icon-preview-dark.png` / `icon-preview-light.png` / `icon-preview-white.png` | 最终方案从 ico 里回读的各尺寸实际渲染（三种背景） |
| `bare-detail.png` | 256 px 全图 + 16/20/24 px 8× 放大，检查小尺寸是否干净 |
| `variants-dark.png` / `variants-light.png` | 方案对比（`paper` / `fold` / `fold-bare` / `stack`） |
| `icon-window-check.png` | 发布版启动截图（整窗） |
| `icon-titlebar-check.png` | 标题栏左上角 3× 放大，确认 16 px 图标已生效 |

## 方案演进

| 轮次 | 方案 | 结论 |
|---|---|---|
| 1 | `paper`：白纸 + 折角 + 红书签 + 三行灰线 | 256 px 好看，但 16/20 px 的书签只剩一条红竖线，和折角挤在一起 |
| 2 | `fold`：白纸 + 大红折角 + 深色圆角底板 | 小尺寸辨识度最好的「带底板」版本 |
| 3 | `fold-bare`：同 `fold` 但**去掉底板**（**最终采用**） | 用户要透明背景；纸张因此扩到接近满格（横向 75%），否则透明后会显得又小又空 |
| — | `stack`：两页叠放 + 书签 | 缩小时叠页变成灰边，24 px 以下糊成一团，弃用 |

透明版本的取舍：**不加描边**（试过 1 px 半透明深色勾边，观感像贴纸，用户明确否掉）。
改用很淡的投影撑轮廓：

| 尺寸 | 投影 |
|---|---|
| ≥ 32 px | 偏移 2.5%、模糊 4%、透明度 90 |
| 24–31 px | 偏移 2.2%、模糊 2.8%、透明度 55 |
| < 24 px | **不画投影**——缩放后会退化成一圈灰边，正好是用户不要的「轮廓」 |

## 实现要点

- `tools/make-icon.py` 按 16/20/24/32/40/48/64/96/128/256 逐尺寸绘制（8× 超采样再 LANCZOS 缩），
  再打包成多分辨率 ico；`--compare <dir>` 可重出候选对比图；默认变体 `fold-bare`。
- 透明模式下正文灰线按纸张尺寸的比例计算（纸变大线也跟着长）；< 24 px 不画灰线。
- 坑：抠折角时若裁剪多边形刚好落在纸张右边线上，会残留 1 px 纸色竖线（256 px 下明显），
  裁剪顶点要向外多给 2 px、并配合矩形补刀。
- 接线：csproj `ApplicationIcon` 管 exe 资源；`MainWindow.ApplyWindowIcon()` 用 `AppWindow.SetIcon`
  管标题栏/任务栏；ico 还会 `CopyToOutputDirectory` 复制到输出目录。

## 验证

- `pefile` 读发布版 exe：`RT_GROUP_ICON = 32512`、`RT_ICON = 10`；`Assets/AppIcon.ico` 与仓库内 sha1 一致。
- 四角 alpha 检查：16/20/24/32 px 四角 alpha 均为 0（真透明，没有被纸或投影占满）。
- 发布版启动后截图：标题栏左上角已是透明版图标，`startup.log` 无 `SetIcon failed` / `App icon missing`。
- 旧图标残留属于 Windows 图标缓存：`ie4uinit.exe -show`；任务栏固定项需重新固定，
  「打开方式」里的图标要重跑 `tools/register-file-association.ps1`。
