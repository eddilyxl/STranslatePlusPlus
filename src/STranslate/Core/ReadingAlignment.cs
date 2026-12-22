using System.Text.Json;
using System.Text.RegularExpressions;
using STranslate.Plugin;

namespace STranslate.Core;

public static class ReadingAlignment
{
    public record Token(int Id, int Start, int Length, string Text);
    public record Match(int Start, int Length, string Text, string Meaning);

    public static async Task<Match?> FindDictionaryMatchAsync(string source, string target, int selectionStart, int selectionLength,
        DictionaryResult dictionary, Func<string, CancellationToken, Task<DictionaryResult?>> query, CancellationToken ct)
    {
        var meanings = dictionary.DictMeans.SelectMany(m => m.Means).ToList();
        var sourceForms = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { dictionary.Text };
        var baseForms = meanings.SelectMany(m => Regex.Matches(m,
                @"([A-Za-z]+(?:['’-][A-Za-z]+)*)\s*的(?:过去式|过去分词|现在分词|复数|第三人称|比较级|最高级)"))
            .Select(m => m.Groups[1].Value)
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToList();
        foreach (var baseForm in baseForms)
        {
            ct.ThrowIfCancellationRequested();
            var lemma = await query(baseForm, ct);
            if (lemma?.ResultType != DictionaryResultType.Success) continue;
            var forms = lemma.PastTense.Concat(lemma.PastParticiple).Concat(lemma.PresentParticiple)
                .Concat(lemma.Plurals).Concat(lemma.ThirdPersonSingular).Concat(lemma.Comparative).Concat(lemma.Superlative);
            if (forms.Contains(dictionary.Text, StringComparer.OrdinalIgnoreCase))
            {
                meanings.AddRange(lemma.DictMeans.SelectMany(m => m.Means));
                sourceForms.Add(baseForm);
            }
        }
        var match = TryFindDictionaryMatch(source, target, selectionStart, selectionLength, meanings);
        if (match == null && dictionary.Text.Any(IsChinese))
        {
            foreach (var meaning in meanings.SelectMany(SplitMeaning).Where(m => Regex.IsMatch(m, "^[A-Za-z]+$")).Distinct().Take(2).ToList())
            {
                var lemma = await query(meaning, ct);
                if (lemma?.ResultType != DictionaryResultType.Success) continue;
                meanings.AddRange(lemma.PastTense.Concat(lemma.PastParticiple).Concat(lemma.PresentParticiple)
                    .Concat(lemma.Plurals).Concat(lemma.ThirdPersonSingular).Concat(lemma.Comparative).Concat(lemma.Superlative));
            }
            match = TryFindDictionaryMatch(source, target, selectionStart, selectionLength, meanings);
        }
        // 基础释义有时只给出一个汉字，用同一词典反查相邻双字词，避免只标中半个词。
        if (match is { Length: 1 } && IsChinese(match.Text[0]))
        {
            var verified = new List<Match>();
            foreach (var start in new[] { match.Start, match.Start - 1 })
            {
                if (start < 0 || start + 2 > target.Length) continue;
                var phrase = target.Substring(start, 2);
                if (!phrase.All(IsChinese)) continue;
                var reverse = await query(phrase, ct);
                if (reverse?.ResultType == DictionaryResultType.Success &&
                    reverse.DictMeans.SelectMany(m => m.Means).SelectMany(SplitMeaning).Any(sourceForms.Contains))
                    verified.Add(new(start, 2, phrase, ""));
            }
            if (verified.Count == 1) match = verified[0];
        }
        return match;
    }

    private static bool IsChinese(char c) => c is >= '\u3400' and <= '\u9fff';

