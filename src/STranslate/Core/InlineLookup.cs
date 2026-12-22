using STranslate.Plugin;

namespace STranslate.Core;

internal sealed record InlineLookupResult(DictionaryResult? Dictionary, TranslateResult? Translation);

internal static class InlineLookup
{
    internal static bool IsDictionaryCandidate(string text) =>
        text.Length <= 100 && text.IndexOfAny(['\r', '\n', '!', '?', '。', '！', '？']) < 0 &&
        !(text.Contains(' ') && text.EndsWith('.'));

    internal static Service? SelectTranslator(IEnumerable<Service> services, Service? origin, string? serviceId = null)
    {
        Service? first = null;
        foreach (var service in services)
        {
            if (!service.IsEnabled || service.Plugin is not ITranslatePlugin || OfflineFallback.IsOffline(service)) continue;
            if (!string.IsNullOrEmpty(serviceId))
            {
                if (service.ServiceID == serviceId) return service;
                continue;
            }
            if (service == origin) return service;
            if (service.Options?.ExecMode is null or ExecutionMode.Automatic) first ??= service;
        }
        return first;
    }

    internal static async Task<InlineLookupResult> QueryAsync(
        string text,
        Func<CancellationToken, Task<DictionaryResult?>> dictionary,
        Func<CancellationToken, Task<TranslateResult>> translate,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (IsDictionaryCandidate(text))
        {
            using var dictionaryTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            dictionaryTimeout.CancelAfter(TimeSpan.FromSeconds(3));
            try
            {
                var result = await dictionary(dictionaryTimeout.Token).WaitAsync(dictionaryTimeout.Token);
                cancellationToken.ThrowIfCancellationRequested();
                if (result?.ResultType == DictionaryResultType.Success) return new(result, null);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { }
        }

        cancellationToken.ThrowIfCancellationRequested();
        var translation = await translate(cancellationToken).WaitAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return new(null, translation);
    }
}
