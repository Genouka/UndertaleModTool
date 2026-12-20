using System;
using System.Collections.Generic;

namespace UndertaleModLib.QmSupport;

/// <summary>An optimization recommendation produced for qmdata/qmlua source code.</summary>
public sealed class QmCodeIssue
{
    public int Offset { get; }
    public int Length { get; }
    public string Message { get; }
    public string MessageZh { get; }
    public string Code { get; }
    public bool IsWarning { get; }

    public QmCodeIssue(int offset, int length, string message, string messageZh, string code, bool isWarning = true)
    {
        Offset = Math.Max(0, offset);
        Length = Math.Max(1, length);
        Message = message;
        MessageZh = messageZh ?? message;
        Code = code;
        IsWarning = isWarning;
    }
}

/// <summary>
/// Lightweight static checks that help callers use qmdata/qmlua high-performance objects efficiently:
/// <list type="bullet">
/// <item>detects concatenated paths passed to qmdata path APIs, which defeat the native parsed-path
/// template cache; use <c>@[?]</c> placeholders plus extra numeric arguments instead;</item>
/// <item>detects per-Step creation/destruction of qmlua objects and qmdata handles, which causes
/// native allocation churn; reuse pooled objects/handles and <c>qm_clear</c> instead.</item>
/// </list>
/// </summary>
public static class QmCodeAnalyzer
{
    private static readonly HashSet<string> PathFunctions = new(StringComparer.Ordinal)
    {
        "qm_read", "qm_read_type", "qm_write", "qm_write_create", "qm_exists", "qm_delete", "qm_bind",
        "qm_md_get", "qm_md_get_type", "qm_md_set", "qm_md_delete", "qm_md_exists",
    };

    private static readonly HashSet<string> AllocatingFunctions = new(StringComparer.Ordinal)
    {
        "ql_obj_new", "ql_obj_destroy",
        "qm_vec_new", "qm_stack_new", "qm_map_new", "qm_struct_new", "qm_md_new",
        "qm_json_parse", "qm_json_load", "qm_yaml_parse", "qm_yaml_load", "qm_xml_parse", "qm_xml_load",
    };

    public static IReadOnlyList<QmCodeIssue> Analyze(string source, string codeName = null)
    {
        if (string.IsNullOrEmpty(source))
            return Array.Empty<QmCodeIssue>();

        List<QmCodeIssue> issues = new();
        bool stepEvent = !string.IsNullOrEmpty(codeName) &&
            (codeName.IndexOf("_Step", StringComparison.OrdinalIgnoreCase) >= 0 ||
             codeName.IndexOf("Step_", StringComparison.OrdinalIgnoreCase) >= 0) &&
            codeName.IndexOf("BeginStep", StringComparison.OrdinalIgnoreCase) < 0;
        HashSet<string> dynamicStringVariables = CollectDynamicStringVariables(source);

        int i = 0;
        int len = source.Length;
        while (i < len)
        {
            char c = source[i];

            if (c == '/' && i + 1 < len && source[i + 1] == '/')
            {
                while (i < len && source[i] != '\n') i++;
                continue;
            }
            if (c == '/' && i + 1 < len && source[i + 1] == '*')
            {
                i += 2;
                while (i + 1 < len && !(source[i] == '*' && source[i + 1] == '/')) i++;
                i = Math.Min(len, i + 2);
                continue;
            }
            if (c == '"' || c == '\'' || c == '`')
            {
                i = SkipString(source, i);
                continue;
            }
            if (c == '@' && i + 1 < len && (source[i + 1] == '"' || source[i + 1] == '\''))
            {
                i = SkipString(source, i + 1);
                continue;
            }

            if (!IsWordStart(c))
            {
                i++;
                continue;
            }

            int wordStart = i;
            i++;
            while (i < len && IsWordPart(source[i])) i++;
            string word = source.Substring(wordStart, i - wordStart);

            // Sugar namespace call: qm.read(...) / ql.obj_new(...)
            if ((word == "qm" || word == "ql") && i < len && source[i] == '.' && i + 1 < len && IsWordStart(source[i + 1]))
            {
                int suffixStart = i + 1;
                int suffixEnd = suffixStart + 1;
                while (suffixEnd < len && IsWordPart(source[suffixEnd])) suffixEnd++;
                string suffix = source.Substring(suffixStart, suffixEnd - suffixStart);
                string fullName = word + "_" + suffix;
                if (suffixEnd < len && source[suffixEnd] == '(')
                {
                    AnalyzeCall(source, fullName, wordStart, suffixEnd, stepEvent, dynamicStringVariables, issues);
                    i = suffixEnd;
                    continue;
                }
            }
            else if (i < len && source[i] == '(')
            {
                AnalyzeCall(source, word, wordStart, i, stepEvent, dynamicStringVariables, issues);
            }
        }

        return issues;
    }

