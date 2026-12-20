using System;
using System.IO;
using System.Linq;
using UndertaleModLib;
using UndertaleModLib.Models;
using UndertaleModLib.Qmd;
using Xunit;

namespace UndertaleModLibTests.Qmd;

public class QmdTests
{
    private const string CodeName = "gml_Script_Test";

    [Fact]
    public void ResourceNameAdjustmentSurvivesCompileAndFreshDecompile()
    {
        QmdContext context = new();
        const string canonical = "instance = obj_foo;";
        int column = canonical.IndexOf("obj_foo", StringComparison.Ordinal);

        context.RecordLiteralAdjustment(CodeName, 1, column, canonical, "obj_foo", "1", "obj_bar");

        Assert.Equal("instance = obj_bar;", context.MergeDecompiled(CodeName, "hash1", canonical));
        context.RecordCompiledSource(CodeName, "hash2", "instance = obj_bar;");

        Assert.True(context.TryGetCode(CodeName, out QmdCodeRecord record));
        QmdLiteralOverride kept = Assert.Single(record.LiteralOverrides);
        Assert.Equal("obj_foo", kept.Original);
        Assert.Equal("obj_bar", kept.Replacement);
        Assert.Equal("instance = obj_foo;", kept.AnchorLine);
        Assert.Null(record.SourceText);
        Assert.Equal("instance = obj_bar;", context.MergeDecompiled(CodeName, "hash2", canonical));

        context.RecordCompiledSource(CodeName, "hash3", canonical);
        Assert.True(context.TryGetCode(CodeName, out record));
        Assert.Empty(record.LiteralOverrides);
        Assert.Equal(canonical, context.MergeDecompiled(CodeName, "hash3", canonical));
    }

    [Fact]
    public void NumericAdjustmentIsRemovedOnlyWhenCompiledSourceRevertsIt()
    {
        QmdContext context = new();
        const string canonical = "speed = 4;";

        context.RecordLiteralAdjustment(CodeName, 1, 8, canonical, "4", "4", "7");
        Assert.Equal("speed = 7;", context.MergeDecompiled(CodeName, "h1", canonical));

        context.RecordCompiledSource(CodeName, "h2", "speed = 7;");
        Assert.Equal("speed = 7;", context.MergeDecompiled(CodeName, "h2", canonical));
        Assert.True(context.TryGetCode(CodeName, out QmdCodeRecord record));
        Assert.Single(record.LiteralOverrides);

        context.RecordCompiledSource(CodeName, "h3", canonical);
        Assert.True(context.TryGetCode(CodeName, out record));
        Assert.Empty(record.LiteralOverrides);
        Assert.Equal(canonical, context.MergeDecompiled(CodeName, "h3", canonical));
    }

    [Fact]
    public void MultipleAdjustmentsOnOneLineKeepOnlyStillCompiledOverrides()
    {
        QmdContext context = new();
        const string canonical = "move(2, 3);";

        context.RecordLiteralAdjustment(CodeName, 1, 5, canonical, "2", "2", "5");
        string afterFirst = "move(5, 3);";
        context.RecordLiteralAdjustment(CodeName, 1, 8, afterFirst, "3", "3", "8");

        Assert.Equal("move(5, 8);", context.MergeDecompiled(CodeName, "h1", canonical));

        context.RecordCompiledSource(CodeName, "h2", "move(5, 3);");
        Assert.True(context.TryGetCode(CodeName, out QmdCodeRecord record));
        QmdLiteralOverride kept = Assert.Single(record.LiteralOverrides);
        Assert.Equal("2", kept.Original);
        Assert.Equal("5", kept.Replacement);
        Assert.Equal("move(2, 3);", kept.AnchorLine);

        Assert.Equal("move(5, 3);", context.MergeDecompiled(CodeName, "h2", canonical));
    }

    [Fact]
    public void DuplicateTokensUseColumnToSelectOccurrence()
    {
        QmdContext context = new();
        const string canonical = "x = 1 + 1;";
        int second = canonical.LastIndexOf('1');

        context.RecordLiteralAdjustment(CodeName, 1, second, canonical, "1", "1", "2");
        Assert.Equal("x = 1 + 2;", context.MergeDecompiled(CodeName, "h1", canonical));

        context.RecordCompiledSource(CodeName, "h2", "x = 1 + 2;");
        Assert.Equal("x = 1 + 2;", context.MergeDecompiled(CodeName, "h2", canonical));
    }

    [Fact]
    public void ClickingOverriddenTokenUpdatesOrRevertsIt()
    {
        QmdContext context = new();
        const string canonical = "x = 4;";

        context.RecordLiteralAdjustment(CodeName, 1, 4, canonical, "4", "4", "5");
        string adjusted = context.MergeDecompiled(CodeName, "h1", canonical);
        Assert.Equal("x = 5;", adjusted);

        context.RecordLiteralAdjustment(CodeName, 1, 4, adjusted, "5", "5", "9");
        Assert.Equal("x = 9;", context.MergeDecompiled(CodeName, "h2", canonical));

        string adjusted2 = context.MergeDecompiled(CodeName, "h3", canonical);
        context.RecordLiteralAdjustment(CodeName, 1, 4, adjusted2, "9", "9", "4");
        Assert.True(context.TryGetCode(CodeName, out QmdCodeRecord record));
        Assert.Empty(record.LiteralOverrides);
        Assert.Equal(canonical, context.MergeDecompiled(CodeName, "h4", canonical));
    }