    /// <summary>
    /// 不调用模型，在译文中查找无歧义的同词或同短语。
    /// </summary>
    public static Match? TryFindLocalMatch(string source, string target, int selectionStart, int selectionLength)
    {
        if (string.IsNullOrWhiteSpace(source) || string.IsNullOrWhiteSpace(target) ||
            selectionStart < 0 || selectionLength <= 0 || selectionStart + selectionLength > source.Length)
            return null;

        var selectionEnd = selectionStart + selectionLength;
        var sourceTokens = Tokenize(source).Where(IsWordLike).ToList();
        var targetTokens = Tokenize(target).Where(IsWordLike).ToList();
        var selected = sourceTokens.Where(t => t.Start < selectionEnd && t.Start + t.Length > selectionStart).ToList();
        if (selected.Count == 0 || targetTokens.Count < selected.Count)
            return null;

        // Do not turn a partial-token selection into a full-word highlight.
        var trimmedStart = selectionStart;
        while (trimmedStart < selectionEnd && char.IsWhiteSpace(source[trimmedStart])) trimmedStart++;
        var trimmedEnd = selectionEnd;
        while (trimmedEnd > trimmedStart && char.IsWhiteSpace(source[trimmedEnd - 1])) trimmedEnd--;
        if (trimmedStart > selected[0].Start || trimmedEnd < selected[^1].Start + selected[^1].Length)
            return null;

        var wanted = selected.Select(t => NormalizeToken(t.Text)).ToArray();
        var candidates = new List<(Token First, Token Last, int Score)>();
        for (var i = 0; i <= targetTokens.Count - wanted.Length; i++)
        {
            var matches = true;
            for (var j = 0; j < wanted.Length; j++)
            {
                if (!string.Equals(wanted[j], NormalizeToken(targetTokens[i + j].Text), StringComparison.Ordinal))
                {
                    matches = false;
                    break;
                }
            }

            if (matches)
            {
                var score = ContextScore(sourceTokens, selected, targetTokens, i);
                candidates.Add((targetTokens[i], targetTokens[i + wanted.Length - 1], score));
            }
        }

        if (candidates.Count == 0) return null;
        var bestScore = candidates.Max(c => c.Score);
        var best = candidates.Where(c => c.Score == bestScore).ToList();
        if (best.Count != 1) return null;

        var candidate = best[0];
        var text = target.Substring(candidate.First.Start,
            candidate.Last.Start + candidate.Last.Length - candidate.First.Start);
        return new(candidate.First.Start, text.Length, text, "");
    }

    /// <summary>
    /// 对单个完整源词和单个译文短语提供保守的一对一兜底，适用于专有名词译法。
    /// </summary>
    public static Match? TryFindSingleTokenTranslationMatch(string source, string target, int selectionStart, int selectionLength)
    {
        if (string.IsNullOrWhiteSpace(source) || string.IsNullOrWhiteSpace(target) ||
            selectionStart < 0 || selectionLength <= 0 || selectionStart + selectionLength > source.Length)
            return null;

        var sourceTokens = Tokenize(source).Where(IsWordLike).ToList();
        var selected = sourceTokens.Where(t => t.Start < selectionStart + selectionLength && t.Start + t.Length > selectionStart).ToList();
        if (sourceTokens.Count != 1 || selected.Count != 1 || selected[0].Start != selectionStart || selected[0].Length != selectionLength)
            return null;

        var targetRuns = Regex.Matches(target, @"[\p{IsCJKUnifiedIdeographs}]+|[\p{L}\p{N}]+(?:['’-][\p{L}\p{N}]+)*")
            .Cast<System.Text.RegularExpressions.Match>()
            .ToList();
        if (targetRuns.Count != 1) return null;
        var run = targetRuns[0];
        return new(run.Index, run.Length, run.Value, "");
    }

    /// <summary>
    /// 使用词典释义在译文中查找无歧义的对应短语，不依赖模型。
    /// </summary>
    public static Match? TryFindDictionaryMatch(
        string source,
        string target,
        int selectionStart,
        int selectionLength,
        IEnumerable<string> meanings)
    {
        if (string.IsNullOrWhiteSpace(source) || string.IsNullOrWhiteSpace(target) ||
            selectionStart < 0 || selectionLength <= 0 || selectionStart + selectionLength > source.Length)
            return null;

        var candidates = meanings
            .SelectMany(SplitMeaning)
            .SelectMany(MeaningVariants)
            .Select(NormalizePhrase)
            .Where(x => x.Length > 0 && x.Any(char.IsLetterOrDigit))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(x => x.Length)
            .ToList();
        if (candidates.Count == 0) return null;

        var matches = new List<(int Start, int Length, string Text)>();
        foreach (var candidate in candidates)
        {
            var offset = 0;
            while (offset < target.Length)
            {
                var index = target.IndexOf(candidate, offset, StringComparison.OrdinalIgnoreCase);
                if (index < 0) break;
                var end = index + candidate.Length;
                if (!(char.IsAsciiLetter(candidate[0]) && index > 0 && char.IsAsciiLetterOrDigit(target[index - 1])) &&
                    !(char.IsAsciiLetter(candidate[^1]) && end < target.Length && char.IsAsciiLetterOrDigit(target[end])))
                    matches.Add((index, candidate.Length, target.Substring(index, candidate.Length)));
                offset = index + candidate.Length;
            }
        }

        var distinct = matches
            .DistinctBy(x => (x.Start, x.Length))
            .ToList();
        var maximal = distinct.Where(x => !distinct.Any(other => other.Length > x.Length &&
            other.Start <= x.Start && other.Start + other.Length >= x.Start + x.Length)).ToList();
        return maximal.Count == 1
            ? new(maximal[0].Start, maximal[0].Length, maximal[0].Text, "")
            : null;
    }

