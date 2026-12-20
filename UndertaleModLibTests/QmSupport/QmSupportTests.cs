using System;
using System.Linq;
using UndertaleModLib;
using UndertaleModLib.Models;
using UndertaleModLib.QmSupport;
using Xunit;

namespace UndertaleModLibTests.QmSupport;

public class QmSupportTests
{
    [Fact]
    public void CatalogContainsCoreApis()
    {
        Assert.Contains(QmSupportCatalog.QmDataFunctions, f => f.Name == "qm_vec_push");
        Assert.Contains(QmSupportCatalog.QmLuaFunctions, f => f.Name == "ql_obj_new");
        Assert.True(QmSupportCatalog.IsQmDataMethod("vec_push"));
        Assert.True(QmSupportCatalog.IsQmLuaMethod("obj_new"));
        Assert.NotEmpty(QmSupportCatalog.Snippets);
        Assert.All(QmSupportCatalog.All, f => Assert.NotNull(f.Parameters));
    }

    [Fact]
    public void SugarTransformsPathsAndNamespacesButSkipsStringsAndComments()
    {
        const string source =
            "// @.ignored\n" +
            "show_debug_message(\"@.literal\");\n" +
            "var p = @.player.hp;\n" +
            "var q = @['a.b'];\n" +
            "qm.vec_push(v, 1);\n" +
            "ql.obj_new(\"x\");\n";

        QmSugarTransformResult result = QmSugarProcessor.Transform(source);

        Assert.True(result.Changed);
        Assert.Contains("// @.ignored", result.Text);
        Assert.Contains("\"@.literal\"", result.Text);
        Assert.Contains("var p = \"@.player.hp\";", result.Text);
        Assert.Contains("var q = \"@['a.b']\";", result.Text);
        Assert.Contains("qm_vec_push(v, 1);", result.Text);
        Assert.Contains("ql_obj_new(\"x\");", result.Text);
        Assert.Equal(source.Split('\n').Length, result.Text.Split('\n').Length);

        int generatedIndex = result.Text.IndexOf("qm_vec_push", StringComparison.Ordinal);
        int originalIndex = source.IndexOf("qm.vec_push", StringComparison.Ordinal);
        Assert.Equal(originalIndex, result.MapOffset(generatedIndex));
    }

    [Fact]
    public void SugarLeavesUnknownNamespaceCallsUntouched()
    {
        const string source = "qm.not_a_real_method(1); ql.also_nope();";

        QmSugarTransformResult result = QmSugarProcessor.Transform(source);

        Assert.False(result.Changed);
        Assert.Equal(source, result.Text);
    }

    [Fact]
    public void AnalyzerWarnsAboutStepAllocationAndDynamicPath()
    {
        const string source =
            "ql_obj_new(\"bullet\");\n" +
            "var p = \"@.items[\" + string(i) + \"].hp\";\n" +
            "qm_read(doc, p);\n";

        System.Collections.Generic.IReadOnlyList<QmCodeIssue> issues =
            QmCodeAnalyzer.Analyze(source, "gml_Object_obj_Player_Step_0");

        Assert.Contains(issues, i => i.Message.Contains("Step", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(issues, i => i.Message.Contains("path", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void AnalyzerAllowsLiteralPathsAndNonStepAllocations()
    {
        const string source =
            "ql_obj_new(\"bullet\");\n" +
            "qm_read(doc, @.player.hp);\n";

        System.Collections.Generic.IReadOnlyList<QmCodeIssue> issues =
            QmCodeAnalyzer.Analyze(source, "gml_Object_obj_Player_Create_0");

        Assert.DoesNotContain(issues, i => i.Code == "QM_DYNAMIC_PATH");
    }

    [Fact]
    public void InstallerImportsWrappersAndCreatesPersistentBridge()
    {
        UndertaleData data = UndertaleData.CreateNew();
        data.Code.Add(new UndertaleCode { Name = data.Strings.MakeString("gml_Object_obj_Test_Step_0") });

        int mainThreadCalls = 0;
        QmInstallResult result = QmSupportInstaller.Install(data, new QmInstallOptions
        {
            IncludeQmData = true,
            IncludeQmLua = true,
            DeployWindowsDlls = false,
        }, action =>
        {
            mainThreadCalls++;
            action();
        });

        Assert.True(mainThreadCalls > 0);

        Assert.True(result.QmDataScripts > 0);
        Assert.True(result.QmLuaScripts > 0);
        UndertaleGameObject bridge = data.GameObjects.ByName("QmBridgeLayer");
        Assert.NotNull(bridge);
        Assert.True(bridge.Persistent);
        Assert.Contains(data.Code, c => c.Name.Content == "gml_Script_qm_init");
        Assert.Contains(data.Code, c => c.Name.Content == "gml_Script_ql_bridge_create");
        Assert.True(result.BridgeObjectCreated);
    }
}