    [Fact]
    public void CommentsRoundTripAndApplyIdempotently()
    {
        const string source =
            "var a = 1; // one\n" +
            "/*\n" +
            "multi\n" +
            "*/\n" +
            "var b = 2;\n" +
            "var c = 3; /* inline1 */ // line\n";
        const string canonical = "var a = 1;\nvar b = 2;\nvar c = 3;\n";

        System.Collections.Generic.List<QmdComment> comments = QmdMerger.ExtractComments(source);
        Assert.Contains(comments, c => c.Inline && c.Text.Contains("// one"));
        Assert.Contains(comments, c => c.Inline && c.Text.Contains("/* inline1 */"));
        Assert.Contains(comments, c => c.Inline && c.Text.Contains("// line"));
        Assert.Contains(comments, c => !c.Inline && c.Text.Contains("multi"));

        string merged = QmdMerger.ApplyComments(canonical, comments);
        Assert.Contains("// one", merged);
        Assert.Contains("multi", merged);
        Assert.Contains("/* inline1 */", merged);
        Assert.Contains("// line", merged);
        Assert.Equal(merged, QmdMerger.ApplyComments(merged, comments));

        string mergedAgain = QmdMerger.ApplyComments(canonical, QmdMerger.ExtractComments(merged));
        Assert.Equal(merged, mergedAgain);
    }

    [Fact]
    public void CanonicalCommentAnchorStillMatchesAfterLiteralAdjustment()
    {
        QmdContext context = new();
        QmdComment comment = new()
        {
            Text = "// keep",
            Inline = true,
            Line = 1,
            CodeLine = "speed = 4;",
            Indent = "",
        };

        context.RecordLiteralAdjustment(CodeName, 1, 8, "speed = 4; // keep", "4", "4", "7");
        context.RecordCompiledSource(CodeName, "h1", "speed = 7; // keep");
        Assert.True(context.TryGetCode(CodeName, out QmdCodeRecord record));
        Assert.Single(record.LiteralOverrides);
        Assert.Single(record.Comments);

        string merged = context.MergeDecompiled(CodeName, "h1", "speed = 4;");
        Assert.Equal("speed = 7; // keep", merged);

        // Even if the stored comment still uses the canonical pre-override anchor, matching
        // must follow the display line produced by the literal override.
        string legacyMerged = QmdMerger.ApplyComments(
            QmdMerger.ApplyLiteralOverrides("speed = 4;", record.LiteralOverrides),
            new[] { comment },
            record.LiteralOverrides);
        Assert.Equal("speed = 7; // keep", legacyMerged);
    }

    [Fact]
    public void MultipleOverridesPreserveInlineCommentOnSameLine()
    {
        QmdContext context = new();
        const string canonical = "move(2, 3); // keep";
        context.RecordLiteralAdjustment(CodeName, 1, 5, canonical, "2", "2", "10");
        string afterFirst = "move(10, 3); // keep";
        context.RecordLiteralAdjustment(CodeName, 1, 9, afterFirst, "3", "3", "30");
        context.RecordCompiledSource(CodeName, "h1", "move(10, 30); // keep");

        string merged = context.MergeDecompiled(CodeName, "h1", "move(2, 3);");
        Assert.Equal("move(10, 30); // keep", merged);
    }

