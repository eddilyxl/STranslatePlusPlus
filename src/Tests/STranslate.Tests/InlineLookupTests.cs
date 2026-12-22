using System.Windows.Controls;
using STranslate.Core;
using STranslate.Plugin;

namespace STranslate.Tests;

public class InlineLookupTests
{
    [Theory]
    [InlineData("rest")]
    [InlineData("take care of")]
    public async Task RecordedEntriesUseDictionaryWithoutTranslation(string text)
    {
        var dictionary = new DictionaryResult { ResultType = DictionaryResultType.Success };
        var result = await InlineLookup.QueryAsync(text, _ => Task.FromResult<DictionaryResult?>(dictionary),
            _ => throw new InvalidOperationException("不应调用翻译"), CancellationToken.None);
        Assert.Same(dictionary, result.Dictionary);
        Assert.Null(result.Translation);
    }

    [Theory]
    [InlineData(DictionaryResultType.NoResult)]
    [InlineData(DictionaryResultType.Error)]
    public async Task MissingEntriesUseTranslation(DictionaryResultType type)
    {
        var translation = new TranslateResult { Text = "苹果和香蕉" };
        var result = await InlineLookup.QueryAsync("apple banana",
            _ => Task.FromResult<DictionaryResult?>(new() { ResultType = type }),
            _ => Task.FromResult(translation), CancellationToken.None);
        Assert.Null(result.Dictionary);
        Assert.Same(translation, result.Translation);
    }

    [Theory]
    [InlineData("The build was successful.")]
    [InlineData("这次编译成功了。")]
    [InlineData("This is a paragraph\nwith another line")]
    [InlineData("This is a selection which is much longer than the previous one hundred character limit and must still be translated normally")]
    public async Task SentencesAndLongSelectionsSkipDictionary(string text)
    {
        var translation = new TranslateResult { Text = "译文" };
        var result = await InlineLookup.QueryAsync(text,
            _ => throw new InvalidOperationException("句子不应查词"),
            _ => Task.FromResult(translation), CancellationToken.None);
        Assert.Same(translation, result.Translation);
    }

    [Fact]
    public async Task DictionaryTimeoutFallsBackWithAnUncancelledTranslationToken()
    {
        var result = await InlineLookup.QueryAsync("unrecorded phrase",
            async token => { await Task.Delay(Timeout.InfiniteTimeSpan, token); return null; },
            token => {
                Assert.False(token.IsCancellationRequested);
                return Task.FromResult(new TranslateResult { Text = "备用译文" });
            }, CancellationToken.None);
        Assert.Equal("备用译文", result.Translation!.Text);
    }

    [Fact]
    public async Task CancelledLookupDoesNotStartFallback()
    {
        using var cts = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => InlineLookup.QueryAsync("some words", _ => {
            cts.Cancel();
            return Task.FromResult<DictionaryResult?>(new() { ResultType = DictionaryResultType.NoResult });
        }, _ => throw new InvalidOperationException("取消后不应发起翻译"), cts.Token));
    }

    [Fact]
    public async Task LateTranslationCannotCompleteCancelledLookup()
    {
        using var cts = new CancellationTokenSource();
        var pending = new TaskCompletionSource<TranslateResult>();
        var task = InlineLookup.QueryAsync("A full sentence.", _ => throw new InvalidOperationException(), _ => pending.Task, cts.Token);
        cts.Cancel();
        pending.SetResult(new TranslateResult { Text = "旧译文" });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
    }

    [Fact]
    public void InputUsesAutomaticTranslatorAndResultUsesItsOwnService()
    {
        var pinned = Translator(ExecutionMode.Pinned);
        var disabled = Translator(ExecutionMode.Automatic);
        disabled.IsEnabled = false;
        var automatic = Translator(ExecutionMode.Automatic);
        var dictionary = new Service { Plugin = new TestDictionary(), Options = new() };
        var services = new[] { pinned, disabled, dictionary, automatic };
        Assert.Same(automatic, InlineLookup.SelectTranslator(services, null));
        Assert.Same(pinned, InlineLookup.SelectTranslator(services, pinned));
        Assert.Same(automatic, InlineLookup.SelectTranslator(services, disabled));
        Assert.Same(automatic, InlineLookup.SelectTranslator(services, dictionary));
        Assert.Null(InlineLookup.SelectTranslator([pinned, disabled, dictionary], null));
    }

    private static Service Translator(ExecutionMode mode) => new() { Plugin = new TestTranslator(), Options = new() { ExecMode = mode } };

    [Fact]
    public void ExplicitTranslatorOverridesOriginAndUnavailableServiceDoesNotSwitchProviders()
    {
        var selected = Translator(ExecutionMode.Pinned);
        typeof(Service).GetProperty(nameof(Service.ServiceID))!.SetValue(selected, "chosen");
        var origin = Translator(ExecutionMode.Automatic);
        var dictionary = new Service { Plugin = new TestDictionary() };
        typeof(Service).GetProperty(nameof(Service.ServiceID))!.SetValue(dictionary, "dictionary");
        var services = new[] { selected, origin, dictionary };
        Assert.Same(selected, InlineLookup.SelectTranslator(services, origin, "chosen"));
        selected.IsEnabled = false;
        Assert.Null(InlineLookup.SelectTranslator(services, origin, "chosen"));
        Assert.Null(InlineLookup.SelectTranslator(services, origin, "deleted"));
        Assert.Null(InlineLookup.SelectTranslator(services, origin, "dictionary"));
        Assert.Same(origin, InlineLookup.SelectTranslator(services, origin, ""));
    }

    private sealed class TestTranslator : TranslatePluginBase
    {
        public override Control GetSettingUI() => throw new NotSupportedException();
        public override string? GetSourceLanguage(LangEnum language) => language.ToString();
        public override string? GetTargetLanguage(LangEnum language) => language.ToString();
        public override void Init(IPluginContext context) { }
        public override Task TranslateAsync(TranslateRequest request, TranslateResult result, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public override void Dispose() { }
    }

    private sealed class TestDictionary : DictionaryPluginBase
    {
        public override Control GetSettingUI() => throw new NotSupportedException();
        public override void Init(IPluginContext context) { }
        public override Task TranslateAsync(string text, DictionaryResult result, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public override void Dispose() { }
    }
}
