using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using UndertaleModLib.Models;
using UndertaleModLib.QmSupport;

namespace UndertaleModLib.Qmd;

/// <summary>Runtime QMD state attached to an <see cref="UndertaleData"/> through ToolInfo.</summary>
public sealed class QmdContext
{
    private readonly object _lock = new();
    private readonly Dictionary<string, QmdCodeRecord> _codes = new(StringComparer.Ordinal);

    public QmdQmInfo Qm { get; private set; } = new();

    public bool HasContent
    {
        get
        {
            lock (_lock)
                return _codes.Count > 0 || Qm.HasContent;
        }
    }

    public bool TryGetCode(string codeName, out QmdCodeRecord record)
    {
        lock (_lock)
        {
            if (_codes.TryGetValue(codeName ?? "", out QmdCodeRecord found))
            {
                record = found.Clone();
                return true;
            }
        }
        record = null;
        return false;
    }

    public bool TryGetExactText(string codeName, string bytecodeHash, out string sourceText)
    {
        lock (_lock)
        {
            if (!string.IsNullOrEmpty(bytecodeHash) &&
                _codes.TryGetValue(codeName ?? "", out QmdCodeRecord record) &&
                record.SourceText is not null &&
                string.Equals(record.BytecodeHash, bytecodeHash, StringComparison.Ordinal))
            {
                sourceText = record.SourceText;
                return true;
            }
        }
        sourceText = null;
        return false;
    }

    /// <summary>
    /// Applies stored literal overrides and comments to freshly decompiled (or project) source,
    /// then stores the merged text and current bytecode hash so unchanged bytecode can skip
    /// decompilation next time.
    /// </summary>
    public string MergeDecompiled(string codeName, string bytecodeHash, string baseText)
    {
        codeName ??= "";
        baseText ??= "";
        lock (_lock)
        {
            if (!_codes.TryGetValue(codeName, out QmdCodeRecord record))
            {
                record = new QmdCodeRecord { Name = codeName };
                _codes[codeName] = record;
            }

            string merged = QmdMerger.ApplyLiteralOverrides(baseText, record.LiteralOverrides);
            merged = QmdMerger.ApplyComments(merged, record.Comments, record.LiteralOverrides);

            record.BytecodeHash = bytecodeHash;
            record.SourceText = merged;
            record.Comments = QmdMerger.ExtractComments(merged);
            if (string.IsNullOrEmpty(record.Name))
                record.Name = codeName;
            return merged;
        }
    }

    /// <summary>
    /// Records that <paramref name="sourceText"/> was just compiled. Comments are extracted and
    /// the cached decompiled text is invalidated so the next decompile uses canonical formatting
    /// and then re-applies the preserved comments and literal overrides.
    /// </summary>
    public void RecordCompiledSource(string codeName, string bytecodeHash, string sourceText)
    {
        codeName ??= "";
        sourceText ??= "";
        lock (_lock)
        {
            if (!_codes.TryGetValue(codeName, out QmdCodeRecord record))
            {
                record = new QmdCodeRecord { Name = codeName };
                _codes[codeName] = record;
            }

            record.BytecodeHash = bytecodeHash;
            record.SourceText = null;
            record.Comments = QmdMerger.ExtractComments(sourceText);
            record.LiteralOverrides = QmdMerger.FilterPresentOverrides(sourceText, record.LiteralOverrides);
        }
    }

    /// <summary>
    /// Records a context-menu literal adjustment. <paramref name="lineText"/> is the line before
    /// the replacement, <paramref name="oldText"/> is the token currently shown there (numeric
    /// literal or canonical resource name), and <paramref name="originalText"/> is the underlying
    /// numeric value supplied by resource menus. The canonical anchor is always built from
    /// <paramref name="oldText"/> so resource names remain canonical anchors.
    /// </summary>
    public void RecordLiteralAdjustment(string codeName, int lineNumber, int column, string lineText,
        string oldText, string originalText, string replacementText)
    {
        if (string.IsNullOrEmpty(oldText) || string.IsNullOrEmpty(replacementText))
            return;

        codeName ??= "";
        lock (_lock)
        {
            if (!_codes.TryGetValue(codeName, out QmdCodeRecord record))
            {
                record = new QmdCodeRecord { Name = codeName };
                _codes[codeName] = record;
            }

            QmdMerger.RecordLiteralAdjustment(record.LiteralOverrides, lineNumber, column, lineText,
                oldText, originalText, replacementText);
        }
    }