    [Fact]
    public void SidecarRoundTripsCodesAndQmInfoThroughGzip()
    {
        string root = Path.Combine(Path.GetTempPath(), "utmt-qmd-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string dataPath = Path.Combine(root, "data.win");
            File.WriteAllBytes(dataPath, new byte[] { 1, 2, 3 });

            UndertaleData data = UndertaleData.CreateNew();
            data.ToolInfo.Qmd.RecordLiteralAdjustment(CodeName, 1, 4, "x = 4; // c", "4", "4", "9");
            data.ToolInfo.Qmd.RecordCompiledSource(CodeName, "hash", "x = 9; // c");
            QmdSidecar.Save(data, dataPath, enableQmSugar: true);

            string sidecarPath = QmdSidecar.GetSidecarPath(dataPath);
            Assert.True(File.Exists(sidecarPath));
            byte[] raw = File.ReadAllBytes(sidecarPath);
            Assert.True(raw.Length > 2 && raw[0] == 0x1F && raw[1] == 0x8B);

            UndertaleData reloaded = UndertaleData.CreateNew();
            Assert.True(QmdSidecar.TryLoad(reloaded, dataPath, out string error));
            Assert.Null(error);
            Assert.True(reloaded.ToolInfo.Qmd.Qm.EnableQmSugar);
            Assert.True(reloaded.ToolInfo.Qmd.TryGetCode(CodeName, out QmdCodeRecord record));
            Assert.Single(record.LiteralOverrides);
            Assert.Single(record.Comments);
            Assert.Equal("x = 9; // c", reloaded.ToolInfo.Qmd.MergeDecompiled(CodeName, "hash", "x = 4;"));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void InvalidSidecarDoesNotBlockAndReportsError()
    {
        string root = Path.Combine(Path.GetTempPath(), "utmt-qmd-bad-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string dataPath = Path.Combine(root, "data.win");
            string sidecarPath = QmdSidecar.GetSidecarPath(dataPath);
            UndertaleData data = UndertaleData.CreateNew();

            Assert.False(QmdSidecar.TryLoad(data, dataPath, out string missingError));
            Assert.Null(missingError);

            File.WriteAllText(sidecarPath, "not a qmd file");
            Assert.False(QmdSidecar.TryLoad(data, dataPath, out string badError));
            Assert.NotNull(badError);
            Assert.False(data.ToolInfo.Qmd.HasContent);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void FingerprintIgnoresBlobOffsetAndTracksBytecodeChanges()
    {
        UndertaleData data = UndertaleData.CreateNew();
        UndertaleCode code = new() { Name = data.Strings.MakeString("gml_Object_obj_Test_Create_0") };
        data.Code.Add(code);

        string original = QmdBytecodeFingerprint.Compute(data, code);
        Assert.NotEmpty(original);

        code.Offset = 4096;
        code.Length = 123;
        Assert.Equal(original, QmdBytecodeFingerprint.Compute(data, code));

        code.Instructions.Add(new UndertaleInstruction
        {
            Kind = UndertaleInstruction.Opcode.PushI,
            ValueShort = 1,
        });
        string withInstruction = QmdBytecodeFingerprint.Compute(data, code);
        Assert.NotEqual(original, withInstruction);

        code.Instructions[0].ValueShort = 2;
        Assert.NotEqual(withInstruction, QmdBytecodeFingerprint.Compute(data, code));
    }

    [Fact]
    public void QmMetadataRefreshesAndPreservesExtensions()
    {
        string root = Path.Combine(Path.GetTempPath(), "utmt-qmd-qm-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string dataPath = Path.Combine(root, "data.win");
            UndertaleData data = UndertaleData.CreateNew();
            data.Code.Add(new() { Name = data.Strings.MakeString("gml_Script_qm_data") });
            data.Code.Add(new() { Name = data.Strings.MakeString("gml_Script_ql_lua") });
            data.Code.Add(new() { Name = data.Strings.MakeString("gml_Object_QmBridgeLayer_Create_0") });

            QmdFileModel file = new()
            {
                Qm = new QmdQmInfo
                {
                    EnableQmSugar = true,
                    Extensions = new()
                    {
                        ["qmdata.version"] = "1.2.3",
                        ["qmlua.bridge"] = "true",
                    },
                },
            };
            File.WriteAllBytes(QmdSidecar.GetSidecarPath(dataPath), QmdSidecar.SerializeFile(file));

            Assert.True(QmdSidecar.TryLoad(data, dataPath, out string error), error);
            Assert.Equal("1.2.3", data.ToolInfo.Qmd.Qm.Extensions["qmdata.version"]);
            Assert.Equal("true", data.ToolInfo.Qmd.Qm.Extensions["qmlua.bridge"]);

            QmdSidecar.Save(data, dataPath, enableQmSugar: null);

            UndertaleData reloaded = UndertaleData.CreateNew();
            Assert.True(QmdSidecar.TryLoad(reloaded, dataPath, out error), error);
            QmdQmInfo info = reloaded.ToolInfo.Qmd.Qm;
            Assert.True(info.EnableQmSugar);
            Assert.Equal("1.2.3", info.Extensions["qmdata.version"]);
            Assert.Equal("true", info.Extensions["qmlua.bridge"]);
            Assert.NotNull(info.CatalogFingerprint);
            Assert.True(info.QmDataInstalled);
            Assert.True(info.QmLuaInstalled);
            Assert.True(info.QmBridgeInstalled);
            Assert.Equal(new[] { "gml_Script_qm_data" }, info.QmDataScripts);
            Assert.Equal(new[] { "gml_Script_ql_lua" }, info.QmLuaScripts);

            data.ToolInfo.Qmd.RefreshQmInfo(data, false);
            info = data.ToolInfo.Qmd.Qm;
            Assert.False(info.EnableQmSugar);
            Assert.True(info.QmDataInstalled);
            Assert.True(info.QmLuaInstalled);
            Assert.True(info.QmBridgeInstalled);
            Assert.Equal(new[] { "gml_Script_qm_data" }, info.QmDataScripts);
            Assert.Equal(new[] { "gml_Script_ql_lua" }, info.QmLuaScripts);
            Assert.Equal(new[] { "gml_Object_QmBridgeLayer_Create_0" }, info.BridgeEventCodes);
            Assert.Equal("1.2.3", info.Extensions["qmdata.version"]);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}
