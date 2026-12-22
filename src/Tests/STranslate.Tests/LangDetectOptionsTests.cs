using STranslate.Core;
using STranslate.Helpers;
using STranslate.Plugin;

namespace STranslate.Tests;

public class LangDetectOptionsTests
{
    [Fact]
    public void LocalDetectionMatchesLegacyCharacterFilteringAndStrictThreshold()
    {
        var punctuation = new System.Text.RegularExpressions.Regex(
            "[1234567890!\"#$%&'()*+,-./:;<=>?@\\[\\]^_`{|}~，。、《》？；‘’：“”【】、{}|·！@#￥%……&*（）——+~\\\\]");
        var chars = new string(Enumerable.Range(0, 128).Select(n => (char)n).ToArray())
            + "，。、《》？；‘’：“”【】、·！￥……（）——中文한글é🙂";
        foreach (var input in chars.Select(c => $"abcd{c}文")
                     .Concat(["", "123！", "abcd文", "a\r\nb", "a\r!\nb", "a\r \nb", "a\nb", "a\tb", chars,
                         "这是一段用来测试翻译的普通文字。Water consumption（用水量）：今天减少了。Degradation products 是一个标题。",
                         "The weather is nice. It is warm outside. 你好。", "おはようございます", "안녕하세요", "Buongiorno"]))
        {
            var filtered = punctuation.Replace(input, "").Replace(Environment.NewLine, "").Replace(" ", "");
            var ratio = (double)filtered.Count(char.IsAsciiLetter) / filtered.Length;
            Assert.Equal(string.Concat(input.Where(char.IsAsciiLetter)), Utilities.ExtractEngString(input));
            foreach (var scale in new[] { 0, 0.5, 0.8, 1.0, ratio, Math.BitDecrement(ratio) })
            {
                var expected = ratio > scale
                    ? (LangEnum.English, LangEnum.ChineseSimplified)
                    : (LangEnum.ChineseSimplified, LangEnum.English);
                Assert.Equal(expected, Utilities.AutomaticLanguageRecognition(input, scale));
            }
        }
    }

    [Fact]
    public void Record_Carries_All_Configured_Values()
    {
        var options = new LangDetectOptions(
            LanguageDetectorType.Bing,
            0.65,
            LangEnum.Japanese,
            LangEnum.English,
            LangEnum.ChineseSimplified);

        Assert.Equal(LanguageDetectorType.Bing, options.Detector);
        Assert.Equal(0.65, options.LocalDetectorRate);
        Assert.Equal(LangEnum.Japanese, options.SourceLangIfAuto);
        Assert.Equal(LangEnum.English, options.FirstLanguage);
        Assert.Equal(LangEnum.ChineseSimplified, options.SecondLanguage);
    }

    [Theory]
    [InlineData(LangEnum.English, LangEnum.ChineseSimplified, LangEnum.English, LangEnum.ChineseSimplified)]
    [InlineData(LangEnum.ChineseSimplified, LangEnum.English, LangEnum.ChineseSimplified, LangEnum.English)]
    [InlineData(LangEnum.Japanese, LangEnum.Italian, LangEnum.Japanese, LangEnum.Italian)]
    [InlineData(LangEnum.French, LangEnum.German, LangEnum.Italian, LangEnum.German)]
    public void AutomaticTargetUsesConfiguredLanguagePair(
        LangEnum source, LangEnum first, LangEnum second, LangEnum expected)
    {
        var options = new LangDetectOptions(LanguageDetectorType.Local, 0.8, LangEnum.English, first, second);

        Assert.Equal(expected, LanguageDetector.GetTargetLanguage(source, LangEnum.Auto, options));
    }

    [Fact]
    public void ExplicitTargetIsPreservedForAnySourceLanguage()
    {
        var options = new LangDetectOptions(
            LanguageDetectorType.Local, 0.8, LangEnum.English, LangEnum.Italian, LangEnum.French);

        Assert.Equal(
            LangEnum.ChineseTraditional,
            LanguageDetector.GetTargetLanguage(LangEnum.Japanese, LangEnum.ChineseTraditional, options));
    }

    [Fact]
    public void Records_With_Same_Values_Are_Equal()
    {
        var a = new LangDetectOptions(LanguageDetectorType.Local, 0.8, LangEnum.English, LangEnum.ChineseSimplified, LangEnum.English);
        var b = new LangDetectOptions(LanguageDetectorType.Local, 0.8, LangEnum.English, LangEnum.ChineseSimplified, LangEnum.English);

        Assert.Equal(a, b);
        Assert.True(a == b);
    }
}
