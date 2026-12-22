using STranslate.Core;
using STranslate.Plugin;

namespace STranslate.Tests;

public class ReadingAlignmentTests
{
    [Fact]
    public void RepeatedWordsUseTokenPosition()
    {
        var match = ReadingAlignment.Parse("""{"matched":true,"start":2,"end":2,"quote":"oil","meaning":"油"}""", "oil and oil");
        Assert.NotNull(match);
        Assert.Equal(8, match.Start);
        Assert.Equal(3, match.Length);
    }

    [Fact]
    public void ChinesePhraseKeepsExactSpan()
    {
        var match = ReadingAlignment.Parse("""{"matched":true,"start":2,"end":4,"quote":"残留油"}""", "减少残留油。");
        Assert.NotNull(match);
        Assert.Equal("残留油", match.Text);
        Assert.Equal(2, match.Start);
    }

    [Theory]
    [InlineData("{\"matched\":false}")]
    [InlineData("{\"matched\":true,\"start\":-1,\"end\":0,\"quote\":\"oil\"}")]
    [InlineData("{\"matched\":true,\"start\":0,\"end\":99,\"quote\":\"oil\"}")]
    [InlineData("{\"matched\":true,\"start\":0,\"end\":0,\"quote\":\"water\"}")]
    public void InvalidOrInventedMatchDoesNotHighlight(string json) => Assert.Null(ReadingAlignment.Parse(json, "oil"));

    [Fact]
    public void WhitespacePunctuationAndSupplementaryCharactersKeepOffsets()
    {
        var text = "🧪  residual\noil, oil";
        foreach (var token in ReadingAlignment.Tokenize(text))
            Assert.Equal(token.Text, text.Substring(token.Start, token.Length));
    }

    [Fact]
    public void RequestValidatesSelectionAndLimits()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => ReadingAlignment.BuildRequest("oil", "油", 3, 2));
        Assert.Throws<InvalidOperationException>(() => ReadingAlignment.BuildRequest(new string('x', 12001), "油", 0, 1));
        Assert.Contains("selectedStart", ReadingAlignment.BuildRequest("oil and oil", "油和油", 8, 3));
    }

    [Fact]
    public void LocalMatchHandlesCaseAndPunctuation()
    {
        var match = ReadingAlignment.TryFindLocalMatch("Read the Oil.", "read the oil, carefully", 9, 3);

        Assert.NotNull(match);
        Assert.Equal("oil", match.Text);
        Assert.Equal(9, match.Start);
    }

    [Fact]
    public void LocalMatchKeepsChinesePhraseSpan()
    {
        var match = ReadingAlignment.TryFindLocalMatch("残留油", "减少残留油。", 0, 3);

        Assert.NotNull(match);
        Assert.Equal("残留油", match.Text);
        Assert.Equal(2, match.Start);
    }

    [Fact]
    public void LocalMatchRejectsPartialTokenSelection()
    {
        Assert.Null(ReadingAlignment.TryFindLocalMatch("fixation", "fixation", 0, 4));
    }

    [Fact]
    public void LocalMatchRejectsAmbiguousRepeatedWord()
    {
        Assert.Null(ReadingAlignment.TryFindLocalMatch("oil and oil", "oil or oil", 0, 3));
    }

    [Fact]
    public void LocalMatchReturnsNullForDifferentLanguageTranslation()
    {
        Assert.Null(ReadingAlignment.TryFindLocalMatch("fixation", "执着", 0, 8));
    }

    [Fact]
    public void DictionaryMatchFindsUniqueMeaningInTranslation()
    {
        var match = ReadingAlignment.TryFindDictionaryMatch(
            "successful",
            "这次测试很成功。",
            0,
            10,
            ["成功的"]);

        Assert.NotNull(match);
        Assert.Equal("成功", match.Text);
        Assert.Equal(5, match.Start);
    }

    [Fact]
    public void DictionaryMatchRejectsAmbiguousMeaning()
    {
        Assert.Null(ReadingAlignment.TryFindDictionaryMatch(
            "release",
            "发布版本并释放资源。",
            0,
            7,
            ["发布", "释放"]));
    }

    [Fact]
    public void SingleTokenFallbackMapsAProperNounToOneTranslationRun()
    {
        var match = ReadingAlignment.TryFindSingleTokenTranslationMatch("DeepSeek", "深搜", 0, 8);

        Assert.NotNull(match);
        Assert.Equal("深搜", match.Text);
        Assert.Equal(0, match.Start);
    }

    [Fact]
    public void SingleTokenFallbackDoesNotGuessInsideLongSentences()
    {
        Assert.Null(ReadingAlignment.TryFindSingleTokenTranslationMatch("Use DeepSeek today", "今天使用深搜。", 4, 8));
    }

    [Fact]
    public async Task InflectedDictionaryWordHighlightsItsFullChineseTranslation()
    {
        var inflected = new DictionaryResult { ResultType = DictionaryResultType.Success, Text = "skipped" };
        inflected.DictMeans.Add(new DictMean { Means = ["跳( skip的过去式和过去分词 ); 跳绳; 悄悄溜走; 快速转移"] });
        var lemma = new DictionaryResult { ResultType = DictionaryResultType.Success, Text = "skip" };
        lemma.DictMeans.Add(new DictMean { Means = ["跳", "略过"] });
        lemma.PastTense.Add("skipped");
        var reverse = new DictionaryResult { ResultType = DictionaryResultType.Success, Text = "跳过" };
        reverse.DictMeans.Add(new DictMean { Means = ["skip", "jump"] });
        var queried = new List<string>();
        var match = await ReadingAlignment.FindDictionaryMatchAsync(
            "Resulting in the color being skipped", "导致颜色被跳过", 28, 7, inflected,
            (word, _) => { queried.Add(word); return Task.FromResult<DictionaryResult?>(word == "skip" ? lemma : word == "跳过" ? reverse : null); },
            CancellationToken.None);

        Assert.Contains("skip", queried);
        Assert.NotNull(match);
        Assert.Equal("跳过", match.Text);
    }

    [Fact]
    public async Task ChineseSelectionCanFindTheInflectedEnglishWord()
    {
        var chinese = new DictionaryResult { ResultType = DictionaryResultType.Success, Text = "跳过" };
        chinese.DictMeans.Add(new DictMean { Means = ["skip", "jump"] });
        var lemma = new DictionaryResult { ResultType = DictionaryResultType.Success, Text = "skip" };
        lemma.PastTense.Add("skipped");
        var match = await ReadingAlignment.FindDictionaryMatchAsync(
            "导致颜色被跳过", "Resulting in the color being skipped", 5, 2, chinese,
            (word, _) => Task.FromResult<DictionaryResult?>(word == "skip" ? lemma : null), CancellationToken.None);

        Assert.NotNull(match);
        Assert.Equal("skipped", match.Text);
    }

    [Fact]
    public void EnglishDictionaryMeaningDoesNotMatchInsideAnotherWord()
        => Assert.Null(ReadingAlignment.TryFindDictionaryMatch("油", "boiler", 0, 1, ["oil"]));
}