    private static IEnumerable<string> SplitMeaning(string meaning)
    {
        if (string.IsNullOrWhiteSpace(meaning)) yield break;
        foreach (var part in Regex.Split(meaning, @"[;,，；、/]|\s{2,}"))
        {
            var value = part.Trim(' ', '\t', '\r', '\n', '(', ')', '（', '）', '[', ']');
            if (!string.IsNullOrWhiteSpace(value)) yield return value;
        }
    }

    private static string NormalizePhrase(string text) => Regex.Replace(text, @"\s+", " ").Trim();

    private static IEnumerable<string> MeaningVariants(string meaning)
    {
        var normalized = NormalizePhrase(meaning);
        if (normalized.Length == 0) yield break;
        yield return normalized;
        if (normalized.EndsWith('的') && normalized.Length > 1)
            yield return normalized[..^1];
    }

    public static List<Token> Tokenize(string text) => Regex.Matches(text,
        @"[\p{IsCJKUnifiedIdeographs}]|[\p{L}\p{N}]+(?:['’-][\p{L}\p{N}]+)*|[^\s]")
        .Select((m, i) => new Token(i, m.Index, m.Length, m.Value)).ToList();

    private static bool IsWordLike(Token token) => token.Text.Any(char.IsLetterOrDigit) ||
        token.Text.Any(c => c is >= '\u3400' and <= '\u9fff');

    private static string NormalizeToken(string text) => text.Replace('’', '\'').ToUpperInvariant();

    private static int ContextScore(List<Token> source, List<Token> selected, List<Token> target, int candidateStart)
    {
        var selectedStart = source.IndexOf(selected[0]);
        var selectedEnd = selectedStart + selected.Count;
        var score = 0;
        for (var distance = 1; distance <= 4; distance++)
        {
            if (selectedStart - distance >= 0 && candidateStart - distance >= 0)
            {
                if (NormalizeToken(source[selectedStart - distance].Text) == NormalizeToken(target[candidateStart - distance].Text)) score++;
                else break;
            }
            if (selectedEnd + distance - 1 < source.Count && candidateStart + selected.Count + distance - 1 < target.Count)
            {
                if (NormalizeToken(source[selectedEnd + distance - 1].Text) == NormalizeToken(target[candidateStart + selected.Count + distance - 1].Text)) score++;
                else break;
            }
        }
        return score;
    }

    public static string BuildRequest(string from, string to, int start, int length)
    {
        if (start < 0 || length <= 0 || start + length > from.Length)
            throw new ArgumentOutOfRangeException(nameof(start));
        if (from.Length > 12000 || to.Length > 12000)
            throw new InvalidOperationException("文本超过本次对齐上限，请先选择较短的段落翻译。");
        return JsonSerializer.Serialize(new {
            from, selected = from.Substring(start, length), selectedStart = start,
            before = from[..start], after = from[(start + length)..],
            to, tokens = Tokenize(to).Select(t => new {id = t.Id, text = t.Text})
        });
    }

    public static Match? Parse(string response, string target)
    {
        var json = response.Trim();
        if (json.StartsWith("```", StringComparison.Ordinal)) {
            var line = json.IndexOf('\n');
            var end = json.LastIndexOf("```", StringComparison.Ordinal);
            if (line >= 0 && end > line) json = json[(line + 1)..end];
        }
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (!root.TryGetProperty("matched", out var matched) || matched.ValueKind != JsonValueKind.True)
            return null;
        var tokens = Tokenize(target);
        if (!root.TryGetProperty("start", out var s) || !s.TryGetInt32(out var start) ||
            !root.TryGetProperty("end", out var e) || !e.TryGetInt32(out var endId) ||
            start < 0 || endId < start || endId >= tokens.Count) return null;
        var first = tokens[start];
        var last = tokens[endId];
        var text = target.Substring(first.Start, last.Start + last.Length - first.Start);
        // 原文片段必须与模型引用逐字相同，避免凭空生成对应词。
        if (!root.TryGetProperty("quote", out var quote) || quote.GetString() != text) return null;
        var meaning = root.TryGetProperty("meaning", out var m) ? m.GetString() ?? "" : "";
        return new(first.Start, text.Length, text, meaning);
    }
}
