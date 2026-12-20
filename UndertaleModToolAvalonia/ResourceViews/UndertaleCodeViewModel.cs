using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Avalonia.Input;
using Avalonia.Threading;
using AvaloniaEdit.Document;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.DependencyInjection;
using UndertaleModLib;
using UndertaleModLib.Compiler;
using UndertaleModLib.Decompiler;
using UndertaleModLib.Models;
using UndertaleModTool.Localization;

namespace UndertaleModToolAvalonia;

public partial class UndertaleCodeViewModel : ObservableObject, IUndertaleResourceViewModel
{
    public enum Tab
    {
        GML = 0,
        ASM = 1,
    }

    public enum TabState
    {
        Ok,
        NeedsCompile,
        NeedsDecompile,
        Error,
    }

    public MainViewModel MainVM;
    public UndertaleResource Resource => Code;
    public UndertaleCode Code { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCompiled))]
    public partial Tab SelectedTab { get; set; }

    [ObservableProperty]
    public partial (Tab Tab, int Line, int Column)? LastGoToLocation { get; set; } = null;

    [ObservableProperty]
    public partial TextDocument? GMLTextDocument { get; set; }

    [ObservableProperty]
    public partial TextDocument? ASMTextDocument { get; set; }

    [ObservableProperty]
    public partial bool IsCodeProcessing { get; set; } = false;

    public bool IsCompiled
    {
        get
        {
            return SelectedTab switch
            {
                Tab.GML => GMLTabState,
                Tab.ASM => ASMTabState,
                _ => throw new NotImplementedException(),
            } is TabState.Ok;
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCompiled))]
    public partial TabState GMLTabState { get; set; } = TabState.NeedsDecompile;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCompiled))]
    public partial TabState ASMTabState { get; set; } = TabState.NeedsDecompile;

    public bool GMLFocused = false;
    public bool ASMFocused = false;

    // TODO: Not use static
    static Dictionary<string, string>? localizationData = null;
    static readonly Regex gettextRegex = new("""scr_gettext\(\"(.*?)\"(?:\s*,[^)]*)?\)(?!(.*?\/\/.*?$))""", RegexOptions.Compiled);
    static readonly Regex getlangRegex = new("""scr_84_get_lang_string\(\"(.*?)\"\)""", RegexOptions.Compiled);
    static readonly Regex textdataRegex = new("""^ds_map_add\(global\.text_data_en, "(.*?)", ["'](.*)["']\)""", RegexOptions.Compiled);

    ILoaderWindow? loaderWindow;
    IInputElement? lastFocusedElement;

    readonly TaskQueue taskQueue = new();
    readonly TaskCompletionSource gmlReady = new();
    readonly TaskCompletionSource asmReady = new();

    public UndertaleCodeViewModel(UndertaleCode code, IServiceProvider serviceProvider)
    {
        MainVM = serviceProvider.GetRequiredService<MainViewModel>();

        Code = code;

        taskQueue.Add(() => gmlReady.Task);
        taskQueue.Add(() => asmReady.Task);
    }

    async Task<bool> ITabContent.OnSave()
    {
        return await DoCodeProcess(async () =>
        {
            if (GetTabState(SelectedTab) is TabState.NeedsCompile)
            {
                await CompileFromTab(SelectedTab);

                if (GetTabState(SelectedTab) is TabState.Error)
                {
                    return false;
                }

                if (GetTabState(SelectedTab) is TabState.NeedsDecompile)
                {
                    await DecompileToTab(SelectedTab);
                }
            }

            return true;
        });
    }

    public void CompileAndDecompileCurrent() => CompileAndDecompileTab(SelectedTab, force: true);

    public void CompileAndDecompileGML() => CompileAndDecompileTab(Tab.GML, force: true);

    public void CompileAndDecompileASM() => CompileAndDecompileTab(Tab.ASM, force: true);

    public void GoToLocation(Tab tab, int lineNumber, int columnNumber)
    {
        LastGoToLocation = (tab, lineNumber, columnNumber);
    }

    public async void CompileAndDecompileTab(Tab tab, bool force = false)
    {
        await DoCodeProcess(async () =>
        {
            if (force || (GetTabState(tab) is TabState.NeedsCompile or TabState.Error))
            {
                await CompileFromTab(tab);
            }

            if (GetTabState(tab) is TabState.NeedsDecompile)
            {
                await DecompileToTab(tab);
            }
        });
    }

    public async Task DecompileCurrent()
    {
        await DoCodeProcess(async () =>
        {
            if (GetTabState(SelectedTab) is TabState.NeedsDecompile)
            {
                await DecompileToTab(SelectedTab);
            }
        });
    }

    async partial void OnGMLTextDocumentChanged(TextDocument? value)
    {
        if (value is null)
            return;

        gmlReady.TrySetResult();
    }

    async partial void OnASMTextDocumentChanged(TextDocument? value)
    {
        if (value is null)
            return;

        asmReady.TrySetResult();
    }

    async partial void OnSelectedTabChanged(Tab oldValue, Tab newValue)
    {
        await DoCodeProcess(async () =>
        {
            if (GetTabState(oldValue) is TabState.NeedsCompile)
            {
                await CompileFromTab(oldValue);
            }

            if (GetTabState(newValue) is TabState.NeedsDecompile)
            {
                await DecompileToTab(newValue);
            }
        });
    }

    async Task DoCodeProcess(Func<Task> funcTask)
    {
        if (taskQueue.Count == 0)
            CodeProcessStart();

        await taskQueue.Add(funcTask);

        if (taskQueue.Count == 0)
            CodeProcessEnd();
    }
    async Task<T> DoCodeProcess<T>(Func<Task<T>> funcTask)
    {
        if (taskQueue.Count == 0)
            CodeProcessStart();

        T result = await taskQueue.Add(funcTask);

        if (taskQueue.Count == 0)
            CodeProcessEnd();

        return result;
    }

    void CodeProcessStart()
    {
        lastFocusedElement = MainVM.View!.GetFocusedElement();

        IsCodeProcessing = true;

        loaderWindow = MainVM.View!.LoaderOpen();
    }

    void CodeProcessEnd()
    {
        loaderWindow?.Close();
        loaderWindow = null;

        IsCodeProcessing = false;

        lastFocusedElement?.Focus();
    }

    TabState GetTabState(Tab tab) => tab switch
    {
        Tab.GML => GMLTabState,
        Tab.ASM => ASMTabState,
        _ => throw new NotImplementedException(),
    };

    Task<bool> CompileFromTab(Tab tab) => tab switch
    {
        Tab.GML => CompileFromGML(),
        Tab.ASM => CompileFromASM(),
        _ => throw new NotImplementedException(),
    };

    Task<bool> DecompileToTab(Tab tab) => tab switch
    {
        Tab.GML => DecompileToGML(),
        Tab.ASM => DecompileToASM(),
        _ => throw new NotImplementedException(),
    };

    public static void ResetLocalizationData()
    {
        localizationData = null;
    }

    async Task ParseLocalizationDataFromScript(UndertaleCode gettextCode)
    {
        UndertaleData? data = MainVM.Data;
        if (data is null)
            return;

        localizationData = new Dictionary<string, string>();
        GlobalDecompileContext context = new(data);
        string decompilationOutput;
        try
        {
            decompilationOutput = await Task.Run(() => new Underanalyzer.Decompiler.DecompileContext(context, gettextCode, data.ToolInfo.DecompilerSettings).DecompileToString());
        }
        catch (Underanalyzer.Decompiler.DecompilerException)
        {
            return;
        }

        foreach (string line in decompilationOutput.Split('\n'))
        {
            Match m = textdataRegex.Match(line);
            if (m.Success)
            {
                string text = m.Groups[2].Value;
                if (!data.IsGameMaker2() && m.Groups[2].Value.Contains("'\"'"))
                {
                    text = $"\"{text}\"";
                }

                if (!localizationData.TryAdd(m.Groups[1].Value, text))
                {
                    await MainVM.View!.MessageDialog("There is a duplicate key in textdata_en, being " + m.Groups[1].Value + ". This may cause errors in the comment display of text.");
                }
            }
        }
    }

    async Task<string> AddLocalizationStringPreview(string text)
    {
        if (localizationData == null && MainVM.Data?.Code != null)
        {
            localizationData = new Dictionary<string, string>();

            UndertaleCode? gettextCode = MainVM.Data.Code.ByName("gml_Script_textdata_en");

            if (gettextCode != null)
            {
                await ParseLocalizationDataFromScript(gettextCode);
            }
            else
            {
                string? dataPath = Path.GetDirectoryName(MainVM.DataPath);
                if (dataPath is not null)
                {
                    string localizationJsonPath = Path.Join(dataPath, "lang", "lang_en.json");
                    if (!File.Exists(localizationJsonPath))
                        localizationJsonPath = Path.Join(dataPath, "lang", "lang_en_ch1.json");

                    if (File.Exists(localizationJsonPath))
                    {
                        try
                        {
                            localizationData = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(localizationJsonPath));
                        }
                        catch (Exception e)
                        {
                            localizationData = new Dictionary<string, string>();
                            await MainVM.View!.MessageDialog($"Failed to parse language file {localizationJsonPath}. Error: {e.Message}");
                        }
                    }
                }
            }
        }

        // Add `// string` at the end of lines with `scr_gettext()` or `scr_84_get_lang_string()`
        if (localizationData is not null)
        {
            StringReader decompLinesReader = new(text);
            StringBuilder decompLinesBuilder = new();

            string? line;
            while ((line = decompLinesReader.ReadLine()) is not null)
            {
                var matches = gettextRegex.Matches(line).Where(m => m.Success)
                    .Concat(getlangRegex.Matches(line).Where(m => m.Success))
                    .OrderBy(m => m.Index)
                    .ToArray();

                decompLinesBuilder.Append(line);

                foreach (var match in matches)
                {
                    string locText = localizationData.GetValueOrDefault(match.Groups[1].Value, "<localization fetch error>");
                    decompLinesBuilder.Append($" // {locText}");
                }

                decompLinesBuilder.Append("\n");
            }

            text = decompLinesBuilder.ToString();
        }

        return text;
    }

    async Task<bool> DecompileToGML()
    {
        Debug.WriteLine("DecompileToGML");

        if (Code.ParentEntry is not null)
            return false;

        loaderWindow?.SetText(LocalizationSource.GetString("Msg_DecompilingGML"));

        UndertaleData data = MainVM.Data!;
        string codeName = Code.Name?.Content ?? "";
        string bytecodeHash = UndertaleModLib.Qmd.QmdBytecodeFingerprint.Compute(data, Code);
        string text;

        if (MainVM.Project is not null && MainVM.Project.TryGetCodeSource(Code, out text))
        {
            text = data.ToolInfo.Qmd.MergeDecompiled(codeName, bytecodeHash, text ?? "");
        }
        else if (data.ToolInfo.Qmd.TryGetExactText(codeName, bytecodeHash, out string cachedText))
        {
            text = cachedText;
        }
        else
        {
            GlobalDecompileContext context = new(data);

            try
            {
                text = await Task.Run(() => new Underanalyzer.Decompiler.DecompileContext(context, Code, data.ToolInfo.DecompilerSettings).DecompileToString());
            }
            catch (Underanalyzer.Decompiler.DecompilerException e)
            {
                GMLTabState = TabState.Error;
                if (string.IsNullOrEmpty(GMLTextDocument!.Text))
                {
                    GMLTextDocument!.Text = """#error""";
                }

                loaderWindow?.EnsureShown();
                await MainVM.View!.MessageDialog(e.ToString(),
                    title: string.Format(LocalizationSource.GetString("Msg_GMLDecompilationError"), App.VersionString));
                return false;
            }

            text = data.ToolInfo.Qmd.MergeDecompiled(codeName, bytecodeHash, text);
        }

        if (MainVM.Settings.EnableLocalizationStringPreview)
        {
            text = await AddLocalizationStringPreview(text);
        }

        GMLTextDocument!.Text = text;
        GMLTabState = TabState.Ok;

        return true;
    }

    /// <summary>
    /// Records a literal context-menu adjustment made in the GML editor so it survives compile
    /// and decompile cycles through the QMD sidecar.
    /// </summary>
    public void RecordLiteralAdjustment(int offset, string oldText, string newText, string originalText)
    {
        UndertaleData? data = MainVM.Data;
        TextDocument? document = GMLTextDocument;
        if (data is null || document is null || Code.ParentEntry is not null)
            return;
        if (offset < 0 || offset > document.TextLength)
            return;

        int lineNumber = document.GetLineByOffset(offset).LineNumber;
        DocumentLine line = document.GetLineByNumber(lineNumber);
        string lineText = document.GetText(line.Offset, line.Length);
        int column = offset - line.Offset;
        data.ToolInfo.Qmd.RecordLiteralAdjustment(Code.Name?.Content ?? "", lineNumber, column,
            lineText, oldText, originalText, newText);
    }

    async Task<bool> CompileFromGML()
    {
        Debug.WriteLine("CompileFromGML");

        if (Code.ParentEntry is not null)
            return false;

        loaderWindow?.SetText(LocalizationSource.GetString("Msg_CompilingGML"));

        string source = GMLTextDocument!.Text;
        string originalSource = source;
        if (MainVM.Settings?.EnableQmSugar ?? true)
            source = UndertaleModLib.QmSupport.QmSugarProcessor.Transform(source).Text;

        CompileGroup group = new(MainVM.Data);
        group.MainThreadAction = Dispatcher.UIThread.Invoke;
        group.QueueCodeReplace(Code, source);
        CompileResult result = await Task.Run(() => group.Compile());

        if (!result.Successful)
        {
            GMLTabState = TabState.Error;

            loaderWindow?.EnsureShown();
            await MainVM.View!.MessageDialog(result.PrintAllErrors(codeEntryNames: false),
                title: string.Format(LocalizationSource.GetString("Msg_GMLCompilationError"), App.VersionString));
            return false;
        }

        // Invalidate `localizationData` if necessary
        if (Code.Name?.Content == "gml_Script_textdata_en")
            localizationData = null;

        if (MainVM.Project is not null)
        {
            MainVM.Project.UpdateCodeSource(Code, originalSource);
        }

        string codeName = Code.Name?.Content ?? "";
        string bytecodeHash = UndertaleModLib.Qmd.QmdBytecodeFingerprint.Compute(MainVM.Data!, Code);
        MainVM.Data!.ToolInfo.Qmd.RecordCompiledSource(codeName, bytecodeHash, originalSource);

        GMLTabState = TabState.NeedsDecompile; // TODO: Maybe not?
        ASMTabState = TabState.NeedsDecompile;

        return true;
    }

    async Task<bool> DecompileToASM()
    {
        Debug.WriteLine("DecompileToASM");

        if (Code.ParentEntry is not null)
            return false;

        loaderWindow?.SetText(LocalizationSource.GetString("Msg_DecompilingASM"));

        string text;

        try
        {
            text = await Task.Run(() => Code.Disassemble(MainVM.Data!.Variables, MainVM.Data!.CodeLocals?.For(Code)));
        }
        catch (Exception e)
        {
            ASMTabState = TabState.Error;
            if (string.IsNullOrEmpty(ASMTextDocument!.Text))
            {
                ASMTextDocument!.Text = """#error""";
            }

            loaderWindow?.EnsureShown();
            await MainVM.View!.MessageDialog(e.ToString(),
                title: string.Format(LocalizationSource.GetString("Msg_ASMDecompilationError"), App.VersionString));
            return false;
        }

        ASMTextDocument!.Text = text;

        ASMTabState = TabState.Ok;

        return true;
    }

    async Task<bool> CompileFromASM()
    {
        Debug.WriteLine("CompileFromASM");

        if (Code.ParentEntry is not null)
            return false;

        loaderWindow?.SetText(LocalizationSource.GetString("Msg_CompilingASM"));

        if (MainVM.Project is not null && MainVM.Project.TryGetCodeSource(Code, out _))
        {
            // The user really shouldn't be editing disassembly - warn them about this in detail
            loaderWindow?.EnsureShown();
            await MainVM.View!.MessageDialog(LocalizationSource.GetString("Msg_EditingDisassemblyWarning1") +
                "\n\n" +
                LocalizationSource.GetString("Msg_EditingDisassemblyWarning2"));
        }

        try
        {
            string text = ASMTextDocument!.Text;
            List<UndertaleInstruction> instructions = await Task.Run(() => Assembler.Assemble(text, MainVM.Data));
            Code.Replace(instructions);
        }
        catch (Exception e)
        {
            ASMTabState = TabState.Error;

            loaderWindow?.EnsureShown();
            await MainVM.View!.MessageDialog(e.ToString(),
                title: string.Format(LocalizationSource.GetString("Msg_ASMCompilationError"), App.VersionString));
            return false;
        }

        GMLTabState = TabState.NeedsDecompile;
        ASMTabState = TabState.NeedsDecompile; // TODO: Maybe not?

        return true;
    }
}
