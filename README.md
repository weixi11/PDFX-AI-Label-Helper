# AI 标注助手 v1.0.2

在 PDF-XChange Editor 中框选立管说明，按本机规则计算地上和地下长度，把复核后的结果填入选中的一条测量标注。与取字连续圈注可独立安装和更新。适用于 Windows x64，在 PDF-XChange Editor 11.0.1 和 .NET Framework 4.8 上验收。

## 安装

1. 从 [正式发布页](https://github.com/weixi11/PDFX-AI-Label-Helper/releases/latest) 下载 AIAnnotation-v1.0.2-x64.zip 和对应的 .sha256。可用 PowerShell 的 Get-FileHash 核对 SHA-256。
2. 保存所有 PDF 并正常退出编辑器。解压整个 ZIP，双击 Install.cmd，选择实际编辑器 PXCEditor.exe 或 PDFXEdit.exe。便携版通常位于 App 下的 PDF-XChange / PDF Editor 目录。安装目录需要可写。
3. 按平常的方式打开编辑器，点击顶部快速访问工具栏的「AI 标注助手」。安装包内含识别运行环境，无需另装 Python 或启动旧助手。
4. 首次使用可以选择「导入原助手设置和规则」，指定原来的 settings.json。导入会复制接口、密钥、模型、快捷键、楼层选项和 Markdown 规则，原文件保持不变。请先关闭使用相同快捷键的旧助手。

也可以在「设置」中配置支持图片的 Responses API 或 OpenCode Go，填写 API Key，获取模型列表后选择模型。引擎支持 HTTPX 的代理环境变量，包括 SOCKS5。

## 先核对规则

安装包只带示例。首次打开会在数据目录下生成 rules/example.md 和 rules/calculation.json，已有文件会保留。如果原先没有选规则或仍选用示例，插件优先使用本机 rules/project_rules.md，不覆盖手动选择的其他规则。没有项目规则时请先导入或在设置中选择文件。每次分析都会重新读取规则。请使用「设置 → 打开规则目录」按工程核对计算参数。

| 参数 | 含义 |
| --- | --- |
| high、low | 高位相对楼顶、低位相对楼底的偏移，单位为米 |
| underground、single | 地下固定长度、单端默认长度，单位为米 |
| smallLimit、small | 小管径上限和默认材质 |
| above、below | 其他地上、地下管段默认材质 |

如有本机专用的识别指令，可将完整系统提示词保存为 UTF-8 的 rules/recognition.txt。该文件会替换通用提示词，输出结构请参照 engine/llm_client.py。跨电脑迁移请自行安全复制本机规则，避免公开上传。

## 使用

- 点「框选识别」或按 Ctrl+Alt+Q，在 PDF 页面内拖出矩形。Esc 或右键取消。快捷键限编辑器或助手面板位于前台时使用，可在设置中更改，输入 None 可停用。
- 框选后自动打开独立预览浮窗。拖动图片移动，滚轮缩放，双击或点右上角关闭。关闭后可在面板点「查看选区」重开。画笔只标记预览，右键撤销一笔，不会改动 PDF 或发给识别接口的原图。更改参数后可「重新分析」，再次分析会重新请求接口并替换结果。
- 单层输入层高。多层在「设置 → 楼层表」中从 WPS 或 Excel 复制楼层、标高、层高三列，按 Ctrl+V 或点「粘贴整表」替换当前数据。也支持只复制楼层和层高两列。双击单元格编辑，可插入行或删除选中行，「还原」恢复打开设置时的数据。顶行空层高不参与计算。请按从高到低排列，勾选楼层表后从低层选到高层。手动总高可留空。显示类型、显示材质、默认 UPVC 和唯一标志会调整输出格式。唯一标志在末尾追加 1/。
- 核对原文、置信度、计算依据与待确认提示，必要时直接编辑结果。点击「复制」，或在原 PDF 中选中一条距离、周长或面积测量标注后点击「填入」。可用 Ctrl+Z 撤销、Ctrl+Y 重做，保存由用户决定。
- 填入只适用于有明确测量数值和支持单位的标注。切换文档、多选、只读、整体锁定、复杂富文本、多行备注或无法区分数值和标签时会拒绝。编辑器会按原有显示样式刷新外观，未启用图面文字的标注请在属性栏查看标签。
- AI 可能误读管径或端点，使用结果前请人工核对。本版没有设备批量取号和点数汇总。

## 数据和更新

便携版使用 Data/AIAnnotation，其他安装使用 %LOCALAPPDATA%/AIAnnotation，可通过 AIANNOTATION_DATA_DIR 指定隔离目录。settings.json 包含明文接口密钥，请限制访问。排错日志在 logs 下，分享前请检查是否包含项目数据。

进行分析时会把选区图片、规则、提示词、楼层及计算上下文发往所选服务商，请确认有权发送这些资料。插件与随附引擎通过标准输入输出交换 JSON，不启动本机监听服务。识别需要可用的模型接口，计算在本地执行。

「设置 → 关于与更新」读取 GitHub Releases。确认更新后下载完整包并核对 SHA-256，有未保存 PDF 时暂缓。正常退出后再替换文件，完成后重新启动。旧版备份位于编辑器目录 AIAnnotation-backups，替换失败时尝试恢复。备份仅包含 AIAnnotation.pvp、AIAnnotation.Core.dll 和 AIAnnotation 文件夹。卸载时退出编辑器后移走这三项即可，配置和其他插件独立保留。

## 开发和验证

使用 Windows PowerShell 5.1、.NET Framework 4.8、x64 Python 3.14 及本机合法安装的编辑器。将示例路径替换为含 PXCEditorCore.x64.dll 的目录。

```powershell
.\build.ps1 -EditorDirectory 'C:\PDF Editor' -Engine -Tests
.\package.ps1 -EditorDirectory 'C:\PDF Editor'
```

构建通过宿主类型库生成独立的 AIAnnotation.Interop.dll。测试使用本地模拟响应和合成 PDF。原生测试构建仅在隔离环境使用，详细步骤见 [验证记录](VALIDATION.md)。打包脚本会重新编译正式版并检查测试标记。依赖许可文件在安装包 AIAnnotation/Notices 下。
