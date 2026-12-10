using System.Buffers;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;

namespace v2rayN.Desktop.Common;

public class KeywordColorizer : DocumentColorizingTransformer
{
    private readonly record struct KeywordEntry(string Keyword, Action<VisualLineElement> ApplyBrush);

    private readonly KeywordEntry[] _entries;
    private readonly SearchValues<char>? _firstCharSearch;

    public KeywordColorizer(IDictionary<string, IBrush> keywordBrushMap)
    {
        if (keywordBrushMap == null || keywordBrushMap.Count == 0)
        {
            throw new ArgumentException("keywordBrushMap must not be null or empty", nameof(keywordBrushMap));
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var entries = new List<KeywordEntry>(keywordBrushMap.Count);
        var firstChars = new HashSet<char>();
        var allAsciiFirstChar = true;

        foreach (var kvp in keywordBrushMap)
        {
            if (string.IsNullOrEmpty(kvp.Key) || kvp.Value == null)
            {
                continue;
            }

            if (seen.Add(kvp.Key))
            {
                var brush = kvp.Value;
                entries.Add(new KeywordEntry(
                    kvp.Key,
                    element => element.TextRunProperties.SetForegroundBrush(brush)));

                var c = kvp.Key[0];
                if (c > 127)
                {
                    allAsciiFirstChar = false;
                }
                else
                {
                    firstChars.Add(char.ToLowerInvariant(c));
                    firstChars.Add(char.ToUpperInvariant(c));
                }
            }
        }

        if (entries.Count == 0)
        {
            throw new ArgumentException("keywordBrushMap must contain at least one non-empty key with a non-null brush", nameof(keywordBrushMap));
        }

        _entries = entries.ToArray();
        _firstCharSearch = allAsciiFirstChar ? SearchValues.Create(firstChars.ToArray()) : null;
    }

    protected override void ColorizeLine(DocumentLine line)
    {
        var text = CurrentContext.Document.GetText(line);
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        if (_firstCharSearch is not null && !text.AsSpan().ContainsAny(_firstCharSearch))
        {
            return;
        }

        foreach (var entry in _entries)
        {
            var kw = entry.Keyword;
            var searchStart = 0;
            while (true)
            {
                var idx = text.IndexOf(kw, searchStart, StringComparison.OrdinalIgnoreCase);
                if (idx < 0)
                {
                    break;
                }

                var kwEndIndex = idx + kw.Length;
                if (IsWordCharBefore(text, idx) || IsWordCharAfter(text, kwEndIndex))
                {
                    searchStart = idx + Math.Max(1, kw.Length);
                    continue;
                }

                var start = line.Offset + idx;
                var end = start + kw.Length;
                ChangeLinePart(start, end, entry.ApplyBrush);

                searchStart = idx + Math.Max(1, kw.Length);
            }
        }
    }

    private static bool IsWordCharBefore(string text, int idx)
    {
        if (idx <= 0)
        {
            return false;
        }

        var c = text[idx - 1];
        return char.IsLetterOrDigit(c) || c == '_';
    }

    private static bool IsWordCharAfter(string text, int idx)
    {
        if (idx >= text.Length)
        {
            return false;
        }

        var c = text[idx];
        return char.IsLetterOrDigit(c) || c == '_';
    }
}

public static class TextEditorKeywordHighlighter
{
    public static void Attach(TextEditor editor, IDictionary<string, IBrush> keywordBrushMap)
    {
        ArgumentNullException.ThrowIfNull(editor);

        if (keywordBrushMap == null || keywordBrushMap.Count == 0)
        {
            return;
        }

        if (editor.TextArea?.TextView?.LineTransformers?.OfType<KeywordColorizer>().Any() == true)
        {
            return;
        }

        var colorizer = new KeywordColorizer(keywordBrushMap);
        editor.TextArea.TextView.LineTransformers.Add(colorizer);
        editor.TextArea.TextView.InvalidateVisual();
    }
}
