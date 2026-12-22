# 中英离线翻译（实验版）

在 STranslate 插件页导入 `.spkg`，再在“文本翻译”中添加“离线翻译 · 中英”。
服务仅在请求时启动本机 CPU 子进程，通过标准输入输出传递文本，不启动 HTTP 服务。
若要求文本不出本机，须同时使用本地语言识别或手动指定语言，并停用在线翻译、查词、朗读等联网服务。
适合短句。每行最多 256 个分词单位，最多 10000 个字符。错误、术语及数字需要人工复核。

## 本机构建

先生成 `src/.artifacts/Release/STranslate.Plugin.dll`。使用 Windows x64、MSVC 2022、Ninja、CMake 3.31、.NET 10。
CT2 是 OpenNMT/CTranslate2 v4.9.3 源码目录，初始化 third_party 下的 spdlog、cpu_features、ruy 及 ruy 的 third_party/cpuinfo 子模块。SPM 是 google/sentencepiece v0.2.1 源码目录。
使用绝对路径运行 `./build-native.ps1 -CT2 $ct2 -SPM $spm -BuildDir $build`，编译工具路径含中文时可用 `STOFFLINE_VS` 指向 ASCII 路径的 VS 安装目录。
再运行 `./package.ps1 -CT2 $ct2 -SPM $spm -BuildDir $build -OutputFile $output -Direction both`。
可选 `en-zh` 或 `zh-en` 只打包一个方向。打包脚本校验模型 SHA-256，不执行远端代码。

## 来源

模型与词表来自 https://github.com/zhangrr/ios-translate/tree/7f65fa5bcb2b6416c0e98fcc551c25663701db41 的
`opus-mt-small320d-opus100-joint32k-ft-money-coffee-ct2-int8` 和 `opus-mt-tiny-zh-en-ct2-int8`。
使用相同的源、目标分词器，仅打包 source.spm。仅供本地评估，重新分发前请确认模型授权。
运行库许可见 licenses。图标沿用 STranslate 的 MTranServer 插件资源。
