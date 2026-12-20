using System;
using System.Collections.Generic;

namespace UndertaleModLib.Qmd;

/// <summary>One display-only literal adjustment made in the code editor (for example a number shown as a resource name).</summary>
public sealed class QmdLiteralOverride
{
    public string Original { get; set; } = "";
    public string Replacement { get; set; } = "";
    public string AnchorLine { get; set; } = "";
    public int Line { get; set; }
    public int Column { get; set; }

    public QmdLiteralOverride Clone() => new()
    {
        Original = Original,
        Replacement = Replacement,
        AnchorLine = AnchorLine,
        Line = Line,
        Column = Column,
    };
}

/// <summary>A source comment preserved in the sidecar and re-attached to decompiled code.</summary>
public sealed class QmdComment
{
    public string Text { get; set; } = "";
    public bool Inline { get; set; }
    public int Line { get; set; }
    public string CodeLine { get; set; }
    public string PreviousCodeLine { get; set; }
    public string NextCodeLine { get; set; }
    public string Indent { get; set; } = "";

    public QmdComment Clone() => new()
    {
        Text = Text,
        Inline = Inline,
        Line = Line,
        CodeLine = CodeLine,
        PreviousCodeLine = PreviousCodeLine,
        NextCodeLine = NextCodeLine,
        Indent = Indent,
    };
}

/// <summary>Per-code text and adjustments stored in a QMD sidecar.</summary>
public sealed class QmdCodeRecord
{
    public string Name { get; set; } = "";
    public string BytecodeHash { get; set; }
    public string SourceText { get; set; }
    public List<QmdComment> Comments { get; set; } = new();
    public List<QmdLiteralOverride> LiteralOverrides { get; set; } = new();

    public QmdCodeRecord Clone() => new()
    {
        Name = Name,
        BytecodeHash = BytecodeHash,
        SourceText = SourceText,
        Comments = CloneList(Comments, c => c.Clone()),
        LiteralOverrides = CloneList(LiteralOverrides, o => o.Clone()),
    };

    internal static List<T> CloneList<T>(List<T> source, Func<T, T> clone)
    {
        if (source is null)
            return new List<T>();
        List<T> result = new(source.Count);
        foreach (T item in source)
        {
            if (item is not null)
                result.Add(clone(item));
        }
        return result;
    }
}

/// <summary>qmdata/qmlua related extension metadata saved in the QMD sidecar.</summary>
public sealed class QmdQmInfo
{
    public bool? EnableQmSugar { get; set; }
    public string CatalogFingerprint { get; set; }
    public bool QmDataInstalled { get; set; }
    public bool QmLuaInstalled { get; set; }
    public bool QmBridgeInstalled { get; set; }
    public List<string> QmDataScripts { get; set; } = new();
    public List<string> QmLuaScripts { get; set; } = new();
    public List<string> BridgeEventCodes { get; set; } = new();
    public Dictionary<string, string> Extensions { get; set; } = new(StringComparer.Ordinal);

    public bool HasContent =>
        EnableQmSugar.HasValue ||
        !string.IsNullOrEmpty(CatalogFingerprint) ||
        QmDataInstalled || QmLuaInstalled || QmBridgeInstalled ||
        (QmDataScripts?.Count ?? 0) > 0 ||
        (QmLuaScripts?.Count ?? 0) > 0 ||
        (BridgeEventCodes?.Count ?? 0) > 0 ||
        (Extensions?.Count ?? 0) > 0;

    public QmdQmInfo Clone() => new()
    {
        EnableQmSugar = EnableQmSugar,
        CatalogFingerprint = CatalogFingerprint,
        QmDataInstalled = QmDataInstalled,
        QmLuaInstalled = QmLuaInstalled,
        QmBridgeInstalled = QmBridgeInstalled,
        QmDataScripts = QmDataScripts is null ? new List<string>() : new List<string>(QmDataScripts),
        QmLuaScripts = QmLuaScripts is null ? new List<string>() : new List<string>(QmLuaScripts),
        BridgeEventCodes = BridgeEventCodes is null ? new List<string>() : new List<string>(BridgeEventCodes),
        Extensions = Extensions is null
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : new Dictionary<string, string>(Extensions, StringComparer.Ordinal),
    };
}

/// <summary>Root JSON model of a .qmd sidecar file.</summary>
public sealed class QmdFileModel
{
    public int FormatVersion { get; set; } = QmdSidecar.CurrentFormatVersion;
    public List<QmdCodeRecord> Codes { get; set; } = new();
    public QmdQmInfo Qm { get; set; } = new();
}
