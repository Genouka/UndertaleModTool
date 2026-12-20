using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace UndertaleModLib.Qmd;

internal sealed class LiteralOverrideSpan
{
    public QmdLiteralOverride Override;
    public int AnchorStart;
    public int DisplayStart;
    public int CompactStart;
    public int CompactLength;
}

internal sealed class ScannedLine
{
    public string Raw;
    public string Code;
    public List<int> CodeToRaw;
}

/// <summary>
/// Extracts comments and re-attaches comments / display-only literal overrides to freshly
/// decompiled GML. All matching is lenient about formatting whitespace so canonical
/// decompilation changes do not lose annotations.
/// </summary>
public static class QmdMerger
{
    private sealed class RawComment
    {
        public int Line;
        public int Column;
        public int Sequence;
        public QmdComment Comment;
    }

    private sealed class LiteralTarget
    {
        public QmdLiteralOverride Override;
        public int Start;
        public int End;
        public int OccurrenceIndex;
        public int OccurrenceCount;
    }

    private sealed class LiteralGroup
    {
        public int Line;
        public string AnchorCode;
        public List<QmdLiteralOverride> Overrides = new();
    }

    private sealed class LineVariant
    {
        public int Mask;
        public string Compact;
    }

    public static List<QmdComment> ExtractComments(string source)
    {
        List<QmdComment> comments = new();
        if (string.IsNullOrEmpty(source))
            return comments;

        string normalized = NormalizeNewlines(source);
        List<string> lines = normalized.Split('\n').ToList();
        if (normalized.EndsWith('\n'))
            lines.RemoveAt(lines.Count - 1);
        if (lines.Count == 0)
            return comments;

        string[] cleanLines = new string[lines.Count];
        for (int i = 0; i < cleanLines.Length; i++)
            cleanLines[i] = "";

        List<RawComment> rawComments = new();
        bool inBlock = false;
        int blockStartLine = 0;
        int blockStartColumn = 0;
        string blockStartPrefix = "";
        string blockStartIndent = "";
        StringBuilder blockText = null;
        int sequence = 0;

        for (int lineIndex = 0; lineIndex < lines.Count; lineIndex++)
        {
            string line = lines[lineIndex];
            StringBuilder clean = new(line.Length);
            List<(int Column, bool IsLineComment, string Text)> entries = new();
            string lineComment = null;
            int lineCommentColumn = 0;
            int i = 0;

            if (inBlock)
            {
                int end = line.IndexOf("*/", StringComparison.Ordinal);
                if (end < 0)
                {
                    blockText.Append('\n').Append(line);
                    cleanLines[lineIndex] = "";
                    continue;
                }

                blockText.Append('\n').Append(line, 0, end + 2);
                bool blockInline = blockStartPrefix.Trim().Length > 0;
                QmdComment blockComment = MakeComment(blockText.ToString(), blockStartLine, blockInline,
                    blockInline ? blockStartPrefix : "", blockInline ? "" : blockStartIndent);
                rawComments.Add(new RawComment
                {
                    Line = blockStartLine,
                    Column = blockStartColumn,
                    Sequence = sequence++,
                    Comment = blockComment,
                });
                // Code after a multi-line block comment continues on the end line.
                i = end + 2;
                inBlock = false;
                blockText = null;
            }

            while (i < line.Length)
            {
                char c = line[i];
                if (c == '/' && i + 1 < line.Length && line[i + 1] == '/')
                {
                    lineComment = line.Substring(i);
                    lineCommentColumn = clean.Length;
                    break;
                }
                if (c == '/' && i + 1 < line.Length && line[i + 1] == '*')
                {
                    int end = line.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    if (end >= 0)
                    {
                        entries.Add((clean.Length, false, line.Substring(i, end + 2 - i)));
                        i = end + 2;
                        continue;
                    }

                    inBlock = true;
                    blockStartLine = lineIndex + 1;
                    blockStartColumn = clean.Length;
                    blockStartPrefix = clean.ToString();
                    blockStartIndent = GetLeadingWhitespace(line);
                    blockText = new StringBuilder(line.Substring(i));
                    i = line.Length;
                    break;
                }

                if (c == '@' && i + 1 < line.Length && line[i + 1] == '"')
                {
                    int end = SkipVerbatimString(line, i + 2);
                    clean.Append(line, i, end - i);
                    i = end;
                    continue;
                }
                if (c == '"' || c == '\'')
                {
                    int end = SkipQuotedString(line, i);
                    clean.Append(line, i, end - i);
                    i = end;
                    continue;
                }

                clean.Append(c);
                i++;
            }

            string cleanLine = clean.ToString();
            cleanLines[lineIndex] = cleanLine;
            if (lineComment is not null)
                entries.Add((lineCommentColumn, true, lineComment));

            foreach ((int column, bool _, string text) in entries.OrderBy(e => e.Column))
            {
                bool inline = cleanLine.Trim().Length > 0;
                QmdComment comment = MakeComment(text, lineIndex + 1, inline, inline ? cleanLine : "",
                    inline ? "" : GetLeadingWhitespace(line));
                rawComments.Add(new RawComment
                {
                    Line = lineIndex + 1,
                    Column = column,
                    Sequence = sequence++,
                    Comment = comment,
                });
            }
        }

        if (inBlock && blockText is not null)
        {
            bool blockInline = blockStartPrefix.Trim().Length > 0;
            QmdComment blockComment = MakeComment(blockText.ToString(), blockStartLine, blockInline,
                blockInline ? blockStartPrefix : "", blockInline ? "" : blockStartIndent);
            rawComments.Add(new RawComment
            {
                Line = blockStartLine,
                Column = blockStartColumn,
                Sequence = sequence++,
                Comment = blockComment,
            });
        }

        foreach (RawComment raw in rawComments
                     .OrderBy(c => c.Line)
                     .ThenBy(c => c.Column)
                     .ThenBy(c => c.Sequence))
            comments.Add(raw.Comment);

        // Anchor own-line comments to the nearest code lines and inline comments to their code line.
        foreach (QmdComment comment in comments)
        {
            int lineIndex = Math.Clamp(comment.Line - 1, 0, cleanLines.Length - 1);
            if (comment.Inline)
            {
                if (string.IsNullOrEmpty(comment.CodeLine) || comment.CodeLine.Trim().Length == 0)
                {
                    string prefix = lineIndex >= 0 ? cleanLines[lineIndex] : "";
                    comment.CodeLine = CompactCode(prefix);
                }
                else
                {
                    comment.CodeLine = CompactCode(comment.CodeLine);
                }
            }
            else
            {
                comment.PreviousCodeLine = FindNearestCodeLine(cleanLines, lineIndex - 1, -1);
                comment.NextCodeLine = FindNearestCodeLine(cleanLines, lineIndex, 1);
                if (lineIndex >= 0 && lineIndex < cleanLines.Length)
                {
                    // If code follows a leading block comment on the same line, anchor before that line.
                    string sameLine = CompactCode(cleanLines[lineIndex]);
                    if (!string.IsNullOrEmpty(sameLine) && string.IsNullOrEmpty(comment.PreviousCodeLine))
                        comment.NextCodeLine = sameLine;
                }
            }
        }

        // Remove empty/whitespace-only artifacts.
        comments.RemoveAll(c => string.IsNullOrEmpty(c.Text) || c.Text.Trim().Length == 0);
        return comments;
    }