    public void RefreshQmInfo(UndertaleData data, bool? enableQmSugar)
    {
        Dictionary<string, string> extensions;
        lock (_lock)
        {
            extensions = Qm?.Extensions is null
                ? new Dictionary<string, string>(StringComparer.Ordinal)
                : new Dictionary<string, string>(Qm.Extensions, StringComparer.Ordinal);
            bool? effectiveSugar = enableQmSugar ?? Qm?.EnableQmSugar;
            Qm = QmdMetadata.BuildQmInfo(data, effectiveSugar, extensions);
        }
    }

    internal QmdFileModel Snapshot()
    {
        lock (_lock)
        {
            QmdFileModel file = new()
            {
                FormatVersion = QmdSidecar.CurrentFormatVersion,
                Qm = Qm?.Clone() ?? new QmdQmInfo(),
            };
            foreach (KeyValuePair<string, QmdCodeRecord> pair in _codes.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                QmdCodeRecord clone = pair.Value.Clone();
                clone.Name = pair.Key;
                clone.Comments ??= new List<QmdComment>();
                clone.LiteralOverrides ??= new List<QmdLiteralOverride>();
                file.Codes.Add(clone);
            }
            return file;
        }
    }

    internal void LoadFrom(QmdFileModel file)
    {
        lock (_lock)
        {
            _codes.Clear();
            Qm = file?.Qm?.Clone() ?? new QmdQmInfo();
            foreach (QmdCodeRecord record in file?.Codes ?? new List<QmdCodeRecord>())
            {
                if (record is null)
                    continue;
                string name = record.Name ?? "";
                if (name.Length == 0)
                    continue;
                QmdCodeRecord clone = record.Clone();
                clone.Name = name;
                clone.Comments ??= new List<QmdComment>();
                clone.LiteralOverrides ??= new List<QmdLiteralOverride>();
                _codes[name] = clone;
            }
        }
    }
}

public static class QmdMetadata
{
    private static readonly object FingerprintLock = new();
    private static string _catalogFingerprint;

    public static string CatalogFingerprint
    {
        get
        {
            lock (FingerprintLock)
            {
                if (_catalogFingerprint is not null)
                    return _catalogFingerprint;

                using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                foreach (string resource in QmSupportInstaller.GetGmlResources())
                {
                    string text;
                    try
                    {
                        text = QmSupportInstaller.ReadResourceText(resource);
                    }
                    catch
                    {
                        text = "";
                    }
                    hash.AppendData(Encoding.UTF8.GetBytes(resource));
                    hash.AppendData(new byte[] { 0 });
                    hash.AppendData(Encoding.UTF8.GetBytes(text));
                    hash.AppendData(new byte[] { 0 });
                }
                foreach (QmFunctionInfo fn in QmSupportCatalog.All)
                {
                    hash.AppendData(Encoding.UTF8.GetBytes(fn.Name));
                    hash.AppendData(new byte[] { 0 });
                }
                _catalogFingerprint = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
                return _catalogFingerprint;
            }
        }
    }

    public static QmdQmInfo BuildQmInfo(UndertaleData data, bool? enableQmSugar,
        Dictionary<string, string> extensions = null)
    {
        QmdQmInfo info = new()
        {
            EnableQmSugar = enableQmSugar,
            CatalogFingerprint = CatalogFingerprint,
            Extensions = extensions is null
                ? new Dictionary<string, string>(StringComparer.Ordinal)
                : new Dictionary<string, string>(extensions, StringComparer.Ordinal),
        };

        if (data is null)
            return info;

        List<string> qmScripts = new();
        List<string> qlScripts = new();
        List<string> bridgeEvents = new();

        if (data.Code is not null)
        {
            foreach (UndertaleCode code in data.Code)
            {
                string name = code?.Name?.Content;
                if (string.IsNullOrEmpty(name))
                    continue;
                if (name.StartsWith("gml_Script_qm_", StringComparison.Ordinal))
                    qmScripts.Add(name);
                else if (name.StartsWith("gml_Script_ql_", StringComparison.Ordinal))
                    qlScripts.Add(name);
                else if (name.StartsWith("gml_Object_QmBridgeLayer_", StringComparison.Ordinal))
                    bridgeEvents.Add(name);
            }
        }

        qmScripts.Sort(StringComparer.Ordinal);
        qlScripts.Sort(StringComparer.Ordinal);
        bridgeEvents.Sort(StringComparer.Ordinal);

        info.QmDataScripts = qmScripts;
        info.QmLuaScripts = qlScripts;
        info.QmDataInstalled = qmScripts.Count > 0;
        info.QmLuaInstalled = qlScripts.Count > 0;

        bool bridge = false;
        try
        {
            bridge = data.GameObjects?.ByName("QmBridgeLayer") is not null;
        }
        catch
        {
            bridge = false;
        }
        info.QmBridgeInstalled = bridge || bridgeEvents.Count > 0;
        info.BridgeEventCodes = bridgeEvents;
        return info;
    }
}
