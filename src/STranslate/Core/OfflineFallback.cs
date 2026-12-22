using STranslate.Plugin;
using System.Diagnostics.CodeAnalysis;
using System.Net.NetworkInformation;

namespace STranslate.Core;

internal static class OfflineFallback
{
    internal const string PluginId = "0d1b266a966b48c496fb18e3190de55c";

    internal static bool IsOffline(Service service) => service.MetaData?.PluginID == PluginId;

    internal static ITranslatePlugin? Primary(Service? service) =>
        service != null && !IsOffline(service) ? service.Plugin as ITranslatePlugin : null;

    internal static Service? Find(IEnumerable<Service> services) =>
        services.FirstOrDefault(s => s.IsEnabled && s.Options?.ExecMode == ExecutionMode.Automatic &&
            IsOffline(s) && s.Plugin is ITranslatePlugin);

    internal static bool Disconnected(Service? backup)
    {
        if (backup == null) return false;
        try { return !NetworkInterface.GetIsNetworkAvailable(); }
        catch (NetworkInformationException) { return false; }
    }

    internal static bool Usable([NotNullWhen(true)] TranslateResult? result) =>
        result is { IsSuccess: true } && !string.IsNullOrWhiteSpace(result.Text);

    internal static bool Supports(Service? backup, LangEnum source, LangEnum target) =>
        backup is { IsEnabled: true, Options.ExecMode: ExecutionMode.Automatic } &&
        (source, target) is (LangEnum.English, LangEnum.ChineseSimplified) or (LangEnum.ChineseSimplified, LangEnum.English) &&
        backup.Plugin is ITranslatePlugin plugin && plugin.GetSourceLanguage(source) != null && plugin.GetTargetLanguage(target) != null;

    internal static Task<TranslateResult> TranslateAsync(ITranslatePlugin? primary, Service? backup,
        TranslateRequest request, bool disconnected, CancellationToken token) =>
        RouteAsync(primary == null ? null : primary.TranslateAsync, primary == backup?.Plugin ? null : backup,
            request, disconnected, token);

    internal static async Task<TranslateResult> RouteAsync(
        Func<TranslateRequest, TranslateResult, CancellationToken, Task>? primary, Service? backup,
        TranslateRequest request, bool disconnected, CancellationToken token, TimeSpan? onlineBudget = null)
    {
        token.ThrowIfCancellationRequested();
        var result = new TranslateResult();
        var canUseBackup = Supports(backup, request.SourceLang, request.TargetLang);
        if (primary != null && !(disconnected && canUseBackup))
        {
            try
            {
                // 仅限有可用备用的浮窗请求，给本地推理留出时间。用户取消仍中断整次翻译。
                using var online = canUseBackup && onlineBudget.HasValue
                    ? CancellationTokenSource.CreateLinkedTokenSource(token) : null;
                if (online != null) online.CancelAfter(onlineBudget!.Value);
                var primaryToken = online?.Token ?? token;
                var task = primary(request, result, primaryToken);
                await (online == null ? task : task.WaitAsync(primaryToken)).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                if (!canUseBackup || Usable(result)) return result;
            }
            catch (Exception ex) when (canUseBackup && !token.IsCancellationRequested &&
                ex is not (OutOfMemoryException or AccessViolationException)) { }
        }

        token.ThrowIfCancellationRequested();
        if (canUseBackup && backup is { IsEnabled: true, Options.ExecMode: ExecutionMode.Automatic, Plugin: ITranslatePlugin local })
        {
            result = new TranslateResult();
            await local.TranslateAsync(request, result, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
        }
        else if (primary == null || canUseBackup) result.Fail(string.Empty);
        return result;
    }
}