    private static QmdComment MakeComment(string text, int line, bool inline, string codeLine, string indent)
    {
        return new QmdComment
        {
            Text = NormalizeNewlines(text).Trim(),
            Inline = inline,
            Line = line,
            CodeLine = inline ? CompactCode(GetCodePartBeforeComment(codeLine)) : null,
            Indent = indent ?? "",
        };
    }

    private static string FindNearestCodeLine(string[] cleanLines, int start, int direction)
    {
        for (int i = start; i >= 0 && i < cleanLines.Length; i += direction)
        {
            string code = CompactCode(cleanLines[i]);
            if (!string.IsNullOrEmpty(code))
                return code;
        }
        return null;
    }

    public static string GetCodePartBeforeComment(string line)
    {
        if (string.IsNullOrEmpty(line))
            return "";
        bool inString = false;
        char quote = '\0';
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (inString)
            {
                if (quote == '"' && c == '\\')
                {
                    i++;
                    continue;
                }
                if (c == quote)
                {
                    if (quote == '"' && i + 1 < line.Length && line[i + 1] == '"' && IsVerbatimPrefix(line, i))
                    {
                        i++;
                        continue;
                    }
                    inString = false;
                }
                continue;
            }
            if (c == '"' || c == '\'')
            {
                inString = true;
                quote = c;
                continue;
            }
            if (c == '/' && i + 1 < line.Length && line[i + 1] == '/')
                return line.Substring(0, i);
        }
        return line;
    }

    public static string StripCommentsFromLine(string line)
    {
        if (string.IsNullOrEmpty(line))
            return "";
        return AnalyzeLines(new List<string> { line })[0].Code;
    }

    private static bool IsVerbatimPrefix(string line, int index)
    {
        // Conservative heuristic: an even number of quotes immediately before this quote means
        // a doubled quote inside a verbatim string; plain escaped quotes are handled above.
        int count = 0;
        for (int i = index - 1; i >= 0 && line[i] == '"'; i--)
            count++;
        return count % 2 == 0 && index > 0 && line[index - 1] == '"';
    }

    private static string SplitLineComment(string line, out string commentPart)
    {
        if (string.IsNullOrEmpty(line))
        {
            commentPart = "";
            return "";
        }
        bool inString = false;
        char quote = '\0';
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (inString)
            {
                if (quote == '"' && c == '\\')
                {
                    i++;
                    continue;
                }
                if (c == quote)
                    inString = false;
                continue;
            }
            if (c == '"' || c == '\'')
            {
                inString = true;
                quote = c;
                continue;
            }
            if (c == '/' && i + 1 < line.Length && line[i + 1] == '/')
            {
                commentPart = line.Substring(i);
                return line.Substring(0, i);
            }
        }
        commentPart = "";
        return line;
    }

    private static int SkipQuotedString(string line, int quoteIndex)
    {
        char quote = line[quoteIndex];
        int i = quoteIndex + 1;
        while (i < line.Length)
        {
            char c = line[i];
            if (quote == '"' && c == '\\')
            {
                i += 2;
                continue;
            }
            if (c == quote)
                return i + 1;
            i++;
        }
        return line.Length;
    }

    private static int SkipVerbatimString(string line, int start)
    {
        int i = start;
        while (i < line.Length)
        {
            if (line[i] == '"')
            {
                if (i + 1 < line.Length && line[i + 1] == '"')
                {
                    i += 2;
                    continue;
                }
                return i + 1;
            }
            i++;
        }
        return line.Length;
    }

    public static string CompactCode(string code)
    {
        if (string.IsNullOrEmpty(code))
            return "";
        return CompactCodeWithMap(code).Compact;
    }

    private static (string Compact, List<int> Map) CompactCodeWithMap(string code)
    {
        StringBuilder sb = new(code?.Length ?? 0);
        List<int> map = new(code?.Length ?? 0);
        if (string.IsNullOrEmpty(code))
            return ("", map);

        int i = 0;
        while (i < code.Length)
        {
            char c = code[i];
            if (c == '@' && i + 1 < code.Length && code[i + 1] == '"')
            {
                int end = SkipVerbatimString(code, i + 2);
                for (; i < end; i++)
                {
                    sb.Append(code[i]);
                    map.Add(i);
                }
                continue;
            }
            if (c == '"' || c == '\'')
            {
                int end = SkipQuotedString(code, i);
                for (; i < end; i++)
                {
                    sb.Append(code[i]);
                    map.Add(i);
                }
                continue;
            }
            if (char.IsWhiteSpace(c))
            {
                i++;
                continue;
            }
            sb.Append(c);
            map.Add(i);
            i++;
        }
        return (sb.ToString(), map);
    }

    private static string GetLeadingWhitespace(string line)
    {
        int i = 0;
        while (i < line.Length && (line[i] == ' ' || line[i] == '\t'))
            i++;
        return line.Substring(0, i);
    }

    private static string NormalizeNewlines(string text)
        => text.Replace("\r\n", "\n").Replace('\r', '\n');

    private static void SplitText(string text, out string newline, out bool trailingNewline, out List<string> lines)
    {
        text ??= "";
        newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        string normalized = NormalizeNewlines(text);
        trailingNewline = normalized.EndsWith('\n');
        lines = normalized.Split('\n').ToList();
        if (trailingNewline)
            lines.RemoveAt(lines.Count - 1);
        if (lines.Count == 0)
            lines.Add("");
    }

    private static string JoinText(List<string> lines, string newline, bool trailingNewline)
    {
        string joined = string.Join(newline, lines);
        if (trailingNewline && !joined.EndsWith(newline, StringComparison.Ordinal))
            joined += newline;
        return joined;
    }

    internal static List<ScannedLine> AnalyzeLines(IReadOnlyList<string> lines)
    {
        List<ScannedLine> result = new(lines.Count);
        bool inBlock = false;
        foreach (string line in lines)
        {
            string raw = line ?? "";
            StringBuilder code = new(raw.Length);
            List<int> map = new(raw.Length);
            int i = 0;

            if (inBlock)
            {
                int end = raw.IndexOf("*/", StringComparison.Ordinal);
                if (end < 0)
                {
                    result.Add(new ScannedLine { Raw = raw, Code = "", CodeToRaw = map });
                    continue;
                }
                i = end + 2;
                inBlock = false;
            }

            while (i < raw.Length)
            {
                char c = raw[i];
                if (c == '/' && i + 1 < raw.Length && raw[i + 1] == '/')
                    break;
                if (c == '/' && i + 1 < raw.Length && raw[i + 1] == '*')
                {
                    int end = raw.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    if (end >= 0)
                    {
                        i = end + 2;
                        continue;
                    }
                    inBlock = true;
                    break;
                }
                if (c == '@' && i + 1 < raw.Length && raw[i + 1] == '"')
                {
                    int end = SkipVerbatimString(raw, i + 2);
                    for (; i < end; i++)
                    {
                        code.Append(raw[i]);
                        map.Add(i);
                    }
                    continue;
                }
                if (c == '"' || c == '\'')
                {
                    int end = SkipQuotedString(raw, i);
                    for (; i < end; i++)
                    {
                        code.Append(raw[i]);
                        map.Add(i);
                    }
                    continue;
                }
                code.Append(c);
                map.Add(i);
                i++;
            }

            result.Add(new ScannedLine { Raw = raw, Code = code.ToString(), CodeToRaw = map });
        }
        return result;
    }

    /// <summary>
    /// Records a display-only literal adjustment against the canonical (comment-free) line.
    /// oldText is always the token currently displayed in the editor (numeric literal or
    /// canonical resource name); originalText is only the underlying numeric id from resource
    /// context menus and is not used as the anchor token.
    /// </summary>
    internal static void RecordLiteralAdjustment(List<QmdLiteralOverride> overrides, int lineNumber, int column,
        string lineText, string oldText, string originalText, string replacementText)
    {
        if (overrides is null || string.IsNullOrEmpty(oldText) || string.IsNullOrEmpty(replacementText))
            return;

        int normalizedLine = Math.Max(1, lineNumber);
        ScannedLine line = AnalyzeLines(new List<string> { lineText ?? "" })[0];

        int codeColumn = 0;
        while (codeColumn < line.CodeToRaw.Count && line.CodeToRaw[codeColumn] < column)
            codeColumn++;
        int tokenIndex = -1;
        if (codeColumn < line.Code.Length &&
            codeColumn + oldText.Length <= line.Code.Length &&
            string.CompareOrdinal(line.Code, codeColumn, oldText, 0, oldText.Length) == 0)
        {
            tokenIndex = codeColumn;
        }
        else
        {
            List<int> occurrences = FindTokenOccurrences(line.Code, oldText);
            if (occurrences.Count == 0)
                return;
            tokenIndex = PickOccurrenceIndex(occurrences, codeColumn);
            tokenIndex = occurrences[tokenIndex];
        }

        int clickedCompactPos = CompactCode(line.Code.Substring(0, tokenIndex)).Length;
        string currentCompact = CompactCode(line.Code);

        // Find the canonical override group that corresponds to the currently displayed line.
        LiteralGroup matchedGroup = FindGroupForDisplayedLine(overrides, normalizedLine, currentCompact, out string matchedAnchor);
        if (matchedGroup is not null &&
            TryBuildLiteralLineProjection(matchedAnchor, matchedGroup.Overrides, out string display, out List<LiteralOverrideSpan> spans) &&
            CompactCode(display) == currentCompact)
        {
            LiteralOverrideSpan hit = spans.FirstOrDefault(s =>
                clickedCompactPos >= s.CompactStart && clickedCompactPos < s.CompactStart + s.CompactLength);
            if (hit is not null)
            {
                if (string.Equals(replacementText, hit.Override.Original, StringComparison.Ordinal))
                    overrides.Remove(hit.Override);
                else
                    hit.Override.Replacement = replacementText;
                return;
            }

            int delta = 0;
            foreach (LiteralOverrideSpan span in spans)
            {
                if (span.CompactStart + span.CompactLength <= clickedCompactPos)
                    delta += CompactCode(span.Override.Replacement).Length - CompactCode(span.Override.Original).Length;
            }
            int canonicalCompactPos = clickedCompactPos - delta;
            string anchorCode = StripCommentsFromLine(matchedAnchor ?? "").TrimEnd();
            (string anchorCompact, List<int> anchorMap) = CompactCodeWithMap(anchorCode);
            if (canonicalCompactPos >= 0 && canonicalCompactPos < anchorMap.Count)
            {
                int anchorRawStart = anchorMap[canonicalCompactPos];
                if (anchorRawStart + oldText.Length <= anchorCode.Length &&
                    string.CompareOrdinal(anchorCode, anchorRawStart, oldText, 0, oldText.Length) == 0)
                {
                    if (!string.Equals(oldText, replacementText, StringComparison.Ordinal))
                    {
                        overrides.Add(new QmdLiteralOverride
                        {
                            Original = oldText,
                            Replacement = replacementText,
                            AnchorLine = anchorCode,
                            Line = matchedGroup.Line,
                            Column = anchorRawStart,
                        });
                    }
                    return;
                }
            }

            // Fallback for unusual formatting mismatches: choose the closest anchor occurrence.
            List<int> anchorOccurrences = FindTokenOccurrences(anchorCode, oldText);
            if (anchorOccurrences.Count > 0 && canonicalCompactPos < anchorCompact.Length)
            {
                int approx = anchorOccurrences[PickOccurrenceIndex(anchorOccurrences, anchorRawStartOrZero(anchorMap, canonicalCompactPos))];
                if (!string.Equals(oldText, replacementText, StringComparison.Ordinal))
                {
                    overrides.Add(new QmdLiteralOverride
                    {
                        Original = oldText,
                        Replacement = replacementText,
                        AnchorLine = anchorCode,
                        Line = matchedGroup.Line,
                        Column = approx,
                    });
                }
                return;
            }
        }

        // No existing override on this line: the currently displayed token is canonical.
        string canonical = line.Code.TrimEnd();
        if (string.Equals(oldText, replacementText, StringComparison.Ordinal))
            return;
        overrides.Add(new QmdLiteralOverride
        {
            Original = oldText,
            Replacement = replacementText,
            AnchorLine = canonical,
            Line = normalizedLine,
            Column = tokenIndex,
        });
    }

    private static int anchorRawStartOrZero(List<int> anchorMap, int compactPos)
        => compactPos >= 0 && compactPos < anchorMap.Count ? anchorMap[compactPos] : 0;

    private static LiteralGroup FindGroupForDisplayedLine(List<QmdLiteralOverride> overrides, int lineNumber,
        string currentCompact, out string matchedAnchor)
    {
        matchedAnchor = null;
        List<LiteralGroup> groups = BuildLiteralGroups(overrides);
        if (groups.Count == 0)
            return null;

        LiteralGroup best = null;
        int bestDistance = int.MaxValue;
        foreach (LiteralGroup group in groups.OrderBy(g => Math.Abs(g.Line - lineNumber)))
        {
            string anchor = group.AnchorCode;
            if (!TryBuildLiteralLineProjection(anchor, group.Overrides, out string display, out _))
                continue;
            if (CompactCode(display) != currentCompact)
                continue;
            int distance = Math.Abs(group.Line - lineNumber);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = group;
                matchedAnchor = anchor;
                if (distance == 0)
                    break;
            }
        }
        return best;
    }

    private static List<LiteralGroup> BuildLiteralGroups(IEnumerable<QmdLiteralOverride> overrides)
    {
        Dictionary<(int, string), LiteralGroup> map = new();
        List<LiteralGroup> groups = new();
        if (overrides is null)
            return groups;

        foreach (QmdLiteralOverride ov in overrides)
        {
            if (!IsValidOverride(ov))
                continue;
            string anchorCode = StripCommentsFromLine(ov.AnchorLine ?? "").TrimEnd();
            if (anchorCode.Length == 0)
                continue;
            string anchorCompact = CompactCode(anchorCode);
            if (anchorCompact.Length == 0)
                continue;
            int line = Math.Max(1, ov.Line);
            (int, string) key = (line, anchorCompact);
            if (!map.TryGetValue(key, out LiteralGroup group))
            {
                group = new LiteralGroup { Line = line, AnchorCode = anchorCode };
                map[key] = group;
                groups.Add(group);
            }
            group.Overrides.Add(ov);
        }
        return groups;
    }

    private static bool IsValidOverride(QmdLiteralOverride ov)
    {
        return ov is not null &&
               !string.IsNullOrEmpty(ov.Original) &&
               !string.IsNullOrEmpty(ov.Replacement) &&
               !string.Equals(ov.Original, ov.Replacement, StringComparison.Ordinal);
    }

    private static List<LiteralTarget> BuildLiteralTargets(LiteralGroup group)
    {
        List<LiteralTarget> targets = new();
        foreach (QmdLiteralOverride ov in group.Overrides)
        {
            List<int> occurrences = FindTokenOccurrences(group.AnchorCode, ov.Original);
            if (occurrences.Count == 0)
                continue;
            int occurrenceIndex = PickOccurrenceIndex(occurrences, ov.Column);
            int start = occurrences[Math.Clamp(occurrenceIndex, 0, occurrences.Count - 1)];
            if (targets.Any(t => t.Start == start))
                continue;
            targets.Add(new LiteralTarget
            {
                Override = ov,
                Start = start,
                End = start + ov.Original.Length,
                OccurrenceIndex = occurrenceIndex,
                OccurrenceCount = occurrences.Count,
            });
        }
        targets.Sort((a, b) => a.Start.CompareTo(b.Start));
        return targets;
    }

    private static string BuildVariant(string anchorCode, List<LiteralTarget> targets, int mask)
    {
        string result = anchorCode;
        for (int i = targets.Count - 1; i >= 0; i--)
        {
            if (!IsMaskBitSet(mask, i))
                continue;
            LiteralTarget target = targets[i];
            result = result.Substring(0, target.Start) + target.Override.Replacement +
                     result.Substring(target.End);
        }
        return result;
    }

    private static bool IsMaskBitSet(int mask, int bit)
        => mask < 0 || ((mask >> bit) & 1) != 0;

    private static int CountMaskBits(int mask, int n)
    {
        if (mask < 0)
            return n;
        int count = 0;
        for (int i = 0; i < n; i++)
        {
            if (((mask >> i) & 1) != 0)
                count++;
        }
        return count;
    }

    private static int LowerBound(List<int> values, int target)
    {
        int lo = 0, hi = values.Count;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (values[mid] < target)
                lo = mid + 1;
            else
                hi = mid;
        }
        return lo;
    }

    internal static bool TryBuildLiteralLineProjection(string anchorCodeRaw, IReadOnlyList<QmdLiteralOverride> overrides,
        out string display, out List<LiteralOverrideSpan> spans)
    {
        display = null;
        spans = new List<LiteralOverrideSpan>();
        string anchorCode = StripCommentsFromLine(anchorCodeRaw ?? "").TrimEnd();
        if (anchorCode.Length == 0 || overrides is null || overrides.Count == 0)
            return false;
        string anchorCompact = CompactCode(anchorCode);
        if (anchorCompact.Length == 0)
            return false;

        List<LiteralOverrideSpan> built = new();
        HashSet<int> starts = new();
        foreach (QmdLiteralOverride ov in overrides)
        {
            if (!IsValidOverride(ov))
                continue;
            string ovAnchor = StripCommentsFromLine(ov.AnchorLine ?? "").TrimEnd();
            if (CompactCode(ovAnchor) != anchorCompact)
                continue;
            List<int> occurrences = FindTokenOccurrences(anchorCode, ov.Original);
            if (occurrences.Count == 0)
                continue;
            int occurrenceIndex = PickOccurrenceIndex(occurrences, ov.Column);
            int start = occurrences[Math.Clamp(occurrenceIndex, 0, occurrences.Count - 1)];
            if (!starts.Add(start))
                continue;
            built.Add(new LiteralOverrideSpan
            {
                Override = ov,
                AnchorStart = start,
                CompactLength = CompactCode(ov.Replacement).Length,
            });
        }
        if (built.Count == 0)
            return false;

        built.Sort((a, b) => a.AnchorStart.CompareTo(b.AnchorStart));
        string projected = anchorCode;
        foreach (LiteralOverrideSpan span in built.OrderByDescending(s => s.AnchorStart))
        {
            projected = projected.Substring(0, span.AnchorStart) + span.Override.Replacement +
                        projected.Substring(span.AnchorStart + span.Override.Original.Length);
        }

        int delta = 0;
        foreach (LiteralOverrideSpan span in built)
        {
            span.DisplayStart = span.AnchorStart + delta;
            delta += span.Override.Replacement.Length - span.Override.Original.Length;
        }

        (string compact, List<int> map) = CompactCodeWithMap(projected);
        foreach (LiteralOverrideSpan span in built)
        {
            if (span.CompactLength <= 0)
                return false;
            int compactStart = LowerBound(map, span.DisplayStart);
            if (compactStart < 0 || compactStart >= map.Count || compactStart + span.CompactLength > compact.Length)
                return false;
            span.CompactStart = compactStart;
        }

        built.Sort((a, b) => a.DisplayStart.CompareTo(b.DisplayStart));
        display = projected;
        spans = built;
        return true;
    }

    /// <summary>Applies display-only literal overrides grouped by canonical line.</summary>
    public static string ApplyLiteralOverrides(string text, IReadOnlyList<QmdLiteralOverride> overrides)
    {
        if (string.IsNullOrEmpty(text) || overrides is null || overrides.Count == 0)
            return text ?? "";
        List<QmdLiteralOverride> valid = overrides.Where(IsValidOverride).ToList();
        if (valid.Count == 0)
            return text;

        SplitText(text, out string newline, out bool trailing, out List<string> lines);
        List<ScannedLine> infos = AnalyzeLines(lines);
        List<LiteralGroup> groups = BuildLiteralGroups(valid);

        foreach (LiteralGroup group in groups.OrderBy(g => g.Line))
        {
            List<LiteralTarget> targets = BuildLiteralTargets(group);
            if (targets.Count == 0)
                continue;
            int n = targets.Count;
            int allMask = n >= 31 ? -1 : ((1 << n) - 1);
            List<LineVariant> variants = new();
            if (n <= 8)
            {
                for (int mask = 0; mask < (1 << n); mask++)
                {
                    variants.Add(new LineVariant
                    {
                        Mask = mask,
                        Compact = CompactCode(BuildVariant(group.AnchorCode, targets, mask)),
                    });
                }
            }
            else
            {
                variants.Add(new LineVariant { Mask = 0, Compact = CompactCode(group.AnchorCode) });
                variants.Add(new LineVariant
                {
                    Mask = allMask,
                    Compact = CompactCode(BuildVariant(group.AnchorCode, targets, allMask)),
                });
            }

            int expectedLine = Math.Clamp(group.Line - 1, 0, lines.Count - 1);
            int bestIndex = -1;
            int bestMask = 0;
            int bestDistance = int.MaxValue;
            int bestBits = -1;

            for (int li = 0; li < lines.Count; li++)
            {
                string lineCompact = CompactCode(infos[li].Code);
                if (lineCompact.Length == 0)
                    continue;
                int distance = Math.Abs(li - expectedLine);
                foreach (LineVariant variant in variants)
                {
                    if (lineCompact != variant.Compact)
                        continue;
                    int bits = CountMaskBits(variant.Mask, n);
                    if (distance < bestDistance || (distance == bestDistance && bits > bestBits))
                    {
                        bestDistance = distance;
                        bestBits = bits;
                        bestIndex = li;
                        bestMask = variant.Mask;
                    }
                }
            }

            bool prefixFallbackApplied = false;
            if (bestIndex < 0 && n == 1)
            {
                LiteralTarget target = targets[0];
                QmdLiteralOverride ov = target.Override;
                string afterAnchor = group.AnchorCode.Substring(0, target.Start) + ov.Replacement +
                                     group.AnchorCode.Substring(target.End);
                string afterCompact = CompactCode(afterAnchor);
                string prefixCompact = CompactCode(group.AnchorCode.Substring(0, target.Start));
                string suffixCompact = CompactCode(group.AnchorCode.Substring(target.End));
                int fallbackScore = int.MinValue;
                bool fallbackApplied = false;
                for (int li = 0; li < lines.Count; li++)
                {
                    string lineCompact = CompactCode(infos[li].Code);
                    if (lineCompact.Length == 0)
                        continue;
                    int distance = Math.Abs(li - expectedLine);
                    if (lineCompact == afterCompact)
                    {
                        int score = 100000 - distance;
                        if (score > fallbackScore)
                        {
                            fallbackScore = score;
                            fallbackApplied = true;
                            bestIndex = li;
                        }
                        continue;
                    }
                    if ((prefixCompact.Length > 0 || suffixCompact.Length > 0) &&
                        lineCompact.Length > prefixCompact.Length + suffixCompact.Length &&
                        lineCompact.StartsWith(prefixCompact, StringComparison.Ordinal) &&
                        lineCompact.EndsWith(suffixCompact, StringComparison.Ordinal))
                    {
                        string middle = lineCompact.Substring(prefixCompact.Length,
                            lineCompact.Length - prefixCompact.Length - suffixCompact.Length);
                        if (middle.Length > 0 &&
                            (middle == ov.Original || middle == ov.Replacement ||
                             FindTokenOccurrences(middle, ov.Original).Count > 0))
                        {
                            bool applied = middle == ov.Replacement;
                            int score = (applied ? 90000 : 80000) - distance;
                            if (score > fallbackScore)
                            {
                                fallbackScore = score;
                                fallbackApplied = applied;
                                bestIndex = li;
                            }
                        }
                    }
                }
                prefixFallbackApplied = fallbackApplied;
            }

            if (bestIndex < 0 || prefixFallbackApplied)
                continue;
            if (bestMask < 0 || bestMask == allMask)
                continue;

            List<(int RawStart, int RawEnd, string Replacement)> rawReplacements = new();
            for (int i = 0; i < n; i++)
            {
                if (IsMaskBitSet(bestMask, i))
                    continue;
                LiteralTarget target = targets[i];
                QmdLiteralOverride ov = target.Override;
                List<int> occurrences = FindTokenOccurrences(infos[bestIndex].Code, ov.Original);
                if (occurrences.Count == 0)
                    continue;
                int occurrenceIndex = occurrences.Count == target.OccurrenceCount
                    ? target.OccurrenceIndex
                    : PickOccurrenceIndex(occurrences, target.Start);
                int codeStart = occurrences[Math.Clamp(occurrenceIndex, 0, occurrences.Count - 1)];
                if (codeStart + ov.Original.Length > infos[bestIndex].CodeToRaw.Count)
                    continue;
                int rawStart = infos[bestIndex].CodeToRaw[codeStart];
                bool contiguous = true;
                for (int k = 0; k < ov.Original.Length; k++)
                {
                    if (infos[bestIndex].CodeToRaw[codeStart + k] != rawStart + k)
                    {
                        contiguous = false;
                        break;
                    }
                }
                if (!contiguous)
                    continue;
                int rawEnd = rawStart + ov.Original.Length;
                if (rawReplacements.Any(r => r.RawStart == rawStart))
                    continue;
                rawReplacements.Add((rawStart, rawEnd, ov.Replacement));
            }

            if (rawReplacements.Count == 0)
                continue;
            string updated = lines[bestIndex];
            foreach ((int rawStart, int rawEnd, string replacement) in rawReplacements.OrderByDescending(r => r.RawStart))
                updated = updated.Substring(0, rawStart) + replacement + updated.Substring(rawEnd);
            lines[bestIndex] = updated;
            infos[bestIndex] = AnalyzeLines(new List<string> { updated })[0];
        }

        return JoinText(lines, newline, trailing);
    }

    /// <summary>Keeps only overrides whose display variant is still present in compiled source.</summary>
    internal static List<QmdLiteralOverride> FilterPresentOverrides(string source, IEnumerable<QmdLiteralOverride> overrides)
    {
        List<QmdLiteralOverride> valid = overrides is null
            ? new List<QmdLiteralOverride>()
            : overrides.Where(IsValidOverride).ToList();
        if (valid.Count == 0)
            return valid;
        if (string.IsNullOrEmpty(source))
            return new List<QmdLiteralOverride>();

        SplitText(source, out _, out _, out List<string> lines);
        List<ScannedLine> infos = AnalyzeLines(lines);
        HashSet<QmdLiteralOverride> keep = new();
        foreach (LiteralGroup group in BuildLiteralGroups(valid))
        {
            List<LiteralTarget> targets = BuildLiteralTargets(group);
            if (targets.Count == 0)
                continue;
            int n = targets.Count;
            int allMask = n >= 31 ? -1 : ((1 << n) - 1);
            List<LineVariant> variants = new();
            if (n <= 8)
            {
                for (int mask = 0; mask < (1 << n); mask++)
                {
                    variants.Add(new LineVariant
                    {
                        Mask = mask,
                        Compact = CompactCode(BuildVariant(group.AnchorCode, targets, mask)),
                    });
                }
            }
            else
            {
                variants.Add(new LineVariant { Mask = 0, Compact = CompactCode(group.AnchorCode) });
                variants.Add(new LineVariant
                {
                    Mask = allMask,
                    Compact = CompactCode(BuildVariant(group.AnchorCode, targets, allMask)),
                });
            }

            int presentMask = 0;
            bool matched = false;
            foreach (ScannedLine info in infos)
            {
                string lineCompact = CompactCode(info.Code);
                if (lineCompact.Length == 0)
                    continue;
                foreach (LineVariant variant in variants)
                {
                    if (lineCompact != variant.Compact)
                        continue;
                    matched = true;
                    if (variant.Mask < 0)
                        presentMask = -1;
                    else if (presentMask >= 0)
                        presentMask |= variant.Mask;
                    break;
                }
            }
            if (!matched)
                continue;
            foreach (LiteralTarget target in targets)
            {
                int bit = targets.IndexOf(target);
                if (IsMaskBitSet(presentMask, bit))
                    keep.Add(target.Override);
            }
        }
        return overrides.Where(o => o is not null && keep.Contains(o)).ToList();
    }

    /// <summary>Re-attaches preserved comments to decompiled/project source text.</summary>
    public static string ApplyComments(string text, IReadOnlyList<QmdComment> comments)
        => ApplyComments(text, comments, null);

    /// <summary>
    /// Re-attaches preserved comments after literal overrides have been applied. Comment anchors
    /// may refer to either canonical (pre-override) or displayed (post-override) code lines.
    /// </summary>
    public static string ApplyComments(string text, IReadOnlyList<QmdComment> comments,
        IReadOnlyList<QmdLiteralOverride> literalOverrides)
    {
        text ??= "";
        if (comments is null || comments.Count == 0)
            return text;

        SplitText(text, out string newline, out bool trailing, out List<string> lines);
        List<bool> inserted = new(lines.Count);
        for (int i = 0; i < lines.Count; i++)
            inserted.Add(false);

        List<LiteralGroup> literalGroups = BuildLiteralGroups(
            literalOverrides?.Where(IsValidOverride) ?? Enumerable.Empty<QmdLiteralOverride>());

        List<QmdComment> ordered = comments
            .Where(c => c is not null && !string.IsNullOrEmpty(c.Text) && c.Text.Trim().Length > 0)
            .OrderBy(c => c.Line)
            .ToList();

        foreach (QmdComment comment in ordered)
        {
            int expectedLine = Math.Clamp(comment.Line - 1, 0, Math.Max(0, lines.Count - 1));

            if (comment.Inline)
            {
                int target = FindBestLineForAnchor(lines, inserted, comment.CodeLine, expectedLine, literalGroups);
                if (target < 0 && CompactCode(comment.CodeLine ?? "").Length == 0)
                    target = Math.Clamp(expectedLine, 0, Math.Max(0, lines.Count - 1));

                if (target < 0)
                {
                    // Fall back to a standalone comment before the anchored code.
                    InsertOwnLineComment(lines, inserted, comment, expectedLine, literalGroups);
                    continue;
                }

                if (InlineCommentAlreadyPresent(lines, inserted, target, comment))
                    continue;

                string[] parts = NormalizeNewlines(comment.Text).Split('\n');
                string existingCode = SplitLineComment(lines[target], out string existingComment);
                string appended = existingCode.TrimEnd() + " " + parts[0];
                if (existingComment.Length > 0)
                    appended += " " + existingComment;
                lines[target] = appended;
                if (parts.Length > 1)
                {
                    for (int p = 1; p < parts.Length; p++)
                    {
                        lines.Insert(target + p, parts[p]);
                        inserted.Insert(target + p, true);
                    }
                }
            }
            else
            {
                InsertOwnLineComment(lines, inserted, comment, expectedLine, literalGroups);
            }
        }

        return JoinText(lines, newline, trailing);
    }

    private static bool InlineCommentAlreadyPresent(List<string> lines, List<bool> inserted, int target, QmdComment comment)
    {
        if (target < 0 || target >= lines.Count)
            return false;
        string[] parts = NormalizeNewlines(comment.Text).Split('\n');
        string first = parts[0].Trim();
        if (first.Length == 0 || !lines[target].Contains(first, StringComparison.Ordinal))
            return false;
        if (parts.Length == 1)
            return true;
        for (int p = 1; p < parts.Length; p++)
        {
            int idx = target + p;
            if (idx >= lines.Count || inserted[idx] || lines[idx].Trim() != parts[p].Trim())
                return false;
        }
        return true;
    }

    private static bool SequenceMatchesAt(List<string> lines, List<bool> inserted, int start, string[] parts)
    {
        if (start < 0 || start + parts.Length > lines.Count)
            return false;
        for (int p = 0; p < parts.Length; p++)
        {
            int idx = start + p;
            if (inserted[idx] || lines[idx].Trim() != parts[p].Trim())
                return false;
        }
        return true;
    }

    private static void InsertOwnLineComment(List<string> lines, List<bool> inserted, QmdComment comment,
        int expectedLine, List<LiteralGroup> literalGroups)
    {
        int insertionIndex;
        if (!string.IsNullOrEmpty(comment.NextCodeLine))
        {
            int idx = FindBestLineForAnchor(lines, inserted, comment.NextCodeLine, expectedLine, literalGroups);
            insertionIndex = idx >= 0 ? idx : Math.Clamp(expectedLine, 0, lines.Count);
        }
        else if (!string.IsNullOrEmpty(comment.PreviousCodeLine))
        {
            int idx = FindBestLineForAnchor(lines, inserted, comment.PreviousCodeLine, Math.Max(0, expectedLine - 1), literalGroups);
            insertionIndex = idx >= 0 ? idx + 1 : Math.Clamp(expectedLine, 0, lines.Count);
        }
        else
        {
            insertionIndex = Math.Clamp(expectedLine, 0, lines.Count);
        }

        string[] parts = NormalizeNewlines(comment.Text).Split('\n');
        // Avoid duplicating a comment that is already present immediately adjacent to the target
        // (for example when re-applying to project source). Lines inserted during this pass are
        // ignored so intentional duplicate comments are preserved.
        if (SequenceMatchesAt(lines, inserted, insertionIndex - parts.Length, parts))
            return;
        if (SequenceMatchesAt(lines, inserted, insertionIndex, parts))
            return;

        string indent = comment.Indent ?? "";
        for (int p = 0; p < parts.Length; p++)
        {
            string part = p == 0 ? indent + parts[p] : parts[p];
            lines.Insert(insertionIndex + p, part);
            inserted.Insert(insertionIndex + p, true);
        }
    }

    private static int FindBestLineForAnchor(List<string> lines, List<bool> inserted, string anchorCode,
        int expectedIndex, List<LiteralGroup> literalGroups)
    {
        string directCompact = CompactCode(anchorCode ?? "");
        int found = FindBestLine(lines, inserted, directCompact, expectedIndex);
        if (found >= 0)
            return found;

        string projected = ProjectAnchorCompact(anchorCode, expectedIndex + 1, literalGroups);
        if (!string.IsNullOrEmpty(projected) && projected != directCompact)
            found = FindBestLine(lines, inserted, projected, expectedIndex);
        return found;
    }

    private static string ProjectAnchorCompact(string anchorCode, int lineNumber, List<LiteralGroup> literalGroups)
    {
        if (string.IsNullOrEmpty(anchorCode) || literalGroups is null || literalGroups.Count == 0)
            return null;
        string anchorCompact = CompactCode(anchorCode);
        if (anchorCompact.Length == 0)
            return null;

        LiteralGroup best = null;
        int bestDistance = int.MaxValue;
        int expectedLine = Math.Max(1, lineNumber);
        foreach (LiteralGroup group in literalGroups)
        {
            if (CompactCode(group.AnchorCode) != anchorCompact)
                continue;
            int distance = Math.Abs(group.Line - expectedLine);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = group;
            }
        }
        if (best is null)
            return null;
        if (!TryBuildLiteralLineProjection(best.AnchorCode, best.Overrides, out string display, out _))
            return null;
        return CompactCode(display);
    }

    private static int FindBestLine(List<string> lines, List<bool> inserted, string targetCompact, int expectedIndex)
    {
        if (string.IsNullOrEmpty(targetCompact))
            return -1;
        int best = -1;
        int bestDistance = int.MaxValue;
        for (int i = 0; i < lines.Count; i++)
        {
            if (inserted is not null && inserted[i])
                continue;
            string code = CompactCode(StripCommentsFromLine(lines[i]));
            if (code != targetCompact)
                continue;
            int distance = Math.Abs(i - expectedIndex);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = i;
            }
        }
        return best;
    }

    public static List<int> FindTokenOccurrences(string text, string token)
    {
        List<int> result = new();
        if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(token))
            return result;

        int index = 0;
        while (index <= text.Length - token.Length)
        {
            int found = text.IndexOf(token, index, StringComparison.Ordinal);
            if (found < 0)
                break;
            bool leftOk = found == 0 || !IsTokenChar(text[found - 1]);
            int after = found + token.Length;
            bool rightOk = after >= text.Length || !IsTokenChar(text[after]);
            if (leftOk && rightOk)
                result.Add(found);
            index = found + Math.Max(1, token.Length);
        }
        return result;
    }

    public static bool ContainsToken(string text, string token)
    {
        if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(token))
            return false;
        return FindTokenOccurrences(text, token).Count > 0;
    }

    private static int PickOccurrenceIndex(List<int> occurrences, int column)
    {
        int best = 0;
        int bestDistance = int.MaxValue;
        for (int i = 0; i < occurrences.Count; i++)
        {
            int distance = Math.Abs(occurrences[i] - column);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = i;
            }
        }
        return best;
    }

    private static bool IsTokenChar(char c) => char.IsLetterOrDigit(c) || c == '_' || c == '.';
}
