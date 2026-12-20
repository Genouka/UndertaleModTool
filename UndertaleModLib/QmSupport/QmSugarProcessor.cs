using System;
using System.Collections.Generic;
using System.Text;

namespace UndertaleModLib.QmSupport;

/// <summary>One source replacement performed by the qmdata/qmlua sugar layer.</summary>
public readonly struct QmSourceEdit
{
    public int OriginalStart { get; }
    public int OriginalLength { get; }
    public int GeneratedStart { get; }
    public int GeneratedLength { get; }
    public string Replacement { get; }

    public QmSourceEdit(int originalStart, int originalLength, int generatedStart, string replacement)
    {
        OriginalStart = originalStart;
        OriginalLength = originalLength;
        GeneratedStart = generatedStart;
        GeneratedLength = replacement.Length;
        Replacement = replacement;
    }
}

/// <summary>Result of translating dedicated qmdata/qmlua sugar into plain GML.</summary>
public sealed class QmSugarTransformResult
{
    public string OriginalText { get; }
    public string Text { get; }
    public IReadOnlyList<QmSourceEdit> Edits { get; }
    public bool Changed => Edits.Count > 0;

    public QmSugarTransformResult(string originalText, string text, IReadOnlyList<QmSourceEdit> edits)
    {
        OriginalText = originalText ?? "";
        Text = text ?? "";
        Edits = edits ?? Array.Empty<QmSourceEdit>();
    }

    /// <summary>Maps an offset in <see cref="Text"/> back to the original source.</summary>
    public int MapOffset(int generatedOffset)
    {
        if (generatedOffset <= 0 || Edits.Count == 0)
            return Math.Max(0, generatedOffset);

        int mapped = generatedOffset;
        foreach (QmSourceEdit edit in Edits)
        {
            if (generatedOffset < edit.GeneratedStart)
                break;

            if (generatedOffset < edit.GeneratedStart + edit.GeneratedLength)
            {
                int delta = generatedOffset - edit.GeneratedStart;
                if (delta == 0)
                    return edit.OriginalStart;

                // Plain identifier rename (qm.foo -> qm_foo): one byte ('.') disappeared at index 2.
                if (edit.OriginalLength > edit.GeneratedLength &&
                    edit.OriginalLength - edit.GeneratedLength == 1 &&
                    edit.OriginalStart + edit.GeneratedLength <= OriginalText.Length)
                {
                    return Math.Min(edit.OriginalStart + delta + (delta >= 2 ? 1 : 0),
                        edit.OriginalStart + edit.OriginalLength - 1);
                }

                // Path literal ( @.x -> "@.x" ): quotes were added around the original token.
                if (edit.OriginalLength < edit.GeneratedLength &&
                    edit.OriginalTextStartsWithAt())
                {
                    int inner = delta - 1;
                    if (inner < 0) return edit.OriginalStart;
                    if (inner >= edit.OriginalLength)
                        return edit.OriginalStart + Math.Max(0, edit.OriginalLength - 1);
                    return edit.OriginalStart + inner;
                }

                return Math.Min(edit.OriginalStart + delta,
                    edit.OriginalStart + Math.Max(0, edit.OriginalLength - 1));
            }

            mapped += edit.OriginalLength - edit.GeneratedLength;
        }

        return Math.Clamp(mapped, 0, OriginalText.Length);
    }

    public int MapLength(int generatedStart, int generatedLength)
    {
        int start = generatedStart;
        int end = generatedStart + Math.Max(1, generatedLength);
        int originalStart = MapOffset(start);
        int originalEnd = MapOffset(Math.Max(start, end - 1)) + 1;
        return Math.Max(1, originalEnd - originalStart);
    }
}

internal static class QmSourceEditExtensions
{
    // Path-literal edits always wrap an @-prefixed token in quotes.
    public static bool OriginalTextStartsWithAt(this QmSourceEdit edit)
        => edit.Replacement.Length >= 2 && edit.Replacement[0] == '"' && edit.Replacement[1] == '@';
}

