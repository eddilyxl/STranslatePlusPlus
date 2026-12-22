using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows.Controls;

namespace STranslate.Plugin.Translate.Offline;

public sealed class Main : TranslatePluginBase
{
    private string _directory = "";
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Encoding Utf8 = new UTF8Encoding(false, true);
    public sealed class Settings { }

    public override void Init(IPluginContext context)
    {
        _directory = context.MetaData.PluginDirectory;
        context.LoadSettingStorage<Settings>();
    }

    public override void Dispose() { }

    public override Control GetSettingUI() => new Label
    {
        Content = "简体中文 ↔ 英语  ·  CPU / INT8\n适合日常短句，专业术语请复核。\n仅此服务离线，其他已启用的服务仍会联网。"
    };

    public override string? GetSourceLanguage(LangEnum langEnum) => langEnum switch
    {
        LangEnum.English => "en",
        LangEnum.ChineseSimplified => "zh",
        _ => null
    };

    public override string? GetTargetLanguage(LangEnum langEnum) => GetSourceLanguage(langEnum);

    public override async Task TranslateAsync(TranslateRequest request, TranslateResult result, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var source = GetSourceLanguage(request.SourceLang);
        var target = GetTargetLanguage(request.TargetLang);
        if (source == null || target == null || source == target)
        {
            result.Fail("仅支持简体中文与英语互译。");
            return;
        }
        var direction = $"{source}-{target}";
        var exe = Path.Combine(_directory, "STOffline.exe");
        if (!File.Exists(exe) || !File.Exists(Path.Combine(_directory, direction, "model.bin")))
        {
            result.Fail($"缺少离线引擎或 {direction} 模型。");
            return;
        }
        if (string.IsNullOrWhiteSpace(request.Text) || request.Text.Length > 10000)
        {
            result.Fail("离线翻译每次支持 1 至 10000 个字符。");
            return;
        }
        await Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(45));
            var token = timeout.Token;
            using var child = Process.Start(new ProcessStartInfo(exe, direction)
            {
                WorkingDirectory = _directory, CreateNoWindow = true, UseShellExecute = false,
                RedirectStandardInput = true, RedirectStandardOutput = true,
                StandardInputEncoding = Utf8, StandardOutputEncoding = Utf8
            }) ?? throw new InvalidOperationException("无法启动离线翻译引擎。");
            try
            {
                var output = child.StandardOutput.ReadToEndAsync(token);
                try
                {
                    await child.StandardInput.WriteLineAsync(request.Text.ReplaceLineEndings("\n").AsMemory(), token).ConfigureAwait(false);
                    child.StandardInput.Close();
                }
                catch (IOException) when (child.HasExited) { }
                await child.WaitForExitAsync(token).ConfigureAwait(false);
                var text = (await output.ConfigureAwait(false)).TrimEnd('\r', '\n');
                token.ThrowIfCancellationRequested();
                if (child.ExitCode == 4) result.Fail("单行超过 256 个分词单位，请按句分行后重试。");
                else if (child.ExitCode != 0 || string.IsNullOrWhiteSpace(text)) result.Fail("离线翻译未能完整生成，请缩短文本或检查模型。");
                else result.Success(text);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                result.Fail("离线翻译超时，请分段重试。");
            }
            finally
            {
                if (!child.HasExited) child.Kill();
            }
        }
        finally { Gate.Release(); }
    }
}
