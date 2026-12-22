# Privacy / 隐私说明

## English

- **What gets sent.** Online providers receive the input needed for their service. This may include selected text, copied text, cropped screenshots for OCR, dictionary queries, speech input text, and language settings. Clipboard monitoring and automatic selection can trigger requests without a separate confirmation. Check which services and triggers you have enabled before working with confidential material.
- **Speech.** Azure Speech can contact the configured region while a translation is running. The connection warm-up sends no text or subscription key. Actual speech synthesis sends text and authentication information to Microsoft. Usage is subject to your provider's terms and billing.
- **Local data.** The portable app stores settings, service configuration and local history under `PortableConfig`. Azure Speech protects the key using Windows DPAPI. Moving the folder to another account or PC may require entering the key again. Treat configuration files, logs, backups and exports as sensitive.
- **Plugins and support.** Install plugins only from sources you trust. Plugins can access their inputs and third-party services. Review each provider's privacy policy. Remove credentials, account names and private text from screenshots and logs before posting an issue.

## 简体中文

- **联网请求**。在线服务会接收处理所需的数据，可能包括选中文字、剪贴板文本、用于识别的截图、查词内容、朗读文本和语言设置。启用剪贴板监听或自动划词后，可能无需再次确认就会发起请求。处理机密内容前请核对已启用的服务与触发方式。
- **语音合成**。翻译过程中，Azure Speech 可能提前连接所配置的区域。预连接不发送文本和订阅密钥。实际朗读时，插件会向微软发送文本及认证信息，使用和计费规则由服务商决定。
- **本地数据**。便携版将设置、服务配置和本地历史保存在 `PortableConfig`。Azure Speech 使用 Windows DPAPI 保护密钥，换电脑或账户后可能需要重新输入。请妥善保管配置、日志、备份和导出文件。
- **插件与反馈**。请只安装可信来源的插件。插件可以访问其接收的数据并调用第三方服务，请查阅相应服务的隐私政策。提交问题前，请将截图和日志中的凭据、账号及私人文本移除。