/// <summary>
/// Dedicated, opt-out syntax sugar for qmdata/qmlua GML code.
/// <para>
/// Enabled sugar (setting <c>EnableQmSugar</c>):
/// <list type="bullet">
/// <item><c>@.player.hp</c>, <c>@.items[?].name</c>, <c>@['a.b']</c> become plain path strings
/// (<c>"@.player.hp"</c>, ...). This lets the qmdata path cache and placeholder arguments be used
/// without noisy string concatenation.</item>
/// <item><c>qm.vec_push(...)</c> / <c>ql.obj_new(...)</c> become <c>qm_vec_push(...)</c> /
/// <c>ql_obj_new(...)</c> when the suffix is a known qmdata/qmlua API name.</item>
/// </list>
/// With the setting disabled the source is compiled completely unchanged, so ordinary GML
/// (including explicit quoted paths and full <c>qm_*</c>/<c>ql_*</c> names) works either way.
/// </para>
/// </summary>
public static class QmSugarProcessor
{
    /// <summary>Translates sugar syntax into plain GML. Line numbers are preserved.</summary>
    public static QmSugarTransformResult Transform(string source)
    {
        source ??= "";
        StringBuilder output = new(source.Length + 32);
        List<QmSourceEdit> edits = new();
        int i = 0;
        int length = source.Length;

        while (i < length)
        {
            char c = source[i];

            // Comments
            if (c == '/' && i + 1 < length && source[i + 1] == '/')
            {
                int start = i;
                while (i < length && source[i] != '\n') i++;
                output.Append(source, start, i - start);
                continue;
            }
            if (c == '/' && i + 1 < length && source[i + 1] == '*')
            {
                int start = i;
                i += 2;
                while (i + 1 < length && !(source[i] == '*' && source[i + 1] == '/')) i++;
                i = Math.Min(length, i + 2);
                output.Append(source, start, i - start);
                continue;
            }

            // Strings (including GML verbatim @"..." and template $"..." prefixes)
            if (c == '"' || c == '\'')
            {
                int start = i;
                i = SkipString(source, i);
                output.Append(source, start, i - start);
                continue;
            }
            if ((c == '@' || c == '$') && i + 1 < length && source[i + 1] == '"')
            {
                int start = i;
                i = SkipString(source, i + 1);
                output.Append(source, start, i - start);
                continue;
            }

            // Path sugar: @.foo or @[...]
            if (c == '@' && i + 1 < length && (source[i + 1] == '.' || source[i + 1] == '['))
            {
                int end = ScanPathToken(source, i);
                if (end > i + 1)
                {
                    string raw = source.Substring(i, end - i);
                    // Validate the token before rewriting: a trailing dot without a field name is
                    // not a path, leave it untouched for clear compiler errors.
                    if (IsPathTokenValid(raw))
                    {
                        string replacement = "\"" + EscapeGmlString(raw) + "\"";
                        int genStart = output.Length;
                        output.Append(replacement);
                        edits.Add(new QmSourceEdit(i, end - i, genStart, replacement));
                        i = end;
                        continue;
                    }
                }
            }

            // Namespace sugar: qm.vec_push(...) -> qm_vec_push(...), ql.obj_new(...) -> ql_obj_new(...)
            if (IsWordStart(c))
            {
                int wordStart = i;
                i++;
                while (i < length && IsWordPart(source[i])) i++;
                string word = source.Substring(wordStart, i - wordStart);
                if ((word == "qm" || word == "ql") && i + 1 < length && source[i] == '.' &&
                    IsWordStart(source[i + 1]))
                {
                    int suffixStart = i + 1;
                    int suffixEnd = suffixStart + 1;
                    while (suffixEnd < length && IsWordPart(source[suffixEnd])) suffixEnd++;
                    string suffix = source.Substring(suffixStart, suffixEnd - suffixStart);
                    bool known = word == "qm"
                        ? QmSupportCatalog.IsQmDataMethod(suffix)
                        : QmSupportCatalog.IsQmLuaMethod(suffix);
                    if (known)
                    {
                        string replacement = word + "_" + suffix;
                        int genStart = output.Length;
                        output.Append(replacement);
                        edits.Add(new QmSourceEdit(wordStart, suffixEnd - wordStart, genStart, replacement));
                        i = suffixEnd;
                        continue;
                    }
                }
                output.Append(source, wordStart, i - wordStart);
                continue;
            }

            output.Append(c);
            i++;
        }

        return new QmSugarTransformResult(source, output.ToString(), edits);
    }

    /// <summary>Returns true if the text contains a recognizable qmdata/qmlua sugar construct.</summary>
    public static bool ContainsSugar(string source)
        => Transform(source).Changed;

    private static bool IsWordStart(char c) => char.IsLetter(c) || c == '_';
    private static bool IsWordPart(char c) => char.IsLetterOrDigit(c) || c == '_';

    private static int SkipString(string source, int quoteIndex)
    {
        char quote = source[quoteIndex];
        int i = quoteIndex + 1;
        while (i < source.Length)
        {
            char c = source[i];
            if (c == '\\') { i += Math.Min(2, source.Length - i); continue; }
            if (c == quote) return i + 1;
            i++;
        }
        return i;
    }

    private static int ScanPathToken(string source, int atIndex)
    {
        int i = atIndex + 1;
        while (i < source.Length)
        {
            char c = source[i];
            if (c == '[')
            {
                int bracket = SkipBracket(source, i);
                if (bracket == i) break;
                i = bracket;
                continue;
            }
            if (c == '.')
            {
                int dot = i;
                i++;
                while (i < source.Length && IsWordPart(source[i])) i++;
                if (i == dot + 1)
                {
                    // A dot with no field name after it: stop before it.
                    i = dot;
                    break;
                }
                continue;
            }
            break;
        }
        return i;
    }

    private static int SkipBracket(string source, int openIndex)
    {
        int i = openIndex + 1;
        while (i < source.Length)
        {
            char c = source[i];
            if (c == '"' || c == '\'')
            {
                i = SkipString(source, i);
                continue;
            }
            if (c == ']')
                return i + 1;
            if (c == '[' || c == '\n' || c == '\r')
                return openIndex; // malformed / nested bracket, do not consume
            i++;
        }
        return openIndex;
    }

    private static bool IsPathTokenValid(string raw)
    {
        if (raw.Length < 2 || raw[0] != '@')
            return false;
        if (raw[1] == '.')
            return raw.Length > 2 && IsWordStart(raw[2]);
        if (raw[1] == '[')
            return raw.Length > 2 && raw[^1] == ']';
        return false;
    }

    private static string EscapeGmlString(string text)
    {
        StringBuilder sb = new(text.Length + 8);
        foreach (char c in text)
        {
            if (c == '\\') sb.Append("\\\\");
            else if (c == '"') sb.Append("\\\"");
            else sb.Append(c);
        }
        return sb.ToString();
    }
}
