# AI 标注助手 v1.0.3 规则

[规则目录](rules/) 是可选的配置快照，适用于 v1.0.3。仓库中的 v1.0.0 安装包没有包含这套规则，也不支持新版引擎的全部校验功能。

1. 在助手设置中打开规则目录，先备份已有文件。
2. 把本目录下 rules 中的文件复制到打开的目录，避免多套一层 rules。
3. 在设置中选择 rules/project_rules.md，保存后重新分析。使用前请核对 calculation.json 中的端点偏移、单端长度、管径阈值及材质是否适用。

project_rules.md 定义管线识别与分段规则，recognition.txt 定义模型输出格式，calculation.json 提供本地计算参数。example.md 是通用示例。

此目录不包含 API 密钥、楼层表、服务商设置、图纸或日志。修改本机文件不会自动同步到 GitHub。
