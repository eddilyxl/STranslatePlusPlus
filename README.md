# STranslate++

[简体中文](README_ZH.md) · [Windows x64 downloads](https://github.com/eddilyxl/STranslatePlusPlus/releases) · [Privacy](PRIVACY.md)

STranslate++ is a community edition of [STranslate 2.0.10](https://github.com/STranslate/STranslate). Translate selected text in a compact popup, look up individual words, and listen to the original or translated text without leaving your document.

| Classic | Paper | Midnight |
| --- | --- | --- |
| ![Quick Translation in Classic](images/Classic-Light.png) | ![Quick Translation in Paper](images/Paper-Light.png) | ![Quick Translation in Midnight](images/Midnight-Dark.png) |

## Get started

1. Download the **win-x64.zip** release asset. Extract the entire folder to a writable location and run `STranslate.exe`. The .NET 10 desktop runtime is included.
2. Select a translation service in Settings. Under Services, enable Quick Translation for the small popup. Configure your selection shortcut or enable double copy (Ctrl+C+C) in Hotkeys.
3. Select some text and trigger translation. Right-click the speaker to switch between the selection and its translation. Click outside to dismiss the popup.

Use the title bar layout editor to hide or reorder Quick Translation and the inline dictionary. Hiding an icon leaves its feature enabled if it was on. Dictionary settings control phonetics, inflections and the translation service for longer selections.

Azure Speech is bundled. Supply your own region and key to use it. See the [speech guide](extensions/AzureSpeech/README.md) for voice options. Online services may transmit text or screenshots and incur charges. The download contains no offline translation models.

## Upgrade and build

Exit the old copy, keep a backup, and extract the new version into a separate directory. With both copies closed, copy your existing `PortableConfig` into the new folder. Keep this folder private. To roll back, close the new version and start the backup.

On Windows x64 with PowerShell 7 and the .NET 10 SDK, run `pwsh -File ./build-plus.ps1` from a clean checkout. The script runs the application and speech tests, then writes the portable ZIP, plugin package and SHA-256 manifest to `publish/`. Run the Verify STranslate++ workflow for additional credential checks.

Based on the work of zggsong and the [STranslate contributors](https://github.com/STranslate/STranslate/graphs/contributors). Distributed under the [MIT license](LICENSE). Please [report issues with this edition here](https://github.com/eddilyxl/STranslatePlusPlus/issues).

