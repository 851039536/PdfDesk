PdfDesk 1.1.0 —— Windows PDF 阅读器（免安装）

## 运行
双击 PdfDesk.exe 即可，不需要安装 .NET 或 Windows App SDK（运行时已自带）。

## 打开文件
- 把 PDF 拖到窗口里，或按 Ctrl+O，或在命令行 `PdfDesk.exe "文件路径"`
- 同一文件再次双击时，路径会转发给已打开的窗口（单实例）

## 可选：把 PdfDesk 加进 PDF 的「打开方式」（仅当前用户）
右键 `register-file-association.bat` → 以管理员身份运行；撤销见脚本内说明。

## 快捷键
| 按键 | 作用 |
|---|---|
| Ctrl+O | 打开文件 |
| Ctrl+F | 搜索（Enter 搜索/下一处，F3 上/下一处，Esc 关闭） |
| Ctrl+A | 全选当前文档（最多 100 页） |
| Ctrl+C | 复制选区 |
| Ctrl+滚轮 / Ctrl+0 / Ctrl+1 | 缩放 / 实际大小 |
| Ctrl+W | 关闭标签 |
| F5 | 重新加载（磁盘上的文件被修改时） |
| F11 | 全屏 |

## 数据位置
- 设置、最近文件、阅读位置：`%LOCALAPPDATA%\PdfDesk\settings.json`、`state.json`
- 运行日志（排障时提供）：`%LOCALAPPDATA%\PdfDesk\startup.log`、`crash.log`

## 已知限制
- 不支持注释编辑、表单填写、数字签名、打印
- 单次搜索最多 5000 条结果；Ctrl+A 最多选择 100 页
- 仅提供 x64 版本（暂无 arm64、Windows 10 以下系统）