    private static void AnalyzeCall(string source, string name, int nameStart, int openParen,
        bool stepEvent, HashSet<string> dynamicStringVariables, List<QmCodeIssue> issues)
    {
        if (PathFunctions.Contains(name))
        {
            List<(int Start, int End)> args = SplitArguments(source, openParen);
            // Path/index argument is argument index 1 for all supported functions.
            if (args.Count > 1)
            {
                (int argStart, int argEnd) = args[1];
                string trimmedArg = source.Substring(argStart, argEnd - argStart).Trim();
                bool usesDynamicVariable = dynamicStringVariables.Count > 0 &&
                    dynamicStringVariables.Contains(trimmedArg);
                if (IsConcatenatedStringExpression(source, argStart, argEnd) || usesDynamicVariable)
                {
                    string suggestion = name.StartsWith("qm_md_", StringComparison.Ordinal)
                        ? "Build mdarray indices once and avoid string concatenation per cell access."
                        : "Use @[?] placeholders and extra numeric arguments (e.g. qm_read(doc, @.items[?].name, i)) so the native parsed-path cache is reused.";
                    string suggestionZh = name.StartsWith("qm_md_", StringComparison.Ordinal)
                        ? "多维数组下标请尽量预先拼接复用，避免每次访问都做字符串拼接。"
                        : "请使用 @[?] 占位符并追加数值参数（如 qm_read(doc, @.items[?].name, i)），以复用原生路径解析缓存。";
                    issues.Add(new QmCodeIssue(argStart, Math.Max(1, argEnd - argStart),
                        $"{name}: dynamic path/index expression defeats qmdata's path cache. {suggestion}",
                        $"{name}: 动态拼接路径/下标会使 qmdata 路径缓存失效。{suggestionZh}",
                        "QM_DYNAMIC_PATH"));
                }
            }
        }

        if (stepEvent && AllocatingFunctions.Contains(name))
        {
            bool isQl = name.StartsWith("ql_", StringComparison.Ordinal);
            issues.Add(new QmCodeIssue(nameStart, Math.Max(1, openParen - nameStart),
                $"High-performance object churn in a Step event: {name} allocates/frees native state every frame. {(isQl ? "Pool Lua objects and reuse them with ql_obj_set_*/ql_obj_call*." : "Reuse a persistent handle and clear it with qm_clear.")}",
                $"Step 事件中频繁创建/销毁高性能对象：{name} 每帧都会分配/释放原生状态。{(isQl ? "请使用对象池，通过 ql_obj_set_*/ql_obj_call* 复用。" : "请复用持久句柄，并用 qm_clear 清空。")}",
                "QM_STEP_ALLOCATION"));
        }
    }

    /// <summary>Splits call arguments between an opening '(' and its matching ')'.</summary>
    private static List<(int Start, int End)> SplitArguments(string source, int openParen)
    {
        List<(int Start, int End)> args = new();
        int i = openParen + 1;
        int argStart = i;
        int paren = 0, bracket = 0, brace = 0;
        int len = source.Length;
        bool any = false;

        while (i < len)
        {
            char c = source[i];
            if (c == '"' || c == '\'' || c == '`')
            {
                any = true;
                i = SkipString(source, i);
                continue;
            }
            if (c == '/' && i + 1 < len && source[i + 1] == '/')
            {
                any = true;
                while (i < len && source[i] != '\n') i++;
                continue;
            }
            if (c == '/' && i + 1 < len && source[i + 1] == '*')
            {
                any = true;
                i += 2;
                while (i + 1 < len && !(source[i] == '*' && source[i + 1] == '/')) i++;
                i = Math.Min(len, i + 2);
                continue;
            }
            if (c == '(') { paren++; any = true; i++; continue; }
            if (c == ')')
            {
                if (paren == 0 && bracket == 0 && brace == 0)
                {
                    if (any)
                        args.Add((argStart, i));
                    break;
                }
                paren--;
                any = true;
                i++;
                continue;
            }
            if (c == '[') { bracket++; any = true; i++; continue; }
            if (c == ']') { bracket = Math.Max(0, bracket - 1); any = true; i++; continue; }
            if (c == '{') { brace++; any = true; i++; continue; }
            if (c == '}') { brace = Math.Max(0, brace - 1); any = true; i++; continue; }
            if (c == ',' && paren == 0 && bracket == 0 && brace == 0)
            {
                args.Add((argStart, i));
                i++;
                argStart = i;
                any = false;
                continue;
            }
            if (!char.IsWhiteSpace(c))
                any = true;
            i++;
        }
        return args;
    }

