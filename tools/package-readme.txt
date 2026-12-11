PdfDesk 1.2.0 —— Windows PDF 阅读器（免安装）

## 运行
双击 PdfDesk.exe 即可，不需要安装 .NET 或 Windows App SDK（运行时已自带）。

## 打开文件
- 把 PDF 拖到窗口里，或按 Ctrl+O，或在命令行 `PdfDesk.exe "文件路径"`
- 同一文件再次双击时，路径会转发给已打开的窗口（单实例）

## 可选：把 PdfDesk 加进 PDF 的「打开方式」（仅当前用户）
右键 `register-file-association.bat` → 以管理员身份运行；撤销见脚本内说明。

## 翻译与识别
- 选中文字按 Ctrl+Shift+T（或工具栏「翻译」）：右侧译文栏；没有选区时翻译本页
- Ctrl+Shift+B：双语对照（整页左原文右译文）
- Ctrl+Shift+O：识别当前页；Ctrl+Shift+R：识别全文（扫描件变为可搜索）
- 打开疑似扫描件时会弹出提示条，可直接「识别本页 / 识别全文」
- 翻译默认走 DeepSeek 官方端点，也可在「设置 → 翻译与识别」里改成自己的 OpenAI 兼容
  本机地址（Ollama / LM Studio），或下载离线中↔英模型完全不出网
- 首次云端翻译需要明确同意；API Key 用 Windows 账户加密保存
- 识别默认用内置 Tiny 模型；需要更准的小字/扫描件时，可在设置里下载 Medium 模型包
  （约 96 MB，也可从本地 zip 导入）

## 快捷键
| 按键 | 作用 |
|---|---|
| Ctrl+O | 打开文件 |
| Ctrl+F | 搜索（Enter 搜索/下一处，F3 上/下一处，Esc 关闭） |
| Ctrl+A | 全选当前文档（最多 100 页） |
| Ctrl+C | 复制选区 |
| Ctrl+滚轮 / Ctrl+0 / Ctrl+1 | 缩放 / 实际大小 |
| Ctrl+Shift+T | 翻译选中 / 本页 |
| Ctrl+Shift+B | 双语对照 |
| Ctrl+Shift+O | 识别当前页 |
| Ctrl+Shift+R | 识别全文（再按一次取消） |
| Ctrl+W | 关闭标签 |
| F5 | 重新加载（磁盘上的文件被修改时） |
| F11 | 全屏 |

## 数据位置
- 设置、最近文件、阅读位置：`%LOCALAPPDATA%\PdfDesk\settings.json`、`state.json`
- 识别缓存：`%LOCALAPPDATA%\PdfDesk\ocr\`（可随时删除，删后重新识别）
- 可选模型：`%LOCALAPPDATA%\PdfDesk\models\ocr\medium\`、`models\translate\`
- 运行日志（排障时提供）：`%LOCALAPPDATA%\PdfDesk\startup.log`、`crash.log`

## 已知限制
- 不支持注释编辑、表单填写、数字签名、打印
- 扫描页文字在右栏中复制/翻译/搜索；画布上尚不支持对 OCR 文字拖选
- 双栏排版的扫描件，OCR 阅读顺序可能把左右栏交错（翻译质量会受影响）
- 单次搜索最多 5000 条结果；Ctrl+A 最多选择 100 页
- 仅提供 x64 版本（暂无 arm64、Windows 10 以下系统）
