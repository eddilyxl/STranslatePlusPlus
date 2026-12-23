# STranslate++ 2.0.10-plus.11

- Windows checks for selected text before showing the translation icon. Empty selections, whitespace and password fields are ignored. If an app does not expose its selection, use your translation shortcut.
- A slow selection check no longer blocks the next gesture. Earlier results are discarded.
- Short translations fit the text and speaker. Right-click the speaker in either translation popup to switch between the original and translation. Dictionary pronunciations stay independent.

Download **STranslatePlusPlus-2.0.10-plus.11-win-x64.zip** and extract the whole folder before running `STranslate.exe`. The Windows x64 package includes the .NET desktop runtime and Azure Speech 1.3.4. The separate Azure plugin is optional and requires your own credentials.

## 中文说明

- 在支持读取选区的应用里，仅选中有效文本才显示翻译图标。空选区、纯空白和密码框不触发。部分应用无法提供选区，可使用翻译快捷键。
- 连续划选时，新的选区无需等待上一次慢查询结束，过期结果会被忽略。
- 短译文小窗随内容收窄。右键单击划词译文或快捷翻译小窗的喇叭，切换朗读原文或译文。词典英美发音保持独立。

下载 **win-x64.zip** 并完整解压，运行 `STranslate.exe`。升级前请退出旧版、备份原目录，再把原来的 `PortableConfig` 复制到新版目录。请勿分享此文件夹。使用 `SHA256SUMS-2.0.10-plus.11.txt` 核对附件。

基于 [STranslate 2.0.10](https://github.com/STranslate/STranslate)，沿用 MIT 许可。便携包不含离线翻译模型。 [Privacy / 隐私说明](https://github.com/eddilyxl/STranslatePlusPlus/blob/main/PRIVACY.md)
