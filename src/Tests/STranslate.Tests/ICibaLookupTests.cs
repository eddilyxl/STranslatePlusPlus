using STranslate.Plugin;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using ICibaPlugin = STranslate.Plugin.Translate.ICibaBuiltIn.Main;

namespace STranslate.Tests;

public class ICibaLookupTests
{
    private static void ResetBuildId()
    {
        typeof(ICibaPlugin).GetField("_buildId", BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, null);
    }

    private const string Entry = """
        {"pageProps":{"initialReduxState":{"word":{"wordInfo":{"baesInfo":{
          "word_name":"set","symbols":[{"ph_am":"set","parts":[{"part":"v.","means":["\u8bbe\u7f6e"]}]}]
        }}}}}}
        """;

    private static byte[] WordPage(string? buildId = null)
    {
        var build = buildId == null ? "" : $""","buildId":"{buildId}","page":"/word" """;
        return Encoding.UTF8.GetBytes(
            "<script id=\"__NEXT_DATA__\" type=\"application/json\">" +
            "{\"props\":" + Entry + build + "}</script>");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LookupRequestsGzipAndReadsTheDictionaryEntry(bool compressResponse)
    {
        ResetBuildId();
        var requests = 0;
        var payload = WordPage();
        if (compressResponse)
        {
            using var output = new MemoryStream();
            using (var gzip = new GZipStream(output, CompressionMode.Compress, leaveOpen: true))
                gzip.Write(payload);
            payload = output.ToArray();
        }

        var http = TestProxy.Create<IHttpService>((method, args) =>
        {
            Assert.Equal(nameof(IHttpService.GetAsBytesAsync), method.Name);
            requests++;
            Assert.Equal("https://www.iciba.com/word", args[0]);
            var options = Assert.IsType<Options>(args[1]);
            Assert.Equal("gzip", options.Headers!["Accept-Encoding"]);
            if (options.QueryParams == null)
                return Task.FromResult(Array.Empty<byte>());
            Assert.Equal("set", options.QueryParams["w"]);
            return Task.FromResult(payload);
        });
        var context = TestProxy.Create<IPluginContext>((method, _) => method.Name switch
        {
            "get_HttpService" => http,
            nameof(IPluginContext.LoadSettingStorage) => Activator.CreateInstance(method.ReturnType),
            _ => throw new NotSupportedException(method.Name)
        });
        using var plugin = new ICibaPlugin();
        plugin.Init(context);
        var result = new DictionaryResult();

        await plugin.TranslateAsync("Set", result);

        Assert.Equal(DictionaryResultType.Success, result.ResultType);
        Assert.Equal("set", result.Text);
        Assert.Equal("set", Assert.Single(result.Symbols).Phonetic);
        Assert.Equal("\u8bbe\u7f6e", Assert.Single(Assert.Single(result.DictMeans).Means));
        result.Symbols.Clear();
        var repeat = new DictionaryResult();
        await plugin.TranslateAsync(" set ", repeat);
        Assert.Single(repeat.Symbols);
        Assert.Equal(1, requests);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            plugin.TranslateAsync("set", new DictionaryResult(), new CancellationToken(true)));
    }

    [Fact]
    public async Task LookupUsesPageDataAfterDiscoveryAndRecoversFromAnExpiredBuild()
    {
        ResetBuildId();
        const string pageUrl = "https://www.iciba.com/word";
        const string dataUrl = "https://www.iciba.com/_next/data/test-build/word.json";
        var requestedUrls = new List<string>();
        var http = TestProxy.Create<IHttpService>((_, args) =>
        {
            var url = Assert.IsType<string>(args[0]);
            requestedUrls.Add(url);
            return requestedUrls.Count switch
            {
                1 => Task.FromResult(WordPage("test-build")),
                2 when url == dataUrl => Task.FromResult(Encoding.UTF8.GetBytes(Entry)),
                3 when url == dataUrl => Task.FromException<byte[]>(
                    new HttpRequestException("Build not found", null, HttpStatusCode.NotFound)),
                _ => Task.FromResult(WordPage())
            };
        });
        var context = TestProxy.Create<IPluginContext>((method, _) => method.Name switch
        {
            "get_HttpService" => http,
            nameof(IPluginContext.LoadSettingStorage) => Activator.CreateInstance(method.ReturnType),
            _ => throw new NotSupportedException(method.Name)
        });
        for (var i = 0; i < 3; i++)
        {
            using var plugin = new ICibaPlugin();
            plugin.Init(context);
            var result = new DictionaryResult();
            await plugin.TranslateAsync("set", result);
            Assert.Equal(DictionaryResultType.Success, result.ResultType);
        }

        Assert.Equal(new[] { pageUrl, dataUrl, dataUrl, pageUrl }, requestedUrls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LookupFallsBackToTheWordPageWhenPageDataIsUnavailable(bool timeout)
    {
        ResetBuildId();
        var requestedUrls = new List<string>();
        var http = TestProxy.Create<IHttpService>((_, args) =>
        {
            var url = Assert.IsType<string>(args[0]);
            requestedUrls.Add(url);
            return requestedUrls.Count switch
            {
                1 => Task.FromResult(WordPage("test-build")),
                2 when timeout => Task.FromException<byte[]>(new TimeoutException("Page data timeout")),
                2 => Task.FromResult(Encoding.UTF8.GetBytes(Entry.Replace("\"ph_am\":\"set\",", "").Replace("\\u8bbe\\u7f6e", " "))),
                4 => Task.FromResult(Encoding.UTF8.GetBytes(Entry)),
                5 => Task.FromResult(Encoding.UTF8.GetBytes(Entry)),
                _ => Task.FromResult(WordPage())
            };
        });
        var context = TestProxy.Create<IPluginContext>((method, _) => method.Name switch
        {
            "get_HttpService" => http,
            nameof(IPluginContext.LoadSettingStorage) => Activator.CreateInstance(method.ReturnType),
            _ => throw new NotSupportedException(method.Name)
        });
        for (var i = 0; i < 3; i++)
        {
            using var plugin = new ICibaPlugin();
            plugin.Init(context);
            var result = new DictionaryResult();
            await plugin.TranslateAsync("set", result);
            Assert.Equal(DictionaryResultType.Success, result.ResultType);
        }

        const string page = "https://www.iciba.com/word";
        const string data = "https://www.iciba.com/_next/data/test-build/word.json";
        Assert.Equal(new[] { page, data, page, timeout ? page : data }, requestedUrls);
    }

    public class TestProxy : DispatchProxy
    {
        private Func<MethodInfo, object?[], object?> _invoke = null!;

        public static T Create<T>(Func<MethodInfo, object?[], object?> invoke) where T : class
        {
            var proxy = DispatchProxy.Create<T, TestProxy>();
            ((TestProxy)(object)proxy)._invoke = invoke;
            return proxy;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            _invoke(targetMethod!, args ?? []);
    }
}