    /// <summary>
    /// Collects local/global variables assigned from string concatenations in this code entry, so
    /// passing <c>p</c> to <c>qm_read(doc, p)</c> is still diagnosed even when the concatenation
    /// happened on an earlier line.
    /// </summary>
    private static HashSet<string> CollectDynamicStringVariables(string source)
    {
        HashSet<string> result = new(StringComparer.Ordinal);
        int i = 0;
        int len = source.Length;
        while (i < len)
        {
            char c = source[i];
            if (c == '/' && i + 1 < len && source[i + 1] == '/')
            {
                while (i < len && source[i] != '\n') i++;
                continue;
            }
            if (c == '/' && i + 1 < len && source[i + 1] == '*')
            {
                i += 2;
                while (i + 1 < len && !(source[i] == '*' && source[i + 1] == '/')) i++;
                i = Math.Min(len, i + 2);
                continue;
            }
            if (c == '"' || c == '\'' || c == '`')
            {
                i = SkipString(source, i);
                continue;
            }
            if (!IsWordStart(c))
            {
                i++;
                continue;
            }

            int wordStart = i;
            i++;
            while (i < len && IsWordPart(source[i])) i++;
            int afterWord = i;
            while (afterWord < len && (source[afterWord] == ' ' || source[afterWord] == '\t')) afterWord++;
            if (afterWord >= len || source[afterWord] != '=')
                continue;
            if (afterWord + 1 < len && (source[afterWord + 1] == '=' || source[afterWord + 1] == '>'))
                continue;

            // Avoid property assignments (`a.b = ...`) and comparisons; only plain variable targets.
            int previous = wordStart - 1;
            while (previous >= 0 && char.IsWhiteSpace(source[previous])) previous--;
            if (previous >= 0 && source[previous] == '.')
                continue;

            int rhsStart = afterWord + 1;
            int rhsEnd = rhsStart;
            int paren = 0, bracket = 0, brace = 0;
            while (rhsEnd < len)
            {
                char rc = source[rhsEnd];
                if (rc == '"' || rc == '\'' || rc == '`')
                {
                    rhsEnd = Math.Min(len, SkipString(source, rhsEnd));
                    continue;
                }
                if (rc == '(') paren++;
                else if (rc == ')') paren = Math.Max(0, paren - 1);
                else if (rc == '[') bracket++;
                else if (rc == ']') bracket = Math.Max(0, bracket - 1);
                else if (rc == '{') brace++;
                else if (rc == '}') brace = Math.Max(0, brace - 1);
                else if (paren == 0 && bracket == 0 && brace == 0 && (rc == ';' || rc == '\n' || rc == '\r'))
                    break;
                rhsEnd++;
            }

            bool dynamicAssignment = IsConcatenatedStringExpression(source, rhsStart, rhsEnd);
            if (dynamicAssignment)
                result.Add(source.Substring(wordStart, afterWord - wordStart).TrimEnd());
            i = Math.Max(afterWord + 1, rhsEnd);
        }
        return result;
    }

    private static bool IsConcatenatedStringExpression(string source, int start, int end)
    {
        bool hasString = false;
        int paren = 0, bracket = 0, brace = 0;
        int i = start;
        while (i < end)
        {
            char c = source[i];
            if (c == '"' || c == '\'' || c == '`')
            {
                hasString = true;
                i = Math.Min(end, SkipString(source, i));
                continue;
            }
            if (c == '(') paren++;
            else if (c == ')') paren = Math.Max(0, paren - 1);
            else if (c == '[') bracket++;
            else if (c == ']') bracket = Math.Max(0, bracket - 1);
            else if (c == '{') brace++;
            else if (c == '}') brace = Math.Max(0, brace - 1);
            else if (c == '+' && paren == 0 && bracket == 0 && brace == 0 && hasString)
                return true;
            i++;
        }
        return false;
    }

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

    private static bool IsWordStart(char c) => char.IsLetter(c) || c == '_';
    private static bool IsWordPart(char c) => char.IsLetterOrDigit(c) || c == '_';
}
