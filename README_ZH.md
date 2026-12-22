# STranslate++

[English](README.md) · [下载 Windows x64 版](https://github.com/eddilyxl/STranslatePlusPlus/releases) · [隐私说明](PRIVACY.md)

STranslate++ 是基于 [STranslate 2.0.10](https://github.com/STranslate/STranslate) 的社区改版。阅读时选中文本即可在小窗里看译文、查词，或切换朗读原文和译文。

| 经典 | 纸张 | 午夜 |
| --- | --- | --- |
| ![经典浅色快捷翻译](images/Classic-Light.png) | ![纸张浅色快捷翻译](images/Paper-Light.png) | ![午夜深色快捷翻译](images/Midnight-Dark.png) |

## 安装和使用

1. 在发布页下载以 **win-x64.zip** 结尾的附件，完整解压到可写目录，运行 `STranslate.exe`。已包含 .NET 10 桌面运行时。
2. 在设置中选择翻译服务。需要小窗时，打开「服务 → 快捷翻译」，在「热键」里配置划词快捷键，或启用双击复制（Ctrl+C+C）。
3. 选中文字后触发翻译。右键单击喇叭切换朗读原文或译文，点击小窗外部即可关闭。

「主界面标题栏按钮布局」支持拖动排序和隐藏快捷翻译、选词释义按钮。隐藏按钮会保留功能的开关状态。「选词释义与音标」可单独设置音标、词形和句子翻译服务。

便携版已内置 Azure Speech，使用时需填写自己的区域和密钥。语种及口音详见[朗读插件说明](extensions/AzureSpeech/README.md)。在线服务可能发送文字或截图并产生费用。下载包不含离线翻译模型。

## 升级与构建

升级前退出旧版，备份整个目录，将新版解压到其他目录。两个版本都关闭时，复制旧版的 `PortableConfig` 到新版目录。请勿分享此文件夹。回退时退出新版并启动备份中的旧版。

在 Windows x64 上安装 PowerShell 7 与 .NET 10 SDK，从干净的源码目录运行 `pwsh -File ./build-plus.ps1`。脚本执行主程序与朗读插件测试，并在 `publish/` 生成便携版、独立插件和 SHA-256 校验文件。可手动运行 Verify STranslate++ 工作流检查凭据泄露。

感谢 zggsong 和 [STranslate 贡献者](https://github.com/STranslate/STranslate/graphs/contributors)。本项目沿用 [MIT 许可](LICENSE)。改版相关问题请在[本仓库反馈](https://github.com/eddilyxl/STranslatePlusPlus/issues)。
