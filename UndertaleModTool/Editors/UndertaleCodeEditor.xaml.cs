using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.CodeCompletion;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Editing;
using ICSharpCode.AvalonEdit.Folding;
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.AvalonEdit.Highlighting.Xshd;
using ICSharpCode.AvalonEdit.Rendering;
using ICSharpCode.AvalonEdit.Search;
using Newtonsoft.Json;
using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Versioning;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.TextFormatting;
using System.Windows.Navigation;
using System.Windows.Shell;
using System.Xml;
using UndertaleModLib;
using UndertaleModLib.Compiler;
using UndertaleModLib.Decompiler;
using UndertaleModLib.Models;
using UndertaleModLib.Project;
using UndertaleModTool.Editors;
using UndertaleModTool.Localization;
using UndertaleModTool.Windows;
using Underanalyzer;
using Underanalyzer.Decompiler;
using Underanalyzer.Decompiler.AST;
using Underanalyzer.Decompiler.GameSpecific;
using Input = System.Windows.Input;

namespace UndertaleModTool
{
    /// <summary>
    /// Logika interakcji dla klasy UndertaleCodeEditor.xaml
    /// </summary>
    [SupportedOSPlatform("windows7.0")]
    public partial class UndertaleCodeEditor : DataUserControl
    {
        private static readonly MainWindow mainWindow = Application.Current.MainWindow as MainWindow;

        // Default opaque background for AvalonEdit editors
        private static readonly Brush editorDefaultDarkBg = new SolidColorBrush(Color.FromRgb(34, 34, 34));
        private static readonly Brush editorDefaultLightBg = new SolidColorBrush(Colors.White);

        // Maps the dark-mode syntax colors (from GML.xshd / VMASM.xshd) to
        // readable equivalents for the light theme.
        private static readonly Dictionary<Color, Color> lightSyntaxColorMap = new()
        {
            [Color.FromRgb(0x5B, 0x99, 0x5B)] = Color.FromRgb(0x00, 0x80, 0x00),   // Comment
            [Colors.Yellow] = Color.FromRgb(0xA3, 0x15, 0x15),                     // String
            [Color.FromRgb(0xC0, 0xC0, 0xC0)] = Color.FromRgb(0x7A, 0x7A, 0x7A),   // TemplateStringField
            [Color.FromRgb(0xB2, 0xB1, 0xFF)] = Color.FromRgb(0x1F, 0x37, 0x7F),   // GML Identifier/Function
            [Color.FromRgb(0xFF, 0xF8, 0x99)] = Color.FromRgb(0x9A, 0x67, 0x00),   // AltIdentifier
            [Color.FromRgb(0xFF, 0x64, 0x64)] = Color.FromRgb(0x09, 0x86, 0x58),   // Number
            [Color.FromRgb(0xF9, 0xB4, 0x6F)] = Color.FromRgb(0x00, 0x00, 0xFF),   // GML keywords
            [Color.FromRgb(0xFF, 0x80, 0x80)] = Color.FromRgb(0xC0, 0x00, 0x00),   // Macros
            [Color.FromRgb(0xC1, 0xC1, 0xC1)] = Color.FromRgb(0x33, 0x33, 0x33),   // VMASM Identifier
            [Color.FromRgb(0x80, 0xA8, 0xFF)] = Color.FromRgb(0x00, 0x00, 0xFF),   // VMASM BranchOpcode
            [Color.FromRgb(0xDA, 0xDA, 0xDA)] = Color.FromRgb(0x33, 0x33, 0x33),   // VMASM Opcode
            [Color.FromRgb(0xFF, 0xB8, 0x71)] = Color.FromRgb(0x79, 0x5E, 0x26),   // VMASM Function/InternalFunction
            [Color.FromRgb(0xFF, 0x8D, 0x0A)] = Color.FromRgb(0xC0, 0x50, 0x00),   // VMASM Label
            [Color.FromRgb(0xE0, 0xB0, 0xB0)] = Color.FromRgb(0x70, 0x70, 0x70),   // VMASM addresses
            [Color.FromRgb(0x59, 0xC2, 0x59)] = Color.FromRgb(0x2E, 0x7D, 0x32),   // VMASM various
        };

        private static void ApplySyntaxTheme(IHighlightingDefinition def, bool isDark)
        {
            if (isDark || def is null)
                return;

            void Rewrite(HighlightingColor color)
            {
                if (color?.Foreground == null)
                    return;
                Color? source = color.Foreground.GetColor(null);
                if (source.HasValue && lightSyntaxColorMap.TryGetValue(source.Value, out Color light))
                    color.Foreground = new SimpleHighlightingBrush(light);
            }

            foreach (HighlightingColor color in def.NamedHighlightingColors)
                Rewrite(color);
            foreach (HighlightingRule rule in def.MainRuleSet.Rules)
                Rewrite(rule.Color);
            foreach (HighlightingSpan span in def.MainRuleSet.Spans)
            {
                Rewrite(span.SpanColor);
                Rewrite(span.StartColor);
                Rewrite(span.EndColor);
            }
        }

        public UndertaleCode CurrentDisassembled = null;
        public UndertaleCode CurrentDecompiled = null;
        public List<string> CurrentLocals = new();

        /// <summary>
        /// Maps a disassembly editor line number to its bytecode offset.
        /// Lines that are comments, block labels, fragment headers, local
        /// variable definitions or blank lines have no bytecode offset.
        /// </summary>
        public uint? GetBytecodeOffsetForDisassemblyLine(int lineNumber)
        {
            UndertaleCode code = CurrentDisassembled;
            if (code is null || code.ParentEntry is not null || DisassemblyEditor?.Document is null)
                return null;

            TextDocument document = DisassemblyEditor.Document;
            DocumentLine line = document.GetLineByNumber(lineNumber);
            string lineText = document.GetText(line.Offset, line.Length).Trim();
            if (lineText.Length == 0 ||
                lineText[0] == ';' ||
                lineText[0] == ':' ||
                lineText[0] == '>' ||
                lineText.StartsWith(".localvar", StringComparison.Ordinal))
            {
                return null;
            }

            // Instruction lines are 1:1 with instructions; count how many
            // instruction-like lines appear before this one and convert that
            // to a bytecode address.
            int instructionIndex = 0;
            DocumentLine current = document.Lines[0];
            while (current != null && current.LineNumber < lineNumber)
            {
                string text = document.GetText(current.Offset, current.Length).Trim();
                if (text.Length > 0 &&
                    text[0] != ';' &&
                    text[0] != ':' &&
                    text[0] != '>' &&
                    !text.StartsWith(".localvar", StringComparison.Ordinal))
                {
                    instructionIndex++;
                }
                current = current.NextLine;
            }

            if (instructionIndex >= code.Instructions.Count)
                return null;

            uint offset = 0;
            for (int i = 0; i < instructionIndex; i++)
                offset += code.Instructions[i].CalculateInstructionSize();
            return offset;
        }
        /// <summary>Redraws breakpoint markers in the disassembly margin.</summary>
        public void RefreshBreakpointMargin()
        {
            _breakpointMargin?.InvalidateVisual();
        }

        /// <summary>
        /// Highlights the line of the instruction the debugger is stopped at
        /// (yellow background), or clears it when null.
        /// </summary>
        public void HighlightStoppedLine(int codeIndex, uint offset)
        {
            ClearStoppedLineHighlight();

            UndertaleCode code = CurrentDisassembled;
            if (code is null || mainWindow?.Data is null ||
                mainWindow.Data.Code.IndexOf(code) != codeIndex ||
                !DisassemblyTab.IsSelected)
            {
                return;
            }

            uint pos = 0;
            int index = 0;
            foreach (UndertaleInstruction instr in code.Instructions)
            {
                if (pos == offset)
                {
                    int lineNumber = FindDisassemblyLineForInstructionIndex(index);
                    if (lineNumber > 0)
                    {
                        _stoppedLineRenderer.SetLine(lineNumber);
                        DisassemblyEditor.ScrollToLine(lineNumber);
                    }
                    break;
                }

                pos += instr.CalculateInstructionSize();
                index++;
                if (pos > offset)
                    break;
            }
        }

        /// <summary>Clears the stopped-line highlight.</summary>
        public void ClearStoppedLineHighlight()
        {
            _stoppedLineRenderer?.SetLine(-1);
        }

        private DebugStoppedLineRenderer _stoppedLineRenderer;

        private int FindDisassemblyLineForInstructionIndex(int instructionIndex)
        {
            int seen = 0;
            foreach (DocumentLine line in DisassemblyEditor.Document.Lines)
            {
                string text = DisassemblyEditor.Document.GetText(line.Offset, line.Length).Trim();
                if (text.Length > 0 &&
                    text[0] != ';' &&
                    text[0] != ':' &&
                    text[0] != '>' &&
                    !text.StartsWith(".localvar", StringComparison.Ordinal))
                {
                    if (seen == instructionIndex)
                        return line.LineNumber;
                    seen++;
                }
            }
            return -1;
        }


        public bool DecompiledFocused = false;
        public bool DecompiledChanged = false;
        public bool DecompiledYet = false;
        public bool DecompiledSkipped = false;
        public static (int Line, int Column, double ScrollPos) OverriddenDecompPos { get; set; }

        public bool DisassemblyFocused = false;
        public bool DisassemblyChanged = false;
        public bool DisassembledYet = false;
        public bool DisassemblySkipped = false;
        public static (int Line, int Column, double ScrollPos) OverriddenDisasmPos { get; set; }

        private readonly ModifiedLinesBackgroundRenderer _decompiledModifiedRenderer = new();
        private readonly ModifiedLinesBackgroundRenderer _disassemblyModifiedRenderer = new();
        private BreakpointMargin _breakpointMargin;
        private readonly NameGenerator _decompiledNameGenerator;
        private readonly NameGenerator _disassemblyNameGenerator;
        private bool _isLoadingCode;
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<UndertaleCode, List<UndertaleInstruction>> _originalBytecodeSnapshots = new();

        private static void SaveOriginalBytecodeSnapshot(UndertaleCode code)
        {
            if (!(Settings.Instance?.ChangeTrackingEnabled ?? true))
                return;

            if (code?.Instructions == null)
                return;

            if (!_originalBytecodeSnapshots.TryGetValue(code, out _))
                _originalBytecodeSnapshots.Add(code, new List<UndertaleInstruction>(code.Instructions));
        }

        private static List<UndertaleInstruction> GetOriginalBytecodeSnapshot(UndertaleCode code)
        {
            if (code == null)
                return null;

            _originalBytecodeSnapshots.TryGetValue(code, out var snapshot);
            return snapshot;
        }

        private static bool BytecodeEquals(List<UndertaleInstruction> snapshot, UndertaleCode code)
        {
            if (snapshot == null || code?.Instructions == null)
                return snapshot == null && code?.Instructions == null;

            if (snapshot.Count != code.Instructions.Count)
                return false;

            for (int i = 0; i < snapshot.Count; i++)
            {
                if (!InstructionEquals(snapshot[i], code.Instructions[i]))
                    return false;
            }

            return true;
        }

        private static bool InstructionEquals(UndertaleInstruction a, UndertaleInstruction b)
        {
            if (ReferenceEquals(a, b))
                return true;
            if (a == null || b == null)
                return false;

            if (a.Kind != b.Kind || a.Type1 != b.Type1 || a.Type2 != b.Type2)
                return false;

            var type = UndertaleInstruction.GetInstructionType(a.Kind);

            if (type == UndertaleInstruction.InstructionType.ComparisonInstruction)
            {
                if (a.ComparisonKind != b.ComparisonKind)
                    return false;
            }
            else if (type == UndertaleInstruction.InstructionType.GotoInstruction)
            {
                if (a.JumpOffset != b.JumpOffset)
                    return false;
            }
            else if (type == UndertaleInstruction.InstructionType.PopInstruction || type == UndertaleInstruction.InstructionType.PushInstruction)
            {
                if (a.TypeInst != b.TypeInst)
                    return false;
            }
            else if (type == UndertaleInstruction.InstructionType.CallInstruction)
            {
                if (a.ArgumentsCount != b.ArgumentsCount)
                    return false;
            }
            else if (a.Kind == UndertaleInstruction.Opcode.Dup)
            {
                if (a.Extra != b.Extra)
                    return false;
            }

            if (a.ValueVariable != null || b.ValueVariable != null)
            {
                if (!ReferenceEquals(a.ValueVariable, b.ValueVariable))
                    return false;
            }
            else if (a.ValueFunction != null || b.ValueFunction != null)
            {
                if (!ReferenceEquals(a.ValueFunction, b.ValueFunction))
                    return false;
            }
            else if (a.ValueString != null || b.ValueString != null)
            {
                if (!ReferenceEquals(a.ValueString?.Resource, b.ValueString?.Resource))
                    return false;
            }
            else
            {
                if (type == UndertaleInstruction.InstructionType.PushInstruction)
                {
                    if (a.Kind == UndertaleInstruction.Opcode.PushI)
                    {
                        if (a.ValueShort != b.ValueShort)
                            return false;
                    }
                    else if (a.Type1 == UndertaleInstruction.DataType.Int64)
                    {
                        if (a.ValueLong != b.ValueLong)
                            return false;
                    }
                    else if (a.Type1 == UndertaleInstruction.DataType.Double)
                    {
                        if (a.ValueDouble != b.ValueDouble)
                            return false;
                    }
                    else if (a.Type1 == UndertaleInstruction.DataType.Int32)
                    {
                        if (a.ValueInt != b.ValueInt)
                            return false;
                    }
                }
                else if (type == UndertaleInstruction.InstructionType.BreakInstruction)
                {
                    if (a.Type1 == UndertaleInstruction.DataType.Int32 && a.ValueInt != b.ValueInt)
                        return false;
                }
            }

            return true;
        }

        public static RoutedUICommand Compile = new RoutedUICommand("Compile code", "Compile", typeof(UndertaleCodeEditor));
        public static RoutedUICommand OpenFindCommand = new RoutedUICommand("Open find", "OpenFind", typeof(UndertaleCodeEditor));
        public static RoutedUICommand OpenReplaceCommand = new RoutedUICommand("Open replace", "OpenReplace", typeof(UndertaleCodeEditor));
        public static RoutedUICommand GoToDefinition = new RoutedUICommand("Go to definition", "GoToDefinition", typeof(UndertaleCodeEditor));
        public static RoutedUICommand FindReferences = new RoutedUICommand("Find all references", "FindReferences", typeof(UndertaleCodeEditor));
        public static RoutedUICommand FindSymbol = new RoutedUICommand("Find symbol", "FindSymbol", typeof(UndertaleCodeEditor));

        private static readonly Dictionary<string, UndertaleNamedResource> NamedObjDict = new();
        private static readonly Dictionary<string, UndertaleNamedResource> ScriptsDict = new();
        private static readonly Dictionary<string, UndertaleNamedResource> FunctionsDict = new();
        private static readonly Dictionary<string, UndertaleNamedResource> CodeDict = new();
        private static readonly Dictionary<UndertaleNamedResource, int> ResourceIdDict = new();

        private static double LastZoomFontSize = 14;
        public double ZoomFontSize = LastZoomFontSize;
        public static double OverriddenZoomFontSize = 0;

        public enum CodeEditorTab
        {
            Unknown,
            Disassembly,
            Decompiled
        }
        public static CodeEditorTab EditorTab { get; set; } = CodeEditorTab.Unknown;

        private System.Windows.Threading.DispatcherTimer _hoverTimer;
        private Popup _hoverPopup;
        private TextArea _hoverTextArea;
        private int _hoverSectionStart = -1;
        private int _hoverSectionLength = 0;
        private int _lastHoverOffset = -1;

        /// <summary>
        /// Offset where a click-through of the hover tooltip happened; the tooltip must
        /// not re-open there until the mouse moves to another offset (otherwise it would
        /// pop up right above the context menu opened by the click).
        /// </summary>
        private int _hoverSuppressOffset = -1;
        private const int HoverDelayMs = 250;

        // Intellisense state
        private CompletionWindow _completionWindow;
        private FoldingManager _foldingManager;
        private readonly GmlFoldingStrategy _foldingStrategy = new();
        private readonly System.Windows.Threading.DispatcherTimer _foldingTimer;
        private readonly GmlDiagnosticsRenderer _diagnosticsRenderer;
        private readonly System.Windows.Threading.DispatcherTimer _diagnosticsTimer;
        private int _diagnosticsGeneration;
        private readonly List<CodeEditorResultEntry> _resultEntries = new();
        private CancellationTokenSource _diagnosticsCancellation;
        private IEnumerable<object> _pendingTokenItems;
        private int _contextMenuOffset = -1;
        private int _contextMenuSelectionStart;
        private int _contextMenuSelectionLength;

        public UndertaleCodeEditor()
        {
            InitializeComponent();

            ApplySettingsToEditors();

            DecompiledEditor.TextArea.ContextMenuOpening += EditorContextMenuOpening;
            DisassemblyEditor.TextArea.ContextMenuOpening += EditorContextMenuOpening;
            DecompiledEditor.TextArea.PreviewMouseRightButtonDown += (_, _) => _pendingTokenItems = null;
            DisassemblyEditor.TextArea.PreviewMouseRightButtonDown += (_, _) => _pendingTokenItems = null;
            DecompiledEditor.TextArea.PreviewKeyDown += DecompiledEditor_PreviewKeyDown;

            // Apply background transparency if custom background is active
            if (Settings.Instance is not null && !string.IsNullOrEmpty(Settings.Instance.BackgroundImagePath))
                SetBackgroundTransparency(true);

            // Decompiled editor styling and functionality
            DecompiledSearchReplacePanel.Initialize(DecompiledEditor.TextArea);
            DecompiledEditor.FontSize = ZoomFontSize;

            LoadGMLHighlighting(Settings.IsCodeEditorDark);

            DecompiledEditor.Options.ConvertTabsToSpaces = true;

            // Bind background to CustomTextBoxBrush resource (supports transparency for custom backgrounds)
            // Note: SetResourceReference doesn't work reliably for AvalonEdit internal layers,
            // so we also have SetBackgroundTransparency() that directly sets backgrounds.

            TextArea textArea = DecompiledEditor.TextArea;
            textArea.TextView.ElementGenerators.Add(new NumberGenerator(this, textArea));
            _decompiledNameGenerator = new NameGenerator(this, textArea);
            textArea.TextView.ElementGenerators.Add(_decompiledNameGenerator);
            if (Settings.Instance?.ChangeTrackingEnabled ?? true)
                textArea.TextView.BackgroundRenderers.Add(_decompiledModifiedRenderer);

            textArea.TextView.Options.HighlightCurrentLine = true;

            DecompiledEditor.Document.TextChanged += (s, e) =>
            {
                if (_isLoadingCode)
                    return;
                DecompiledFocused = true;
                DecompiledChanged = true;
                if (Settings.Instance?.ChangeTrackingEnabled ?? true)
                    _decompiledModifiedRenderer.MarkDirty();
            };

            // Disassembly editor styling and functionality
            DisassemblySearchReplacePanel.Initialize(DisassemblyEditor.TextArea);
            DisassemblyEditor.FontSize = ZoomFontSize;

            LoadVMASMHighlighting(Settings.IsCodeEditorDark);

            textArea = DisassemblyEditor.TextArea;
            _breakpointMargin = new BreakpointMargin(this);
            textArea.LeftMargins.Add(_breakpointMargin);
            _stoppedLineRenderer = new DebugStoppedLineRenderer(textArea.TextView);
            textArea.TextView.BackgroundRenderers.Add(_stoppedLineRenderer);
            _disassemblyNameGenerator = new NameGenerator(this, textArea);
            if (Settings.Instance?.ChangeTrackingEnabled ?? true)
                textArea.TextView.BackgroundRenderers.Add(_disassemblyModifiedRenderer);

            textArea.TextView.Options.HighlightCurrentLine = true;

            DisassemblyEditor.Document.TextChanged += (s, e) =>
            {
                if (_isLoadingCode)
                    return;
                DisassemblyChanged = true;
                if (Settings.Instance?.ChangeTrackingEnabled ?? true)
                    _disassemblyModifiedRenderer.MarkDirty();
            };

            ApplyEditorTheme(Settings.IsCodeEditorDark);

            _foldingTimer = new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(350)
            };
            _foldingTimer.Tick += (s, e) => { _foldingTimer.Stop(); UpdateFolding(); };

            _diagnosticsTimer = new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(600)
            };
            _diagnosticsTimer.Tick += (s, e) => { _diagnosticsTimer.Stop(); _ = RunDiagnosticsAsync(); };

            _diagnosticsRenderer = new GmlDiagnosticsRenderer(DecompiledEditor.TextArea.TextView);

            InitializeHoverPopup();
            InitializeIntellisense();
            ApplyAutoDiagnosticsState();
        }

        private void EditorContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            e.Handled = true;

            TextArea textArea = (TextArea)sender;

            ContextMenuDark menu = new()
            {
                PlacementTarget = textArea,
                Placement = PlacementMode.MousePoint
            };

            IEnumerable<object> tokenItems = _pendingTokenItems;
            _pendingTokenItems = null;

            if (Settings.Instance?.CodeEditorShowCutCopyPaste ?? true)
            {
                menu.Items.Add(new MenuItemDark() { Command = ApplicationCommands.Cut, CommandTarget = textArea });
                menu.Items.Add(new MenuItemDark() { Command = ApplicationCommands.Copy, CommandTarget = textArea });
                menu.Items.Add(new MenuItemDark() { Command = ApplicationCommands.Paste, CommandTarget = textArea });
            }

            bool hasEditItems = menu.Items.Count > 0;
            if (tokenItems != null)
            {
                foreach (object item in tokenItems)
                    menu.Items.Add(item);
                if (hasEditItems && menu.Items.Count > 3)
                    menu.Items.Insert(3, new Separator());
            }

            if (textArea == DecompiledEditor.TextArea && !DecompiledEditor.IsReadOnly)
            {
                _contextMenuOffset = GetOffsetAtMouse(textArea);
                _contextMenuSelectionStart = DecompiledEditor.SelectionStart;
                _contextMenuSelectionLength = DecompiledEditor.SelectionLength;

                if (menu.Items.Count > 0)
                    menu.Items.Add(new Separator());

                MenuItemDark refactorMenu = new() { Header = LocalizationSource.GetString("Editor_Refactor") };
                refactorMenu.Items.Add(CreateContextAction("Editor_Refactor_Rename", (_, _) => RefactorRename()));
                refactorMenu.Items.Add(CreateContextAction("Editor_Refactor_EncapsulateAsScript", (_, _) => RefactorEncapsulateAsScript()));
                refactorMenu.Items.Add(new Separator());
                refactorMenu.Items.Add(CreateContextAction("Editor_Refactor_ConvertSwitchToIfElse", (_, _) => RefactorConvertSwitchToIfElse()));
                refactorMenu.Items.Add(CreateContextAction("Editor_Refactor_ConvertIfElseToSwitch", (_, _) => RefactorConvertIfElseToSwitch()));
                menu.Items.Add(refactorMenu);

                MenuItemDark surroundMenu = new() { Header = LocalizationSource.GetString("Editor_SurroundWith") };
                surroundMenu.Items.Add(CreateSurroundItem("Editor_Surround_For", "for"));
                surroundMenu.Items.Add(CreateSurroundItem("Editor_Surround_While", "while"));
                surroundMenu.Items.Add(CreateSurroundItem("Editor_Surround_Repeat", "repeat"));
                surroundMenu.Items.Add(CreateSurroundItem("Editor_Surround_With", "with"));
                surroundMenu.Items.Add(CreateSurroundItem("Editor_Surround_Until", "until"));
                surroundMenu.Items.Add(CreateSurroundItem("Editor_Surround_If", "if"));
                surroundMenu.Items.Add(CreateSurroundItem("Editor_Surround_Block", "block"));
                menu.Items.Add(surroundMenu);
                menu.Items.Add(new Separator());
                MenuItemDark snippetsMenu = new() { Header = LocalizationSource.GetString("Editor_Snippets") };
                if (Settings.Instance?.CodeSnippets is { } snippets)
                {
                    foreach (CodeSnippet snippet in snippets)
                    {
                        if (snippet is null || string.IsNullOrWhiteSpace(snippet.Name))
                            continue;

                        CodeSnippet captured = snippet;
                        MenuItemDark item = new()
                        {
                            Header = snippet.Name.Replace("_", "__"),
                            InputGestureText = snippet.Shortcut
                        };
                        item.Click += (_, _) => InsertSnippet(captured);
                        snippetsMenu.Items.Add(item);
                    }
                }
                foreach (UndertaleModLib.QmSupport.QmSnippetInfo qmSnippet in UndertaleModLib.QmSupport.QmSupportCatalog.Snippets)
                {
                    UndertaleModLib.QmSupport.QmSnippetInfo capturedQm = qmSnippet;
                    MenuItemDark item = new()
                    {
                        Header = capturedQm.Name.Replace("_", "__"),
                    };
                    item.Click += (_, _) => InsertSnippet(new CodeSnippet { Name = capturedQm.Name, Body = capturedQm.Body });
                    snippetsMenu.Items.Add(item);
                }
                if (snippetsMenu.Items.Count > 0)
                    snippetsMenu.Items.Add(new Separator());
                snippetsMenu.Items.Add(CreateContextAction("Editor_Snippets_Manage", (_, _) => OpenSnippetsManager()));
                menu.Items.Add(snippetsMenu);
            }

            if (menu.Items.Count > 0)
                menu.IsOpen = true;
        }

        private static MenuItemDark CreateContextAction(string localizationKey, RoutedEventHandler handler)
        {
            MenuItemDark item = new() { Header = LocalizationSource.GetString(localizationKey) };
            item.Click += handler;
            return item;
        }

        private MenuItemDark CreateSurroundItem(string localizationKey, string template)
        {
            return CreateContextAction(localizationKey, (_, _) => ApplySurroundTemplate(template));
        }

        private void DecompiledEditor_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (DecompiledEditor.IsReadOnly || _completionWindow is not null)
                return;
            if (Settings.Instance?.CodeSnippets is not { Count: > 0 } snippets)
                return;

            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            ModifierKeys modifiers = Keyboard.Modifiers;

            foreach (CodeSnippet snippet in snippets)
            {
                if (snippet is null || string.IsNullOrWhiteSpace(snippet.Shortcut))
                    continue;
                if (!CodeSnippet.TryParseShortcut(snippet.Shortcut, out ModifierKeys expectedModifiers, out Key expectedKey))
                    continue;
                if (expectedKey != key || expectedModifiers != modifiers)
                    continue;

                InsertSnippet(snippet);
                e.Handled = true;
                return;
            }
        }

        private void InsertSnippet(CodeSnippet snippet)
        {
            if (snippet is null || string.IsNullOrEmpty(snippet.Body) || DecompiledEditor.IsReadOnly)
                return;

            TextDocument document = DecompiledEditor.Document;
            if (document is null)
                return;

            int selectionStart = DecompiledEditor.SelectionStart;
            int selectionLength = DecompiledEditor.SelectionLength;
            int insertOffset = DecompiledEditor.CaretOffset;
            int anchor = selectionLength > 0 ? selectionStart : insertOffset;
            anchor = Math.Clamp(anchor, 0, document.TextLength);

            DocumentLine line = document.GetLineByOffset(anchor);
            string lineText = document.GetText(line.Offset, line.Length);
            int indentLength = 0;
            while (indentLength < lineText.Length &&
                   (lineText[indentLength] == ' ' || lineText[indentLength] == '\t'))
            {
                indentLength++;
            }
            string baseIndent = lineText.Substring(0, indentLength);
            string newline = document.Text.Contains("\r\n") ? "\r\n" : "\n";
            string text = CodeSnippet.ApplyIndent(snippet.Body, baseIndent, newline);

            DecompiledFocused = true;
            if (selectionLength > 0)
                document.Replace(selectionStart, selectionLength, text);
            else
                document.Insert(insertOffset, text);

            int endOffset = (selectionLength > 0 ? selectionStart : insertOffset) + text.Length;
            DecompiledEditor.TextArea.ClearSelection();
            DecompiledEditor.TextArea.Caret.Offset = endOffset;
            DecompiledEditor.TextArea.Focus();
        }

        private void OpenSnippetsManager()
        {
            SnippetsWindow window = new() { Owner = Window.GetWindow(this) };
            window.ShowDialog();
        }

        internal void SetPendingTokenItems(IEnumerable<object> tokenItems)
        {
            _pendingTokenItems = tokenItems;
        }

        /// <summary>
        /// Records a literal context-menu adjustment made in the decompiled editor so it survives
        /// compile/decompile cycles through the QMD sidecar.
        /// </summary>
        internal void RecordLiteralAdjustment(TextDocument document, int offset, string oldText, string newText, string originalText)
        {
            UndertaleData data = mainWindow?.Data;
            UndertaleCode code = (DataContext as UndertaleCode) ?? CurrentDecompiled;
            if (data is null || document is null || code is null || code.ParentEntry is not null)
                return;
            if (offset < 0 || offset > document.TextLength)
                return;

            DocumentLine line = document.GetLineByOffset(offset);
            string lineText = document.GetText(line.Offset, line.Length);
            int column = offset - line.Offset;
            data.ToolInfo.Qmd.RecordLiteralAdjustment(code.Name?.Content ?? "", line.LineNumber, column,
                lineText, oldText, originalText, newText);
        }

        /// <summary>
        /// Returns the document offset under the mouse pointer, falling back to the caret offset.
        /// </summary>
        private static int GetOffsetAtMouse(TextArea textArea)
        {
            try
            {
                Point point = Mouse.GetPosition(textArea.TextView);
                TextViewPosition? position = textArea.TextView.GetPosition(point);
                if (position.HasValue && textArea.Document is not null)
                {
                    int lineNumber = position.Value.Line;
                    if (lineNumber >= 1 && lineNumber <= textArea.Document.LineCount)
                    {
                        DocumentLine line = textArea.Document.GetLineByNumber(lineNumber);
                        int column = Math.Clamp(position.Value.Column - 1, 0, line.Length);
                        return line.Offset + column;
                    }
                }
            }
            catch
            {
                // Fall back to the caret below.
            }
            return textArea.Caret.Offset;
        }

        private bool CanRefactorDecompiled()
        {
            return DecompiledTab.IsSelected && DecompiledEditor is not null &&
                   !DecompiledEditor.IsReadOnly && mainWindow.Data is not null;
        }

        private int GetRefactorAnchorOffset()
        {
            if (_contextMenuSelectionLength > 0)
                return _contextMenuSelectionStart;
            if (_contextMenuOffset >= 0 && _contextMenuOffset <= DecompiledEditor.Text.Length)
                return _contextMenuOffset;
            return DecompiledEditor.CaretOffset;
        }

        private void ShowRefactorError(string message)
        {
            mainWindow.ShowError(message, LocalizationSource.GetString("Editor_Refactor"));
        }

        private void RefactorRename()
        {
            if (!CanRefactorDecompiled())
                return;

            UndertaleData data = mainWindow.Data;
            FillObjectDicts();

            string code = DecompiledEditor.Text;
            int offset = GetRefactorAnchorOffset();
            string word = GmlLanguageService.GetWordAtOffset(code, offset, out int wordStart, out _);
            if (word is null)
            {
                ShowRefactorError(LocalizationSource.GetString("Editor_Refactor_NoSymbol"));
                return;
            }

            UndertaleCode currentCode = DataContext as UndertaleCode;
            GmlDefinition definition = GmlLanguageService.ResolveDefinition(
                data, code, offset, CurrentLocals, currentCode, NamedObjDict, ScriptsDict, FunctionsDict, CodeDict);

            List<UndertaleString> targets = CollectRenameTargets(data, word, wordStart, code, currentCode, definition);
            if (targets.Count == 0)
            {
                ShowRefactorError(LocalizationSource.GetString("Editor_Refactor_UnsupportedSymbol"));
                return;
            }

            string newName = mainWindow.ScriptInputDialog(
                LocalizationSource.GetString("Editor_Refactor_RenameTitle"),
                string.Format(LocalizationSource.GetString("Editor_Refactor_RenamePrompt"), word),
                word,
                LocalizationSource.GetString("Common_Cancel"),
                LocalizationSource.GetString("Common_OK"),
                false, false);
            if (newName is null)
                return;
            newName = newName.Trim();
            if (newName.Length == 0 || newName == word)
                return;
            if (!IsValidRefactorIdentifier(newName))
            {
                ShowRefactorError(string.Format(LocalizationSource.GetString("Editor_Refactor_InvalidName"), newName));
                return;
            }
            if (data.BuiltinList is not null &&
                (data.BuiltinList.Functions.ContainsKey(newName) ||
                 data.BuiltinList.Constants.ContainsKey(newName) ||
                 data.BuiltinList.InstanceVars.ContainsKey(newName) ||
                 data.BuiltinList.GlobalVars.ContainsKey(newName) ||
                 data.BuiltinList.GlobalArrayVars.ContainsKey(newName)))
            {
                ShowRefactorError(string.Format(LocalizationSource.GetString("Editor_Refactor_InvalidName"), newName));
                return;
            }

            bool changed = false;
            foreach (UndertaleString target in targets)
            {
                string renamed = RenameStringContent(target.Content, word, newName);
                if (!string.Equals(renamed, target.Content, StringComparison.Ordinal))
                {
                    target.Content = renamed;
                    changed = true;
                }
            }
            if (!changed)
            {
                ShowRefactorError(LocalizationSource.GetString("Editor_Refactor_UnsupportedSymbol"));
                return;
            }

            for (int i = 0; i < CurrentLocals.Count; i++)
            {
                if (CurrentLocals[i] == word)
                    CurrentLocals[i] = newName;
            }

            try
            {
                GlobalDecompileContext.BuildGlobalFunctionCache(data);
            }
            catch
            {
                // Keep the rename even if the function cache cannot be rebuilt.
            }
            GmlLanguageService.InvalidateParseContext(data);

            bool globalReference = wordStart >= 7 &&
                                   string.Compare(code, wordStart - 7, "global.", 0, 7, StringComparison.Ordinal) == 0;
            GmlRefactoring.IdentifierMatch match = GmlRefactoring.IdentifierMatch.Any;
            if (definition.Kind == GmlDefinition.DefinitionKind.Local)
                match = GmlRefactoring.IdentifierMatch.Bare;
            else if (globalReference)
                match = GmlRefactoring.IdentifierMatch.Global;
            else if (definition.Kind is GmlDefinition.DefinitionKind.None or GmlDefinition.DefinitionKind.Builtin)
                match = GmlRefactoring.IdentifierMatch.NonGlobal;

            ReplaceWordInCurrentDocument(word, newName, match);
        }

        private static List<UndertaleString> CollectRenameTargets(UndertaleData data, string word, int wordStart,
                                                                  string code, UndertaleCode currentCode,
                                                                  GmlDefinition definition)
        {
            List<UndertaleString> targets = new();
            void Add(UndertaleString value)
            {
                if (value is not null && !targets.Contains(value))
                    targets.Add(value);
            }
            void AddCodeEntryNames(string name)
            {
                if (data.Code is null)
                    return;

                foreach (UndertaleCode entry in data.Code)
                {
                    if (entry?.Name?.Content is string entryName &&
                        (entryName == "gml_Script_" + name || entryName == "gml_GlobalScript_" + name))
                    {
                        Add(entry.Name);
                    }
                }
            }

            // Built-in symbols are hard-wired into the runtime and must never be renamed.
            if (data.BuiltinList is not null &&
                (data.BuiltinList.Functions.ContainsKey(word) ||
                 data.BuiltinList.Constants.ContainsKey(word) ||
                 data.BuiltinList.InstanceVars.ContainsKey(word) ||
                 data.BuiltinList.GlobalVars.ContainsKey(word) ||
                 data.BuiltinList.GlobalArrayVars.ContainsKey(word)))
            {
                return targets;
            }

            bool globalReference = wordStart >= 7 &&
                                   string.Compare(code, wordStart - 7, "global.", 0, 7, StringComparison.Ordinal) == 0;

            if (definition.Kind == GmlDefinition.DefinitionKind.Local)
            {
                UndertaleCodeLocals locals = currentCode is not null ? data.CodeLocals?.For(currentCode) : null;
                if (locals is not null)
                {
                    foreach (UndertaleCodeLocals.LocalVar local in locals.Locals)
                    {
                        if (local?.Name?.Content == word)
                        {
                            Add(local.Name);

                            // The compiler may also keep a variable entry for the local; rename that too
                            // when it uses a separate string object.
                            if (data.Variables is not null)
                            {
                                foreach (UndertaleVariable variable in data.Variables)
                                {
                                    if (variable?.Name?.Content == word &&
                                        variable.InstanceType == UndertaleInstruction.InstanceType.Local &&
                                        variable.VarID == (int)local.Index)
                                    {
                                        Add(variable.Name);
                                    }
                                }
                            }
                            break;
                        }
                    }
                }
                return targets;
            }

            if (definition.Kind == GmlDefinition.DefinitionKind.Function)
            {
                switch (definition.Resource)
                {
                    case UndertaleFunction function:
                        Add(function.Name);
                        // 2.3+ functions are also instance variables carrying the plain name.
                        if (data.Variables is not null)
                        {
                            foreach (UndertaleVariable variable in data.Variables)
                            {
                                if (variable?.Name?.Content == word &&
                                    (variable.InstanceType == UndertaleInstruction.InstanceType.Self ||
                                     variable.InstanceType == UndertaleInstruction.InstanceType.Undefined))
                                {
                                    Add(variable.Name);
                                }
                            }
                        }
                        if (data.Scripts is not null)
                        {
                            foreach (UndertaleScript script in data.Scripts)
                            {
                                if (script?.Name?.Content == word)
                                    Add(script.Name);
                            }
                        }
                        AddCodeEntryNames(word);
                        break;

                    case UndertaleScript scriptResource:
                        Add(scriptResource.Name);
                        UndertaleFunction scriptFunction = data.Functions?.ByName(word);
                        if (scriptFunction is not null)
                            Add(scriptFunction.Name);
                        AddCodeEntryNames(word);
                        break;
                }
                return targets;
            }

            if (definition.Kind == GmlDefinition.DefinitionKind.Resource &&
                definition.Resource is UndertaleNamedResource namedResource)
            {
                Add(namedResource.Name);
                return targets;
            }

            // Instance / global variables are not resolved by GmlLanguageService; look them up directly.
            if (data.Variables is not null)
            {
                foreach (UndertaleVariable variable in data.Variables)
                {
                    if (variable?.Name?.Content != word)
                        continue;

                    bool isGlobalVariable = variable.InstanceType == UndertaleInstruction.InstanceType.Global;
                    bool isLocalVariable = variable.InstanceType == UndertaleInstruction.InstanceType.Local;
                    bool isBuiltinVariable = variable.InstanceType == UndertaleInstruction.InstanceType.Builtin;
                    bool isStaticVariable = variable.InstanceType == UndertaleInstruction.InstanceType.Static;
                    bool isArgumentVariable = variable.InstanceType == UndertaleInstruction.InstanceType.Arg;
                    if (isLocalVariable || isBuiltinVariable || isStaticVariable || isArgumentVariable)
                        continue;
                    if (isGlobalVariable == globalReference)
                    {
                        Add(variable.Name);
                        break;
                    }
                }
            }

            return targets;
        }

        private static string RenameStringContent(string content, string oldName, string newName)
        {
            if (content is null)
                return null;
            if (content == oldName)
                return newName;
            if (content == "gml_Script_" + oldName)
                return "gml_Script_" + newName;
            if (content == "gml_GlobalScript_" + oldName)
                return "gml_GlobalScript_" + newName;
            return content;
        }

        private static readonly HashSet<string> RefactorKeywords = new(StringComparer.Ordinal)
        {
            "if", "then", "else", "switch", "case", "default", "break", "continue", "exit", "return",
            "while", "for", "repeat", "do", "until", "with", "var", "globalvar", "not", "and", "or",
            "xor", "div", "mod", "enum", "try", "catch", "finally", "throw", "new", "delete",
            "function", "static", "constructor", "begin", "end", "self", "other", "all", "noone", "global"
        };

        private static bool IsValidRefactorIdentifier(string name)
        {
            if (string.IsNullOrEmpty(name) || RefactorKeywords.Contains(name))
                return false;
            if (!char.IsAsciiLetter(name[0]) && name[0] != '_')
                return false;
            for (int i = 1; i < name.Length; i++)
            {
                if (!char.IsAsciiLetterOrDigit(name[i]) && name[i] != '_')
                    return false;
            }
            return true;
        }

        /// <summary>
        /// Replaces all whole-word occurrences of <paramref name="oldWord"/> in the current document,
        /// without marking the code as edited (the underlying bytecode is unchanged).
        /// </summary>
        private void ReplaceWordInCurrentDocument(string oldWord, string newWord, GmlRefactoring.IdentifierMatch match)
        {
            if (DecompiledEditor.Document is null)
                return;

            string text = DecompiledEditor.Text;
            IReadOnlyList<(int Offset, int Length)> occurrences = GmlRefactoring.FindIdentifierOccurrences(text, oldWord, match);
            if (occurrences.Count == 0)
                return;

            bool wasChanged = DecompiledChanged;
            bool wasFocused = DecompiledFocused;
            _isLoadingCode = true;
            try
            {
                DecompiledEditor.Document.BeginUpdate();
                for (int i = occurrences.Count - 1; i >= 0; i--)
                {
                    (int offset, int length) = occurrences[i];
                    DecompiledEditor.Document.Replace(offset, length, newWord);
                }
                DecompiledEditor.Document.EndUpdate();
            }
            finally
            {
                _isLoadingCode = false;
            }
            DecompiledChanged = wasChanged;
            DecompiledFocused = wasFocused;

            if (Settings.Instance?.ChangeTrackingEnabled ?? true)
            {
                if (_decompiledModifiedRenderer.OriginalText is string original)
                {
                    _decompiledModifiedRenderer.SetOriginalText(
                        GmlRefactoring.ReplaceIdentifier(original, oldWord, newWord, match), DecompiledEditor.Document);
                }
                if (wasChanged)
                    _decompiledModifiedRenderer.MarkDirty();
            }
        }

        private async void RefactorEncapsulateAsScript()
        {
            if (!CanRefactorDecompiled())
                return;

            UndertaleData data = mainWindow.Data;
            UndertaleCode currentCode = DataContext as UndertaleCode;
            if (currentCode is null || currentCode.ParentEntry is not null)
                return;

            int selectionStart = _contextMenuSelectionLength > 0 ? _contextMenuSelectionStart : DecompiledEditor.SelectionStart;
            int selectionLength = _contextMenuSelectionLength > 0 ? _contextMenuSelectionLength : DecompiledEditor.SelectionLength;
            if (selectionLength <= 0)
            {
                ShowRefactorError(LocalizationSource.GetString("Editor_Script_NoSelection"));
                return;
            }

            string selected = DecompiledEditor.Document.GetText(selectionStart, selectionLength);
            if (string.IsNullOrWhiteSpace(selected))
            {
                ShowRefactorError(LocalizationSource.GetString("Editor_Script_NoSelection"));
                return;
            }

            string scriptName = mainWindow.ScriptInputDialog(
                LocalizationSource.GetString("Editor_Script_NameTitle"),
                LocalizationSource.GetString("Editor_Script_NameLabel"),
                "scr_new_script",
                LocalizationSource.GetString("Common_Cancel"),
                LocalizationSource.GetString("Common_OK"),
                false, false);
            if (scriptName is null)
                return;
            scriptName = scriptName.Trim();
            if (!IsValidRefactorIdentifier(scriptName))
            {
                ShowRefactorError(string.Format(LocalizationSource.GetString("Editor_Refactor_InvalidName"), scriptName));
                return;
            }
            if (data.Scripts.Any(s => s?.Name?.Content == scriptName))
            {
                ShowRefactorError(string.Format(LocalizationSource.GetString("Editor_Refactor_NameExists"), scriptName));
                return;
            }

            bool modern = data.IsVersionAtLeast(2, 3);
            string newline = DecompiledEditor.Text.Contains("\r\n") ? "\r\n" : "\n";
            string codeName = (modern ? "gml_GlobalScript_" : "gml_Script_") + scriptName;
            string source;
            if (modern)
            {
                string body = GmlRefactoring.IndentBlock(selected, "    ", newline);
                source = "function " + scriptName + "()" + newline + "{" + newline +
                         (body.Length > 0 ? body + newline : "") + "}";
            }
            else
            {
                source = selected;
            }

            UndertaleScript script = new() { Name = data.Strings.MakeString(scriptName, true) };
            UndertaleCode codeEntry = UndertaleCode.CreateEmptyEntry(data, data.Strings.MakeString(codeName, true));
            script.Code = codeEntry;
            data.Scripts.Add(script);

            UndertaleGlobalInit globalInit = null;
            if (modern && data.GlobalInitScripts is not null)
            {
                globalInit = new UndertaleGlobalInit() { Code = codeEntry };
                data.GlobalInitScripts.Add(globalInit);
            }
            UndertaleFunction scriptFunction = null;
            if (!modern)
                scriptFunction = data.Functions.Define(scriptName, data.Strings);

            bool compiled = await CompileCodeEntryAsync(codeEntry, source);
            if (!compiled)
            {
                // Roll back the partially created assets so the user can retry.
                data.Scripts.Remove(script);
                data.Code.Remove(codeEntry);
                if (data.CodeLocals is not null)
                {
                    UndertaleCodeLocals locals = data.CodeLocals.FirstOrDefault(l => l?.Name == codeEntry.Name);
                    if (locals is not null)
                        data.CodeLocals.Remove(locals);
                }
                if (globalInit is not null)
                    data.GlobalInitScripts.Remove(globalInit);
                if (scriptFunction is not null)
                    data.Functions.Remove(scriptFunction);
                return;
            }

            string call = scriptName + "()";
            DecompiledFocused = true;
            DecompiledEditor.Document.Replace(selectionStart, selectionLength, call);
            DecompiledEditor.Select(selectionStart, call.Length);
            DecompiledEditor.TextArea.Caret.Offset = selectionStart + call.Length;
            DecompiledEditor.TextArea.Focus();

            try
            {
                mainWindow.Project?.MarkAssetForExport(script);
                mainWindow.Project?.MarkAssetForExport(codeEntry);
            }
            catch
            {
                // Project export tracking is best-effort.
            }
            try
            {
                GlobalDecompileContext.BuildGlobalFunctionCache(data);
            }
            catch
            {
                // Function cache rebuild is best-effort.
            }
            GmlLanguageService.InvalidateParseContext(data);
        }

        private async Task<bool> CompileCodeEntryAsync(UndertaleCode codeEntry, string source)
        {
            string originalSource = source;
            CompileResult compileResult = new();
            string rootException = null;
            var dispatcher = Dispatcher;

            await Task.Run(() =>
            {
                try
                {
                    CompileGroup group = new(mainWindow.Data)
                    {
                        MainThreadAction = (f) => { dispatcher.Invoke(() => f()); }
                    };
                    if (Settings.Instance?.EnableQmSugar ?? true)
                        source = UndertaleModLib.QmSupport.QmSugarProcessor.Transform(source).Text;
                    group.QueueCodeReplace(codeEntry, source);
                    compileResult = group.Compile();
                }
                catch (Exception ex)
                {
                    rootException = ex.ToString();
                }
            });

            if (rootException is not null)
            {
                mainWindow.ShowError(Truncate(rootException, 512), LocalizationSource.GetString("Dialog_CompilerError"));
                return false;
            }
            if (!compileResult.Successful)
            {
                mainWindow.ShowError(Truncate(compileResult.PrintAllErrors(false), 512), LocalizationSource.GetString("Dialog_CompilerError"));
                return false;
            }

            if (mainWindow.Data is not null && codeEntry?.Name?.Content is string entryName)
            {
                string bytecodeHash = UndertaleModLib.Qmd.QmdBytecodeFingerprint.Compute(mainWindow.Data, codeEntry);
                mainWindow.Data.ToolInfo.Qmd.RecordCompiledSource(entryName, bytecodeHash, originalSource);
            }
            return true;
        }

        private void RefactorConvertSwitchToIfElse()
        {
            if (!CanRefactorDecompiled())
                return;

            int selectionStart = GetRefactorAnchorOffset();
            int selectionLength = _contextMenuSelectionLength;
            if (GmlRefactoring.TrySwitchToIfElse(DecompiledEditor.Text, selectionStart, selectionLength,
                                                 out GmlRefactoring.TextEdit edit, out string error))
            {
                ApplyRefactoringEdit(edit);
            }
            else
            {
                mainWindow.ShowError(string.Format(LocalizationSource.GetString("Editor_Convert_Error"), error),
                                     LocalizationSource.GetString("Editor_Refactor"));
            }
        }

        private void RefactorConvertIfElseToSwitch()
        {
            if (!CanRefactorDecompiled())
                return;

            int selectionStart = GetRefactorAnchorOffset();
            int selectionLength = _contextMenuSelectionLength;
            if (GmlRefactoring.TryIfElseToSwitch(DecompiledEditor.Text, selectionStart, selectionLength,
                                                 out GmlRefactoring.TextEdit edit, out string error))
            {
                ApplyRefactoringEdit(edit);
            }
            else
            {
                mainWindow.ShowError(string.Format(LocalizationSource.GetString("Editor_Convert_Error"), error),
                                     LocalizationSource.GetString("Editor_Refactor"));
            }
        }

        private void ApplySurroundTemplate(string template)
        {
            if (!CanRefactorDecompiled())
                return;

            int selectionStart = GetRefactorAnchorOffset();
            int selectionLength = _contextMenuSelectionLength;
            if (GmlRefactoring.TrySurround(DecompiledEditor.Text, selectionStart, selectionLength, template,
                                           out GmlRefactoring.TextEdit edit, out string error))
            {
                ApplyRefactoringEdit(edit);
            }
            else
            {
                mainWindow.ShowError(string.Format(LocalizationSource.GetString("Editor_Convert_Error"), error),
                                     LocalizationSource.GetString("Editor_SurroundWith"));
            }
        }

        private void ApplyRefactoringEdit(GmlRefactoring.TextEdit edit)
        {
            DecompiledFocused = true;
            DecompiledEditor.Document.Replace(edit.Offset, edit.Length, edit.NewText);
            DecompiledEditor.Select(edit.SelectionOffset, edit.SelectionLength);
            DecompiledEditor.TextArea.Caret.Offset = edit.SelectionOffset + edit.SelectionLength;
            DecompiledEditor.TextArea.Focus();
        }

        private void LoadGMLHighlighting(bool isDark)
        {
            using (Stream stream = this.GetType().Assembly.GetManifestResourceStream("UndertaleModTool.Resources.GML.xshd"))
            {
                using (XmlTextReader reader = new XmlTextReader(stream))
                {
                    var def = HighlightingLoader.Load(reader, HighlightingManager.Instance);
                    if (mainWindow.Data.GeneralInfo.Major < 2)
                    {
                        foreach (var span in def.MainRuleSet.Spans)
                        {
                            string expr = span.StartExpression.ToString();
                            if (expr == "\"" || expr == "'")
                            {
                                span.RuleSet.Spans.Clear();
                            }
                        }
                    }
                    ApplySyntaxTheme(def, isDark);
                    DecompiledEditor.SyntaxHighlighting = def;
                }
            }
        }

        private void LoadVMASMHighlighting(bool isDark)
        {
            using (Stream stream = this.GetType().Assembly.GetManifestResourceStream("UndertaleModTool.Resources.VMASM.xshd"))
            {
                using (XmlTextReader reader = new XmlTextReader(stream))
                {
                    var def = HighlightingLoader.Load(reader, HighlightingManager.Instance);
                    ApplySyntaxTheme(def, isDark);
                    DisassemblyEditor.SyntaxHighlighting = def;
                }
            }
        }

        private void ApplyEditorTheme(bool isDark)
        {
            ApplyEditorBackground();

            void ApplyTo(TextEditor editor)
            {
                editor.Foreground = isDark
                    ? new SolidColorBrush(Color.FromRgb(0xC0, 0xC0, 0xC0))
                    : new SolidColorBrush(Colors.Black);
                editor.LineNumbersForeground = isDark
                    ? new SolidColorBrush(Color.FromRgb(0xDB, 0xDB, 0xDB))
                    : new SolidColorBrush(Color.FromRgb(0x2B, 0x2B, 0x2B));

                TextArea textArea = editor.TextArea;
                if (textArea is null)
                    return;

                textArea.TextView.CurrentLineBackground = isDark
                    ? new SolidColorBrush(Color.FromRgb(60, 60, 60))
                    : new SolidColorBrush(Color.FromRgb(230, 230, 230));
                textArea.TextView.CurrentLineBorder = new Pen() { Thickness = 0 };
                textArea.SelectionBrush = isDark
                    ? new SolidColorBrush(Color.FromRgb(100, 100, 100))
                    : new SolidColorBrush(Color.FromRgb(180, 210, 255));
                textArea.SelectionForeground = null;
                textArea.SelectionBorder = null;
                textArea.SelectionCornerRadius = 0;
            }

            ApplyTo(DecompiledEditor);
            ApplyTo(DisassemblyEditor);

            _decompiledNameGenerator?.UpdateBrushTheme(isDark);
            _disassemblyNameGenerator?.UpdateBrushTheme(isDark);

            // Theme the results (errors/references) panel
            if (ResultsPanel is not null)
            {
                Color panelBg = isDark ? Color.FromRgb(45, 45, 48) : Color.FromRgb(240, 240, 240);
                Color panelBorder = isDark ? Color.FromRgb(60, 60, 60) : Color.FromRgb(180, 180, 180);
                Color panelText = isDark ? Colors.White : Colors.Black;
                ResultsPanel.Background = new SolidColorBrush(panelBg);
                ResultsPanel.BorderBrush = new SolidColorBrush(panelBorder);
                ResultsHeaderText.Foreground = new SolidColorBrush(panelText);
                ResultsListBox.Background = isDark
                    ? new SolidColorBrush(Color.FromRgb(30, 30, 30))
                    : new SolidColorBrush(Colors.White);
                ResultsListBox.Foreground = new SolidColorBrush(panelText);
            }
        }

        /// <summary>
        /// Re-applies the syntax highlighting and editor colors for the given theme.
        /// </summary>
        public void ApplyTheme(bool isDark)
        {
            LoadGMLHighlighting(isDark);
            LoadVMASMHighlighting(isDark);
            ApplyEditorTheme(isDark);
        }

        private void ApplySettingsToEditors()
        {
            var settings = Settings.Instance;
            if (settings == null) return;

            WordWrapCheck.IsChecked = settings.CodeEditorWordWrap;
            ShowWhitespaceCheck.IsChecked = settings.CodeEditorShowWhitespace;
            ShowHoverInfoCheck.IsChecked = settings.CodeEditorShowHoverInfo;
            AutoDiagnosticsCheck.IsChecked = settings.CodeEditorAutoDiagnostics;
            ArgumentCountCheck.IsChecked = settings.CodeEditorCheckArgumentCount;

            DecompiledEditor.WordWrap = settings.CodeEditorWordWrap;
            DisassemblyEditor.WordWrap = settings.CodeEditorWordWrap;

            DecompiledEditor.Options.ShowSpaces = settings.CodeEditorShowWhitespace;
            DecompiledEditor.Options.ShowTabs = settings.CodeEditorShowWhitespace;
            DisassemblyEditor.Options.ShowSpaces = settings.CodeEditorShowWhitespace;
            DisassemblyEditor.Options.ShowTabs = settings.CodeEditorShowWhitespace;
        }

        /// <summary>
        /// Applies editor options from <see cref="Settings"/> to the current editor state
        /// (word wrap, whitespace, hover, auto-diagnostics). Called from the Edit menu.
        /// </summary>
        public void ApplyEditorOptionsFromSettings()
        {
            ApplySettingsToEditors();
            ApplyAutoDiagnosticsState();
        }

        private void WordWrapCheck_Changed(object sender, RoutedEventArgs e)
        {
            if (DecompiledEditor == null) return;
            bool value = WordWrapCheck.IsChecked ?? true;
            DecompiledEditor.WordWrap = value;
            DisassemblyEditor.WordWrap = value;
            if (Settings.Instance != null)
            {
                Settings.Instance.CodeEditorWordWrap = value;
                Settings.Save();
            }
        }

        private void ShowWhitespaceCheck_Changed(object sender, RoutedEventArgs e)
        {
            if (DecompiledEditor == null) return;
            bool value = ShowWhitespaceCheck.IsChecked ?? false;
            DecompiledEditor.Options.ShowSpaces = value;
            DecompiledEditor.Options.ShowTabs = value;
            DisassemblyEditor.Options.ShowSpaces = value;
            DisassemblyEditor.Options.ShowTabs = value;
            if (Settings.Instance != null)
            {
                Settings.Instance.CodeEditorShowWhitespace = value;
                Settings.Save();
            }
        }

        private void ShowHoverInfoCheck_Changed(object sender, RoutedEventArgs e)
        {
            if (Settings.Instance == null) return;
            bool value = ShowHoverInfoCheck.IsChecked ?? true;
            Settings.Instance.CodeEditorShowHoverInfo = value;
            Settings.Save();
            if (!value)
                CloseHoverPopup();
        }

        private void AutoDiagnosticsCheck_Changed(object sender, RoutedEventArgs e)
        {
            // The XAML default IsChecked="True" fires this event during InitializeComponent(),
            // before the editor fields are ready, so guard against that.
            if (DecompiledEditor == null)
                return;
            if (Settings.Instance == null) return;
            bool value = AutoDiagnosticsCheck.IsChecked ?? true;
            Settings.Instance.CodeEditorAutoDiagnostics = value;
            Settings.Save();
            ApplyAutoDiagnosticsState();
        }

        /// <summary>
        /// Applies the "auto check errors" setting: when disabled, stops the background
        /// parser and clears any shown diagnostics; when enabled, re-runs diagnostics.
        /// </summary>
        private void ApplyAutoDiagnosticsState()
        {
            bool enabled = Settings.Instance?.CodeEditorAutoDiagnostics ?? true;
            if (!enabled)
            {
                _diagnosticsTimer?.Stop();
                _diagnosticsCancellation?.Cancel();
                _diagnosticsRenderer?.SetDiagnostics(Array.Empty<GmlDiagnostic>(), DecompiledEditor?.Document);
                if (_lastResultMode == ResultMode.Errors)
                    HideResultsPanel();
                return;
            }

            if (DecompiledEditor is null || DecompiledEditor.IsReadOnly || !IsLoaded)
                return;

            _ = RunDiagnosticsAsync();
        }

        private void ArgumentCountCheck_Changed(object sender, RoutedEventArgs e)
        {
            if (DecompiledEditor == null)
                return;
            if (Settings.Instance == null) return;
            bool value = ArgumentCountCheck.IsChecked ?? true;
            Settings.Instance.CodeEditorCheckArgumentCount = value;
            Settings.Save();

            // Re-run diagnostics so the blue argument-mismatch warnings appear/disappear immediately
            if (Settings.Instance?.CodeEditorAutoDiagnostics ?? true)
                _ = RunDiagnosticsAsync();
        }

        private void InitializeHoverPopup()
        {
            _hoverPopup = new Popup
            {
                StaysOpen = true,
                AllowsTransparency = true,
                Placement = PlacementMode.Mouse,
                PopupAnimation = PopupAnimation.None
            };

            _hoverTimer = new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(HoverDelayMs)
            };
            _hoverTimer.Tick += HoverTimer_Tick;

            DecompiledEditor.TextArea.MouseMove += TextArea_MouseMove;
            DecompiledEditor.TextArea.MouseLeave += TextArea_MouseLeave;
            DisassemblyEditor.TextArea.MouseMove += TextArea_MouseMove;
            DisassemblyEditor.TextArea.MouseLeave += TextArea_MouseLeave;

            DecompiledEditor.TextArea.TextView.ScrollOffsetChanged += TextView_ScrollOffsetChanged;
            DisassemblyEditor.TextArea.TextView.ScrollOffsetChanged += TextView_ScrollOffsetChanged;
        }

        private void TextView_ScrollOffsetChanged(object sender, EventArgs e)
        {
            _hoverTimer.Stop();
            CloseHoverPopup();
        }

        private void TextArea_MouseMove(object sender, MouseEventArgs e)
        {
            if (!Settings.Instance.CodeEditorShowHoverInfo)
            {
                CloseHoverPopup();
                return;
            }

            _hoverTextArea = sender as TextArea;

            int currentOffset = GetOffsetFromMousePosition(_hoverTextArea);

            // After a click-through of an open tooltip, keep it closed while the mouse
            // stays on the same spot (e.g. while its context menu is being used).
            if (_hoverSuppressOffset >= 0)
            {
                if (currentOffset == _hoverSuppressOffset || currentOffset < 0)
                    return;
                _hoverSuppressOffset = -1;
            }

            if (_hoverPopup.IsOpen && _hoverSectionStart >= 0 && currentOffset >= 0)
            {
                if (currentOffset >= _hoverSectionStart && currentOffset < _hoverSectionStart + _hoverSectionLength)
                    return;
            }

            if (currentOffset == _lastHoverOffset && _hoverTimer.IsEnabled)
                return;

            _lastHoverOffset = currentOffset;
            _hoverTimer.Stop();
            CloseHoverPopup();
            _hoverTimer.Start();
        }

        private void TextArea_MouseLeave(object sender, MouseEventArgs e)
        {
            _hoverTextArea = null;
            _lastHoverOffset = -1;
            _hoverSuppressOffset = -1;
            _hoverTimer.Stop();
            CloseHoverPopup();
        }

        private int GetOffsetFromMousePosition(TextArea textArea)
        {
            Point pos = Mouse.GetPosition(textArea.TextView);
            pos.X += textArea.TextView.ScrollOffset.X;
            pos.Y += textArea.TextView.ScrollOffset.Y;

            TextViewPosition? textViewPos = textArea.TextView.GetPosition(pos);
            if (textViewPos == null) return -1;

            int line = textViewPos.Value.Line;
            int column = textViewPos.Value.Column;

            if (line < 1 || line > textArea.Document.LineCount) return -1;

            var docLine = textArea.Document.GetLineByNumber(line);
            return docLine.Offset + Math.Min(column - 1, docLine.Length);
        }

        private void HoverTimer_Tick(object sender, EventArgs e)
        {
            _hoverTimer.Stop();

            if (_hoverPopup.IsOpen)
                return;

            TextArea textArea = _hoverTextArea;
            if (textArea == null) return;

            UndertaleData data = mainWindow.Data;
            if (data == null) return;

            int offset = GetOffsetFromMousePosition(textArea);
            if (offset < 0 || offset >= textArea.Document.TextLength) return;

            int sectionStart = -1, sectionLength = 0;
            var hoverContent = BuildHoverContent(textArea, offset, data, ref sectionStart, ref sectionLength);
            if (hoverContent == null) return;

            _hoverSectionStart = sectionStart;
            _hoverSectionLength = sectionLength;
            _hoverPopup.Child = hoverContent;
            if (hoverContent is FrameworkElement hoverContentRoot)
            {
                // The tooltip lives in its own popup window, so a mouse press over it would
                // be swallowed by that window instead of reaching the editor (breaking e.g.
                // the right-click menus on numbers/identifiers). Replay such presses on the
                // editor (see HoverPopupChild_PreviewMouseDown).
                hoverContentRoot.AddHandler(Mouse.PreviewMouseDownEvent,
                    new MouseButtonEventHandler(HoverPopupChild_PreviewMouseDown), true);
            }
            _hoverPopup.IsOpen = true;
        }

        private void CloseHoverPopup()
        {
            if (_hoverPopup != null && _hoverPopup.IsOpen)
                _hoverPopup.IsOpen = false;
            _hoverSectionStart = -1;
            _hoverSectionLength = 0;
            _lastHoverOffset = -1;
        }

        /// <summary>
        /// A mouse press over the visible hover tooltip would normally be eaten by the
        /// tooltip's popup window. Close the tooltip and replay the press on the editor,
        /// so context menus (right-click on numbers/names) and caret placement keep working.
        /// </summary>
        private void HoverPopupChild_PreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            TextArea textArea = _hoverTextArea;

            int clickedOffset = textArea != null ? GetOffsetFromMousePosition(textArea) : -1;
            CloseHoverPopup();
            _hoverSuppressOffset = clickedOffset;

            TextView view = textArea?.TextView;
            if (view == null)
                return;

            var replayArgs = new MouseButtonEventArgs(e.MouseDevice, e.Timestamp, e.ChangedButton)
            {
                RoutedEvent = Mouse.MouseDownEvent,
                Source = view
            };
            view.RaiseEvent(replayArgs);

            if (!replayArgs.Handled && e.ChangedButton == Input.MouseButton.Left)
            {
                // Let AvalonEdit's selection handler place the caret / start a selection
                var selectionArgs = new MouseButtonEventArgs(e.MouseDevice, e.Timestamp, e.ChangedButton)
                {
                    RoutedEvent = UIElement.MouseLeftButtonDownEvent,
                    Source = textArea
                };
                textArea.RaiseEvent(selectionArgs);
            }

            e.Handled = true;
        }

        private Border BuildHoverContent(TextArea textArea, int offset, UndertaleData data, ref int sectionStart, ref int sectionLength)
        {
            IHighlighter highlighter = textArea.GetService(typeof(IHighlighter)) as IHighlighter;
            if (highlighter == null)
            {
                TextEditor editor = textArea == DecompiledEditor.TextArea ? DecompiledEditor : DisassemblyEditor;
                highlighter = editor.TextArea.GetService(typeof(IHighlighter)) as IHighlighter;
            }
            if (highlighter == null) return null;

            int lineNum = textArea.Document.GetLineByOffset(offset).LineNumber;
            HighlightedLine highlighted;
            try
            {
                highlighted = highlighter.HighlightLine(lineNum);
            }
            catch
            {
                return null;
            }

            var docLine = textArea.Document.GetLineByNumber(lineNum);
            int lineStartOffset = docLine.Offset;
            int lineEndOffset = docLine.EndOffset;
            string lineText = textArea.Document.GetText(docLine.Offset, docLine.Length);

            foreach (var section in highlighted.Sections)
            {
                if (section.Offset < lineStartOffset || section.Offset > lineEndOffset)
                    continue;

                if (offset < section.Offset || offset >= section.Offset + section.Length)
                    continue;

                string sectionText = textArea.Document.GetText(section.Offset, section.Length);

                if (section.Color.Name == "Number")
                {
                    sectionStart = section.Offset;
                    sectionLength = section.Length;
                    return AppendInferredArgumentHover(BuildNumberHoverContent(sectionText, data), sectionText, lineText, offset - lineStartOffset, data);
                }

                if (section.Color.Name == "Identifier" || section.Color.Name == "Function" || section.Color.Name == "QmFunction")
                {
                    sectionStart = section.Offset;
                    sectionLength = section.Length;
                    bool isFunction = section.Color.Name != "Identifier";
                    string hoverName = sectionText;
                    if (section.Color.Name == "QmFunction")
                    {
                        if (sectionText.StartsWith("qm.", StringComparison.Ordinal))
                            hoverName = "qm_" + sectionText.Substring(3);
                        else if (sectionText.StartsWith("ql.", StringComparison.Ordinal))
                            hoverName = "ql_" + sectionText.Substring(3);
                    }
                    return AppendInferredFunctionTypesHover(BuildNameHoverContent(hoverName, data, isFunction), sectionText, data);
                }
            }

            return null;
        }

        private Border BuildNumberHoverContent(string numText, UndertaleData data)
        {
            if (!int.TryParse(numText, out int id))
                return null;

            List<UndertaleObject> possibleObjects = new();
            if (id >= 0)
            {
                if (id < data.Sprites.Count && data.Sprites[id] != null) possibleObjects.Add(data.Sprites[id]);
                if (id < data.Rooms.Count && data.Rooms[id] != null) possibleObjects.Add(data.Rooms[id]);
                if (id < data.GameObjects.Count && data.GameObjects[id] != null) possibleObjects.Add(data.GameObjects[id]);
                if (id < data.Backgrounds.Count && data.Backgrounds[id] != null) possibleObjects.Add(data.Backgrounds[id]);
                if (id < data.Scripts.Count && data.Scripts[id] != null) possibleObjects.Add(data.Scripts[id]);
                if (id < data.Paths.Count && data.Paths[id] != null) possibleObjects.Add(data.Paths[id]);
                if (id < data.Fonts.Count && data.Fonts[id] != null) possibleObjects.Add(data.Fonts[id]);
                if (id < data.Sounds.Count && data.Sounds[id] != null) possibleObjects.Add(data.Sounds[id]);
                if (id < data.Shaders.Count && data.Shaders[id] != null) possibleObjects.Add(data.Shaders[id]);
                if (id < data.Timelines.Count && data.Timelines[id] != null) possibleObjects.Add(data.Timelines[id]);
                if (id < (data.AnimationCurves?.Count ?? 0) && data.AnimationCurves[id] != null) possibleObjects.Add(data.AnimationCurves[id]);
                if (id < (data.Sequences?.Count ?? 0) && data.Sequences[id] != null) possibleObjects.Add(data.Sequences[id]);
                if (id < (data.ParticleSystems?.Count ?? 0) && data.ParticleSystems[id] != null) possibleObjects.Add(data.ParticleSystems[id]);
            }

            StackPanel panel = new() { MaxWidth = 320 };
            bool isDarkMode = Settings.IsCodeEditorDark;
            Brush textBrush = isDarkMode ? Brushes.White : Brushes.Black;
            Brush subTextBrush = isDarkMode ? Brushes.LightGray : Brushes.DarkGray;

            if (possibleObjects.Count > 0)
            {
                foreach (UndertaleObject obj in possibleObjects)
                {
                    DockPanel row = new();

                    if (obj is UndertaleSprite sprite && sprite.Textures.Count > 0)
                    {
                        var textureEntry = sprite.Textures[0];
                        if (textureEntry?.Texture != null)
                        {
                            try
                            {
                                var loader = new UndertaleCachedImageLoader();
                                ImageSource imgSrc = loader.Convert(textureEntry.Texture, null, null, null) as ImageSource;
                                if (imgSrc != null)
                                {
                                    Image img = new()
                                    {
                                        Source = imgSrc,
                                        MaxWidth = 64,
                                        MaxHeight = 64,
                                        Stretch = Stretch.Uniform,
                                        Margin = new Thickness(0, 2, 8, 2),
                                        VerticalAlignment = VerticalAlignment.Center
                                    };
                                    RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.NearestNeighbor);
                                    DockPanel.SetDock(img, Dock.Left);
                                    row.Children.Add(img);
                                }
                            }
                            catch { }
                        }
                    }

                    TextBlock text = new()
                    {
                        Text = obj.ToString().Replace("_", "__"),
                        Foreground = textBrush,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    row.Children.Add(text);
                    panel.Children.Add(row);
                }
            }

            if (id > 0x00050000)
            {
                DockPanel colorRow = new();
                System.Windows.Shapes.Rectangle colorRect = new()
                {
                    Width = 16,
                    Height = 16,
                    Fill = new SolidColorBrush(Color.FromRgb((byte)((id >> 16) & 0xFF), (byte)((id >> 8) & 0xFF), (byte)(id & 0xFF))),
                    Stroke = isDarkMode ? Brushes.Gray : Brushes.DarkGray,
                    StrokeThickness = 1,
                    Margin = new Thickness(0, 2, 8, 2),
                    VerticalAlignment = VerticalAlignment.Center
                };
                DockPanel.SetDock(colorRect, Dock.Left);
                colorRow.Children.Add(colorRect);

                TextBlock colorText = new()
                {
                    Text = string.Format(LocalizationSource.GetString("Editor_Color"), "0x" + id.ToString("X6")),
                    Foreground = textBrush,
                    VerticalAlignment = VerticalAlignment.Center
                };
                colorRow.Children.Add(colorText);
                panel.Children.Add(colorRow);
            }

            BuiltinList list = data.BuiltinList;
            var constKey = list.Constants.FirstOrDefault(x => x.Value == (double)id).Key;
            if (constKey != null)
            {
                TextBlock constText = new()
                {
                    Text = string.Format(LocalizationSource.GetString("Editor_ConstantLabel"), constKey),
                    Foreground = textBrush
                };
                panel.Children.Add(constText);
            }

            TextBlock numLabel = new()
            {
                Text = string.Format(LocalizationSource.GetString("Editor_NumberLabel"), id),
                Foreground = subTextBrush
            };
            panel.Children.Add(numLabel);

            if (panel.Children.Count == 1 && panel.Children[0] == numLabel)
                return null;

            return CreateHoverBorder(panel);
        }

        private Border BuildNameHoverContent(string nameText, UndertaleData data, bool isFunc)
        {
            UndertaleNamedResource val = null;

            if (isFunc)
            {
                if (!data.IsVersionAtLeast(2, 3))
                    ScriptsDict.TryGetValue(nameText, out val);
                if (val == null)
                {
                    FunctionsDict.TryGetValue(nameText, out val);
                    if (data.IsVersionAtLeast(2, 3) && val != null)
                    {
                        if (CodeDict.TryGetValue(val.Name.Content, out _))
                            val = null;
                    }
                }
                if (val == null)
                {
                    if (data.BuiltinList.Functions.ContainsKey(nameText) || GmlSpecLoader.GetFunction(nameText) != null)
                    {
                        return BuildBuiltinFunctionHover(nameText);
                    }
                }
            }
            else
            {
                NamedObjDict.TryGetValue(nameText, out val);
                if (data.IsVersionAtLeast(2, 3) && val is UndertaleScript)
                    val = null;
            }

            if (val == null)
            {
                if (data.BuiltinList.Constants.ContainsKey(nameText) || GmlSpecLoader.GetConstant(nameText) != null)
                {
                    return BuildBuiltinConstantHover(nameText);
                }

                if (data.BuiltinList.GlobalVars.ContainsKey(nameText) ||
                    data.BuiltinList.InstanceVars.ContainsKey(nameText) ||
                    data.BuiltinList.GlobalArrayVars.ContainsKey(nameText) ||
                    GmlSpecLoader.GetVariable(nameText) != null)
                {
                    return BuildBuiltinVariableHover(nameText);
                }

                if (!isFunc && GmlSpecLoader.GetFunction(nameText) != null)
                {
                    return BuildBuiltinFunctionHover(nameText);
                }

                return null;
            }

            if (val is UndertaleFunction && GmlSpecLoader.GetFunction(nameText) != null)
            {
                return BuildBuiltinFunctionHover(nameText);
            }

            if (GmlSpecLoader.GetConstant(nameText) != null)
            {
                return BuildBuiltinConstantHover(nameText);
            }

            if (GmlSpecLoader.GetVariable(nameText) != null)
            {
                return BuildBuiltinVariableHover(nameText);
            }

            StackPanel panel = new() { MaxWidth = 320 };
            bool isDarkMode = Settings.IsCodeEditorDark;
            Brush textBrush = isDarkMode ? Brushes.White : Brushes.Black;
            Brush subTextBrush = isDarkMode ? Brushes.LightGray : Brushes.DarkGray;

            if (val is UndertaleSprite sprite && sprite.Textures.Count > 0)
            {
                var textureEntry = sprite.Textures[0];
                if (textureEntry?.Texture != null)
                {
                    try
                    {
                        var loader = new UndertaleCachedImageLoader();
                        ImageSource imgSrc = loader.Convert(textureEntry.Texture, null, null, null) as ImageSource;
                        if (imgSrc != null)
                        {
                            Image img = new()
                            {
                                Source = imgSrc,
                                MaxWidth = 128,
                                MaxHeight = 128,
                                Stretch = Stretch.Uniform,
                                Margin = new Thickness(0, 2, 0, 4)
                            };
                            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.NearestNeighbor);
                            panel.Children.Add(img);
                        }
                    }
                    catch { }
                }
            }

            TextBlock nameBlock = new()
            {
                Text = val.ToString().Replace("_", "__"),
                Foreground = textBrush,
                FontWeight = FontWeights.Bold
            };
            panel.Children.Add(nameBlock);

            TextBlock typeBlock = new()
            {
                Text = val.GetType().Name,
                Foreground = subTextBrush,
                FontSize = 11
            };
            panel.Children.Add(typeBlock);

            if (ResourceIdDict.TryGetValue(val, out int resourceId))
            {
                TextBlock idBlock = new()
                {
                    Text = string.Format(LocalizationSource.GetString("Editor_ResourceIdLabel"), resourceId),
                    Foreground = subTextBrush,
                    FontSize = 11
                };
                panel.Children.Add(idBlock);
            }

            return CreateHoverBorder(panel);
        }

        private Border AppendInferredArgumentHover(Border hoverContent, string numText, string lineText, int offsetInLine, UndertaleData data)
        {
            if (!int.TryParse(numText, out int numberValue))
                return hoverContent;

            if (data?.GameSpecificRegistry?.MacroResolver is not GlobalMacroTypeResolver resolver)
                return hoverContent;

            if (!TryFindCallArgument(lineText, offsetInLine, out string functionName, out int argIndex))
                return hoverContent;

            if (GetResolvedFunctionArgType(resolver, functionName, out bool isInferred) is not IMacroTypeFunctionArgs argsType)
                return hoverContent;

            IMacroType[] perArgTypes = FunctionArgTypeInference.GetFunctionArgumentTypes(argsType);
            if (perArgTypes is null || argIndex >= perArgTypes.Length || perArgTypes[argIndex] is not IMacroType argType)
                return hoverContent;

            bool isDarkMode = Settings.IsCodeEditorDark;
            Brush textBrush = isDarkMode ? Brushes.White : Brushes.Black;
            Brush typeBrush = isDarkMode
                ? new SolidColorBrush(Color.FromRgb(78, 201, 176))
                : new SolidColorBrush(Color.FromRgb(0, 128, 0));

            StackPanel panel = hoverContent?.Child as StackPanel;
            if (panel is null)
            {
                panel = new StackPanel { MaxWidth = 320 };
            }

            TextBlock typeBlock = new()
            {
                Text = string.Format(LocalizationSource.GetString("Editor_InferredTypeLabel"), DescribeMacroType(argType)),
                Foreground = typeBrush,
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap
            };
            panel.Children.Add(typeBlock);

            string valueName = ResolveMacroValueName(argType, numberValue, data);
            if (valueName != null)
            {
                TextBlock valueBlock = new()
                {
                    Text = string.Format(LocalizationSource.GetString("Editor_ArgValueLabel"), numberValue, valueName),
                    Foreground = textBrush,
                    FontWeight = FontWeights.Bold
                };
                panel.Children.Add(valueBlock);
            }

            if (hoverContent is null)
                return CreateHoverBorder(panel);
            return hoverContent;
        }

        private Border AppendInferredFunctionTypesHover(Border hoverContent, string functionName, UndertaleData data)
        {
            if (hoverContent is null || functionName is null)
                return hoverContent;

            if (data?.GameSpecificRegistry?.MacroResolver is not GlobalMacroTypeResolver resolver)
                return hoverContent;

            if (GetResolvedFunctionArgType(resolver, functionName, out bool isInferred) is not IMacroTypeFunctionArgs argsType)
                return hoverContent;

            IMacroType[] perArgTypes = FunctionArgTypeInference.GetFunctionArgumentTypes(argsType);
            if (perArgTypes is null || perArgTypes.Length == 0)
                return hoverContent;

            string description = string.Join(", ", perArgTypes.Select(t => t is null ? "?" : DescribeMacroType(t)));
            if (description.Length > 120)
                description = description.Substring(0, 117) + "...";

            bool isDarkMode = Settings.IsCodeEditorDark;
            Brush typeBrush = isDarkMode
                ? new SolidColorBrush(Color.FromRgb(78, 201, 176))
                : new SolidColorBrush(Color.FromRgb(0, 128, 0));

            StackPanel panel = hoverContent.Child as StackPanel;
            if (panel is null)
                return hoverContent;

            TextBlock typesBlock = new()
            {
                Text = string.Format(LocalizationSource.GetString(isInferred ? "Editor_ArgTypesInferredLabel" : "Editor_ArgTypesLabel"), description),
                Foreground = typeBrush,
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap
            };
            panel.Children.Add(typesBlock);

            return hoverContent;
        }

        private IMacroType GetResolvedFunctionArgType(GlobalMacroTypeResolver resolver, string functionName, out bool isInferred)
        {
            string entryName = (DataContext as UndertaleCode)?.Name?.Content;
            return resolver.GetResolvedFunctionArgumentTypes(entryName, functionName, out isInferred);
        }

        /// <summary>
        /// Finds the enclosing function call and argument index for a position within a single line of code,
        /// using lightweight text scanning. Returns <see langword="false"/> when the position is not a
        /// plain integer argument of a call on that line.
        /// </summary>
        private static bool TryFindCallArgument(string lineText, int offsetInLine, out string functionName, out int argIndex)
        {
            functionName = null;
            argIndex = -1;
            if (string.IsNullOrEmpty(lineText) || offsetInLine <= 0 || offsetInLine > lineText.Length)
                return false;

            // Find the nearest '(' before the offset whose matching ')' is at or beyond the offset
            int open = -1;
            for (int i = offsetInLine - 1; i >= 0; i--)
            {
                if (lineText[i] != '(')
                    continue;

                int depth = 1;
                for (int j = i + 1; j < lineText.Length; j++)
                {
                    char c = lineText[j];
                    if (c == '(')
                        depth++;
                    else if (c == ')')
                        depth--;

                    if (depth == 0)
                    {
                        if (j >= offsetInLine)
                        {
                            open = i;
                        }
                        break;
                    }
                }
                if (open >= 0)
                    break;
            }
            if (open < 0)
                return false;

            // Extract the identifier immediately before '(' as the function name
            int nameStart = open;
            while (nameStart > 0 && (char.IsLetterOrDigit(lineText[nameStart - 1]) || lineText[nameStart - 1] == '_' || lineText[nameStart - 1] == '$'))
                nameStart--;
            if (nameStart == open)
                return false;
            functionName = lineText.Substring(nameStart, open - nameStart);

            // Count top-level commas between the '(' and the offset
            int nesting = 0;
            int commas = 0;
            for (int i = open + 1; i < offsetInLine; i++)
            {
                char c = lineText[i];
                if (c == '(' || c == '[' || c == '{')
                    nesting++;
                else if (c == ')' || c == ']' || c == '}')
                    nesting--;
                else if (c == ',' && nesting == 0)
                    commas++;
            }
            argIndex = commas;
            return true;
        }

        private static string DescribeMacroType(IMacroType type)
        {
            switch (type)
            {
                case FunctionArgsMacroType args:
                    return args.ArgumentCount + " args";
                case UnionMacroType union:
                    return DescribeMacroTypeList(union.GetTypes(), " | ");
                case IntersectMacroType intersect:
                    return DescribeMacroTypeList(intersect.GetTypes(), " & ");
                case EnumMacroType enumType:
                    return "Enum." + enumType.Name;
                case AssetMacroType asset:
                    return "Asset." + asset.Type;
                case MatchMacroType match:
                    return DescribeConditional(match.ConditionalTypeName, match.ConditionalValue, match.InnerType);
                case MatchNotMacroType match:
                    return DescribeConditional(match.ConditionalTypeName, match.ConditionalValue, match.InnerType, negated: true);
                case ConditionalMacroType conditional:
                    return conditional.InnerType != null ? DescribeMacroType(conditional.InnerType) : "Conditional";
                case ConstantsMacroType:
                    return "Constants";
                case VirtualKeyMacroType:
                    return "VirtualKey";
                case InstanceMacroType:
                    return "Instance";
                case ColorMacroType:
                    return "Color";
                case BooleanMacroType:
                    return "Boolean";
                case NoneMacroType:
                    return "None";
                case ArrayInitMacroType:
                    return "ArrayInit";
                default:
                    return type.GetType().Name;
            }
        }

        private static string DescribeConditional(string typeName, string value, IMacroType innerType, bool negated = false)
        {
            string condition = (typeName ?? "?") + (negated ? " ≠ " : " = ") + (value ?? "?");
            return innerType != null ? condition + ": " + DescribeMacroType(innerType) : condition;
        }

        private static string DescribeMacroTypeList(IReadOnlyList<IMacroType> types, string separator)
        {
            string description = string.Join(separator, types.Select(DescribeMacroType));
            if (description.Length > 60)
                description = description.Substring(0, 57) + "...";
            return description;
        }

        /// <summary>
        /// Resolves a numeric value against a macro type using the decompiler's own resolution logic,
        /// returning the resulting constant/asset name (e.g. 6 → "ev_mouse"), or <see langword="null"/>.
        /// </summary>
        private static string ResolveMacroValueName(IMacroType type, int value, UndertaleData data)
        {
            try
            {
                GlobalDecompileContext parseContext = GmlLanguageService.GetParseContext(data);
                UndertaleCode anyCode = data.Code?.FirstOrDefault(x => x != null);
                if (anyCode is null)
                    return null;

                DecompileContext context = new(parseContext, anyCode, new DecompileSettings());
                ASTCleaner cleaner = new(context);
                Int16Node node = new((short)value, true);
                IExpressionNode resolved = node.ResolveMacroType(cleaner, type);
                return resolved switch
                {
                    MacroValueNode macro => macro.ValueName,
                    AssetReferenceNode assetRef => parseContext.GetAssetName(assetRef.AssetType, assetRef.AssetId),
                    _ => null
                };
            }
            catch
            {
                return null;
            }
        }

        private Border CreateHoverBorder(UIElement content)
        {
            bool isDarkMode = Settings.IsCodeEditorDark;
            Brush bgBrush = isDarkMode
                ? new SolidColorBrush(Color.FromRgb(45, 45, 48))
                : new SolidColorBrush(Color.FromRgb(240, 240, 240));
            Brush borderBrush = isDarkMode
                ? new SolidColorBrush(Color.FromRgb(80, 80, 80))
                : new SolidColorBrush(Color.FromRgb(180, 180, 180));

            return new Border
            {
                Background = bgBrush,
                BorderBrush = borderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(8, 6, 8, 6),
                Child = content
            };
        }

        private Border BuildBuiltinFunctionHover(string nameText)
        {
            bool isDarkMode = Settings.IsCodeEditorDark;
            Brush textBrush = isDarkMode ? Brushes.White : Brushes.Black;
            Brush subTextBrush = isDarkMode ? Brushes.LightGray : Brushes.DarkGray;
            Brush paramBrush = isDarkMode
                ? new SolidColorBrush(Color.FromRgb(86, 156, 214))
                : new SolidColorBrush(Color.FromRgb(0, 0, 200));
            Brush typeBrush = isDarkMode
                ? new SolidColorBrush(Color.FromRgb(78, 201, 176))
                : new SolidColorBrush(Color.FromRgb(0, 128, 0));

            var specFunc = GmlSpecLoader.GetFunction(nameText);

            StackPanel panel = new() { MaxWidth = 400 };

            TextBlock sigBlock = new() { TextWrapping = TextWrapping.Wrap };
            sigBlock.Inlines.Add(new Run { Text = nameText, Foreground = textBrush, FontWeight = FontWeights.Bold });
            sigBlock.Inlines.Add(new Run { Text = "(", Foreground = textBrush });

            if (specFunc != null)
            {
                for (int i = 0; i < specFunc.Parameters.Count; i++)
                {
                    var p = specFunc.Parameters[i];
                    if (i > 0)
                        sigBlock.Inlines.Add(new Run { Text = ", ", Foreground = textBrush });

                    if (p.Optional)
                        sigBlock.Inlines.Add(new Run { Text = "[", Foreground = subTextBrush });

                    sigBlock.Inlines.Add(new Run { Text = p.Name, Foreground = paramBrush });
                    sigBlock.Inlines.Add(new Run { Text = ": ", Foreground = subTextBrush });
                    sigBlock.Inlines.Add(new Run { Text = p.Type, Foreground = typeBrush });

                    if (p.Optional)
                        sigBlock.Inlines.Add(new Run { Text = "]", Foreground = subTextBrush });
                }
            }

            sigBlock.Inlines.Add(new Run { Text = ")", Foreground = textBrush });

            if (specFunc != null && !string.IsNullOrEmpty(specFunc.ReturnType) && specFunc.ReturnType != "Undefined")
            {
                sigBlock.Inlines.Add(new Run { Text = " → ", Foreground = subTextBrush });
                sigBlock.Inlines.Add(new Run { Text = specFunc.ReturnType, Foreground = typeBrush });
            }

            panel.Children.Add(sigBlock);

            if (specFunc != null && !string.IsNullOrEmpty(specFunc.Description))
            {
                panel.Children.Add(new Separator
                {
                    Margin = new Thickness(0, 4, 0, 4),
                    Background = isDarkMode
                        ? new SolidColorBrush(Color.FromRgb(80, 80, 80))
                        : new SolidColorBrush(Color.FromRgb(180, 180, 180))
                });

                TextBlock descBlock = new()
                {
                    Text = specFunc.Description,
                    Foreground = subTextBrush,
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = 11
                };
                panel.Children.Add(descBlock);

                if (specFunc.Parameters.Count > 0)
                {
                    bool hasParamDesc = specFunc.Parameters.Any(p => !string.IsNullOrEmpty(p.Description));
                    if (hasParamDesc)
                    {
                        panel.Children.Add(new Separator
                        {
                            Margin = new Thickness(0, 4, 0, 2),
                            Background = isDarkMode
                                ? new SolidColorBrush(Color.FromRgb(80, 80, 80))
                                : new SolidColorBrush(Color.FromRgb(180, 180, 180))
                        });

                        foreach (var p in specFunc.Parameters)
                        {
                            if (string.IsNullOrEmpty(p.Description)) continue;

                            TextBlock paramBlock = new()
                            {
                                TextWrapping = TextWrapping.Wrap,
                                FontSize = 11
                            };
                            paramBlock.Inlines.Add(new Run { Text = p.Name, Foreground = paramBrush, FontWeight = FontWeights.Medium });
                            paramBlock.Inlines.Add(new Run { Text = ": " + p.Type, Foreground = typeBrush });
                            paramBlock.Inlines.Add(new Run { Text = " — " + p.Description, Foreground = subTextBrush });
                            panel.Children.Add(paramBlock);
                        }
                    }
                }
            }
            else
            {
                TextBlock labelBlock = new()
                {
                    Text = LocalizationSource.GetString("Editor_BuiltinFunction"),
                    Foreground = subTextBrush,
                    FontSize = 11
                };
                panel.Children.Add(labelBlock);
            }

            return CreateHoverBorder(panel);
        }

        private Border BuildBuiltinVariableHover(string nameText)
        {
            bool isDarkMode = Settings.IsCodeEditorDark;
            Brush textBrush = isDarkMode ? Brushes.White : Brushes.Black;
            Brush subTextBrush = isDarkMode ? Brushes.LightGray : Brushes.DarkGray;
            Brush typeBrush = isDarkMode
                ? new SolidColorBrush(Color.FromRgb(78, 201, 176))
                : new SolidColorBrush(Color.FromRgb(0, 128, 0));

            var specVar = GmlSpecLoader.GetVariable(nameText);

            StackPanel panel = new() { MaxWidth = 400 };

            TextBlock sigBlock = new() { TextWrapping = TextWrapping.Wrap };
            sigBlock.Inlines.Add(new Run { Text = nameText, Foreground = textBrush, FontWeight = FontWeights.Bold });

            if (specVar != null && !string.IsNullOrEmpty(specVar.Type))
            {
                sigBlock.Inlines.Add(new Run { Text = ": ", Foreground = subTextBrush });
                sigBlock.Inlines.Add(new Run { Text = specVar.Type, Foreground = typeBrush });
            }

            if (specVar != null)
            {
                string access = "";
                if (specVar.CanGet && specVar.CanSet) access = " { get; set; }";
                else if (specVar.CanGet) access = " { get; }";
                else if (specVar.CanSet) access = " { set; }";
                if (!string.IsNullOrEmpty(access))
                    sigBlock.Inlines.Add(new Run { Text = access, Foreground = subTextBrush });
            }

            panel.Children.Add(sigBlock);

            if (specVar != null && !string.IsNullOrEmpty(specVar.Description))
            {
                panel.Children.Add(new Separator
                {
                    Margin = new Thickness(0, 4, 0, 4),
                    Background = isDarkMode
                        ? new SolidColorBrush(Color.FromRgb(80, 80, 80))
                        : new SolidColorBrush(Color.FromRgb(180, 180, 180))
                });

                TextBlock descBlock = new()
                {
                    Text = specVar.Description,
                    Foreground = subTextBrush,
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = 11
                };
                panel.Children.Add(descBlock);
            }
            else
            {
                TextBlock labelBlock = new()
                {
                    Text = LocalizationSource.GetString("Editor_BuiltinVariable"),
                    Foreground = subTextBrush,
                    FontSize = 11
                };
                panel.Children.Add(labelBlock);
            }

            return CreateHoverBorder(panel);
        }

        private Border BuildBuiltinConstantHover(string nameText)
        {
            bool isDarkMode = Settings.IsCodeEditorDark;
            Brush textBrush = isDarkMode ? Brushes.White : Brushes.Black;
            Brush subTextBrush = isDarkMode ? Brushes.LightGray : Brushes.DarkGray;
            Brush typeBrush = isDarkMode
                ? new SolidColorBrush(Color.FromRgb(78, 201, 176))
                : new SolidColorBrush(Color.FromRgb(0, 128, 0));

            var specConst = GmlSpecLoader.GetConstant(nameText);

            StackPanel panel = new() { MaxWidth = 400 };

            TextBlock sigBlock = new() { TextWrapping = TextWrapping.Wrap };
            sigBlock.Inlines.Add(new Run { Text = nameText, Foreground = textBrush, FontWeight = FontWeights.Bold });

            if (specConst != null && !string.IsNullOrEmpty(specConst.Type))
            {
                sigBlock.Inlines.Add(new Run { Text = ": ", Foreground = subTextBrush });
                sigBlock.Inlines.Add(new Run { Text = specConst.Type, Foreground = typeBrush });
            }

            if (specConst != null && !string.IsNullOrEmpty(specConst.Class))
            {
                sigBlock.Inlines.Add(new Run { Text = " (" + specConst.Class + ")", Foreground = subTextBrush });
            }

            panel.Children.Add(sigBlock);

            if (specConst != null && !string.IsNullOrEmpty(specConst.Description))
            {
                panel.Children.Add(new Separator
                {
                    Margin = new Thickness(0, 4, 0, 4),
                    Background = isDarkMode
                        ? new SolidColorBrush(Color.FromRgb(80, 80, 80))
                        : new SolidColorBrush(Color.FromRgb(180, 180, 180))
                });

                TextBlock descBlock = new()
                {
                    Text = specConst.Description,
                    Foreground = subTextBrush,
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = 11
                };
                panel.Children.Add(descBlock);
            }
            else
            {
                TextBlock labelBlock = new()
                {
                    Text = string.Format(LocalizationSource.GetString("Editor_ConstantLabel"), nameText),
                    Foreground = subTextBrush,
                    FontSize = 11
                };
                panel.Children.Add(labelBlock);
            }

            return CreateHoverBorder(panel);
        }

        public void SetBackgroundTransparency(bool enable)
        {
            _editorBackgroundTransparent = enable;
            ApplyEditorBackground();
        }

        /// <summary>
        /// Whether the editor backgrounds are currently semi-transparent (custom background image active).
        /// </summary>
        private bool _editorBackgroundTransparent;

        /// <summary>
        /// Applies the editor background brush for the current code editor theme
        /// (opaque unless a custom background image is active).
        /// </summary>
        private void ApplyEditorBackground()
        {
            bool isDarkMode = Settings.IsCodeEditorDark;
            Brush bg;
            if (_editorBackgroundTransparent)
            {
                // Semi-transparent: dark mode = dark tint, light mode = white tint
                bg = isDarkMode
                    ? new SolidColorBrush(Color.FromArgb(200, 32, 32, 32))
                    : new SolidColorBrush(Color.FromArgb(200, 255, 255, 255));
            }
            else
            {
                bg = isDarkMode ? editorDefaultDarkBg : editorDefaultLightBg;
            }

            void ApplyToEditor(ICSharpCode.AvalonEdit.TextEditor editor)
            {
                editor.Background = bg;
                if (editor.TextArea != null)
                    editor.TextArea.Background = bg;
            }

            ApplyToEditor(DecompiledEditor);
            ApplyToEditor(DisassemblyEditor);

            // Make the TabControl content panel transparent so background image shows through
            CodeModeTabs.SetBackgroundTransparency(_editorBackgroundTransparent);
        }

        private void InitializeIntellisense()
        {
            // Diagnostics renderer (red squiggles under parse errors)
            DecompiledEditor.TextArea.TextView.BackgroundRenderers.Add(_diagnosticsRenderer);

            // Real-time diagnostics on text changes (debounced)
            DecompiledEditor.Document.TextChanged += (s, e) =>
            {
                if (_isLoadingCode)
                    return;
                if (!DecompiledTab.IsSelected)
                    return;
                if (DecompiledEditor.IsReadOnly)
                    return;
                if (!(Settings.Instance?.CodeEditorAutoDiagnostics ?? true))
                    return;
                _diagnosticsTimer.Stop();
                _diagnosticsTimer.Start();
            };

            // Folding
            // Note: FoldingManager.Install() adds its own FoldingMargin to the editor,
            // so we must NOT add another one manually (that would show two fold markers).
            _foldingManager = FoldingManager.Install(DecompiledEditor.TextArea);
            DecompiledEditor.Document.TextChanged += (s, e) =>
            {
                if (_isLoadingCode)
                    return;
                _foldingTimer.Stop();
                _foldingTimer.Start();
            };

            // Code completion
            InstallCompletion(DecompiledEditor);
        }

        private void InstallCompletion(TextEditor editor)
        {
            editor.TextArea.TextEntered += OnEditorTextEntered;
            editor.TextArea.TextEntering += OnEditorTextEntering;
            editor.TextArea.TextView.ScrollOffsetChanged += (s, e) => CloseCompletionWindow();
        }

        private void CloseCompletionWindow()
        {
            _completionWindow?.Close();
            _completionWindow = null;
        }

        private void OnEditorTextEntering(object sender, TextCompositionEventArgs e)
        {
            if (e.Text.Length > 0 && _completionWindow is not null)
            {
                // When an identifier char is typed, keep the window open so it can filter
                if (char.IsLetterOrDigit(e.Text[0]) || e.Text[0] == '_')
                    return;
            }
        }

        private void OnEditorTextEntered(object sender, TextCompositionEventArgs e)
        {
            // The TextEntered event is raised on the TextArea, not on the TextEditor.
            if (sender is not TextArea textArea)
                return;
            TextEditor editor = textArea.GetService(typeof(TextEditor)) as TextEditor;
            if (editor is null)
                return;

            if (_completionWindow is not null && e.Text.Length > 0 && (char.IsLetterOrDigit(e.Text[0]) || e.Text[0] == '_'))
            {
                // Window already open; let it filter itself based on the caret text
                return;
            }

            if (e.Text.Length <= 0)
                return;

            char typed = e.Text[0];
            if (typed == '.')
            {
                OpenCompletionWindow(editor, true);
                return;
            }

            if (!char.IsLetterOrDigit(typed) && typed != '_')
            {
                CloseCompletionWindow();
                return;
            }

            // Don't complete inside line comments or strings
            int caret = editor.CaretOffset;
            if (caret > 0 && editor.Document is not null)
            {
                DocumentLine line = editor.Document.GetLineByOffset(Math.Min(caret, editor.Document.TextLength));
                string lineText = editor.Document.GetText(line.Offset, Math.Max(0, caret - line.Offset));
                if (lineText.Contains("//"))
                {
                    CloseCompletionWindow();
                    return;
                }
            }

            // Only start completing after the first identifier character has been typed
            // (the word the user is typing must already exist before the caret)
            string text = editor.Document?.Text;
            if (text is null || caret <= 0)
                return;
            char prev = text[caret - 1];
            if (!char.IsLetterOrDigit(prev) && prev != '_')
                return;

            OpenCompletionWindow(editor, false);
        }

        private void OpenCompletionWindow(TextEditor editor, bool memberAccess)
        {
            // Close the previous window before opening a new one
            CloseCompletionWindow();
            if (DecompiledEditor.IsReadOnly)
                return;

            UndertaleData data = mainWindow.Data;
            if (data is null)
                return;

            string code = editor.Document?.Text;
            if (code is null)
                return;

            int caret = editor.CaretOffset;
            IList<string> locals = CurrentLocals ?? new List<string>();

            List<GmlCompletionItem> items;
            try
            {
                items = GmlLanguageService.GetCompletionItems(data, code, caret, locals, Settings.Instance?.EnableQmSugar ?? true).ToList();
            }
            catch
            {
                return;
            }

            if (items.Count == 0)
                return;

            // Never create the completion window for an editor that isn't connected to a
            // presentation source (e.g. during tab teardown); showing a Window under such
            // conditions crashes inside WPF window creation.
            if (PresentationSource.FromVisual(editor.TextArea) is null || Window.GetWindow(editor.TextArea) is null)
                return;

            List<ICompletionData> dataList = new List<ICompletionData>(items.Count);
            foreach (GmlCompletionItem item in items)
                dataList.Add(new GmlCompletionData(item));

            CompletionWindow window;
            try
            {
                window = new CompletionWindow(editor.TextArea)
                {
                    MaxHeight = 320,
                    CloseAutomatically = true
                };
                window.CompletionList.IsFiltering = true;
                foreach (ICompletionData completionData in dataList)
                    window.CompletionList.CompletionData.Add(completionData);

                // Show the typed word in gray inside the completion box
                int wordStart = caret;
                string docText = code;
                while (wordStart > 0 && wordStart - 1 < docText.Length && IsWordChar(docText[wordStart - 1]))
                    wordStart--;
                window.StartOffset = wordStart;

                _completionWindow = window;
                window.Closed += (s2, e2) => _completionWindow = null;
            }
            catch (Exception ex)
            {
                Trace.WriteLine("UndertaleCodeEditor: failed to build completion window: " + ex);
                CloseCompletionWindow();
                return;
            }

            // Show the window outside of the text-input call stack. Creating the HWND while
            // WPF is still dispatching the WM_CHAR transaction can fail inside
            // Window.CreateSourceWindow (NullReferenceException), taking down the whole app.
            // Deferring the call lets input processing finish first, and any residual failure
            // is contained instead of crashing on every keystroke.
            window.Dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    if (!ReferenceEquals(_completionWindow, window))
                        return; // superseded or closed meanwhile
                    window.Show();
                }
                catch (Exception ex)
                {
                    Trace.WriteLine("UndertaleCodeEditor: failed to show completion window: " + ex);
                    if (ReferenceEquals(_completionWindow, window))
                        _completionWindow = null;
                    try { window.Close(); } catch { /* already closing */ }
                }
            }), System.Windows.Threading.DispatcherPriority.Background);
        }

        private void UpdateFolding()
        {
            if (_foldingManager is null)
                return;
            try
            {
                _foldingStrategy.UpdateFoldings(_foldingManager, DecompiledEditor.Document);
            }
            catch
            {
                // Ignore folding errors
            }
        }

        private async Task RunDiagnosticsAsync()
        {
            if (!(Settings.Instance?.CodeEditorAutoDiagnostics ?? true))
            {
                _diagnosticsRenderer.SetDiagnostics(Array.Empty<GmlDiagnostic>(), DecompiledEditor.Document);
                return;
            }

            UndertaleCode code = DataContext as UndertaleCode;
            if (code is null || code.ParentEntry is not null)
            {
                ApplyDiagnostics(Array.Empty<GmlDiagnostic>());
                return;
            }

            string docText = DecompiledEditor.Text;
            string codeName = code.Name?.Content;
            UndertaleData data = mainWindow.Data;
            if (data is null)
            {
                ApplyDiagnostics(Array.Empty<GmlDiagnostic>());
                return;
            }

            // Warm up the shared parse context on the UI thread (creation builds asset lookups).
            try
            {
                GmlLanguageService.GetParseContext(data);
            }
            catch
            {
                ApplyDiagnostics(Array.Empty<GmlDiagnostic>());
                return;
            }

            // Cancel any earlier diagnostic run
            _diagnosticsCancellation?.Cancel();
            CancellationTokenSource cts = _diagnosticsCancellation = new CancellationTokenSource();
            int generation = ++_diagnosticsGeneration;

            IReadOnlyList<GmlDiagnostic> result;
            try
            {
                bool enableQmSugar = Settings.Instance?.EnableQmSugar ?? true;
                result = await Task.Run(() => GmlLanguageService.ParseDiagnostics(data, docText, codeName, enableQmSugar), cts.Token);
                if (Settings.Instance?.CodeEditorCheckArgumentCount ?? true)
                {
                    // Append warnings for calls whose argument count likely doesn't match the GmlSpec signature
                    try
                    {
                        var argDiags = await Task.Run(() => GmlLanguageService.CheckArgumentCountDiagnostics(docText, enableQmSugar), cts.Token);
                        if (argDiags.Count > 0)
                        {
                            var merged = new List<GmlDiagnostic>(result.Count + argDiags.Count);
                            merged.AddRange(result);
                            merged.AddRange(argDiags);
                            result = merged;
                        }
                    }
                    catch
                    {
                        // Argument count checking is best-effort; keep parse errors on failure
                    }
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch
            {
                result = Array.Empty<GmlDiagnostic>();
            }

            if (generation != _diagnosticsGeneration || cts.IsCancellationRequested)
                return;
            if (_isLoadingCode)
                return;
            if (!IsLoaded)
                return;

            ApplyDiagnostics(result);
        }

        private void ApplyDiagnostics(IReadOnlyList<GmlDiagnostic> diagnostics)
        {
            if (DecompiledEditor.Document is null)
                return;

            _diagnosticsRenderer.SetDiagnostics(diagnostics, DecompiledEditor.Document);

            if (diagnostics is null || diagnostics.Count == 0)
            {
                // Don't hide the panel while it's showing manual reference results,
                // and don't re-open it if the user closed it manually.
                if (_lastResultMode == ResultMode.References || _panelManuallyClosed)
                    return;
                HideResultsPanel();
                return;
            }

            // If the user closed the results panel manually, keep it closed (only update squiggles).
            if (_panelManuallyClosed)
                return;

            _resultEntries.Clear();
            int errorCount = 0, warningCount = 0;
            foreach (GmlDiagnostic diag in diagnostics)
            {
                if (diag.IsError) errorCount++;
                else warningCount++;
                _resultEntries.Add(new CodeEditorResultEntry
                {
                    Offset = diag.TextPosition,
                    Line = diag.Line,
                    Column = diag.Column,
                    Display = $"{diag.Line},{diag.Column}: {diag.Message}",
                    IsReference = false
                });
            }

            string header;
            if (errorCount > 0 && warningCount > 0)
                header = string.Format(LocalizationSource.GetString("Editor_ErrorsAndWarningsFound"), errorCount, warningCount);
            else if (warningCount > 0)
                header = string.Format(LocalizationSource.GetString("Editor_WarningsFound"), warningCount);
            else
                header = string.Format(LocalizationSource.GetString("Editor_ErrorsFound"), errorCount);

            ShowResultsPanel(header, ResultMode.Errors);
        }

        private enum ResultMode
        {
            None,
            Errors,
            References
        }
        private ResultMode _lastResultMode = ResultMode.None;
        private bool _panelManuallyClosed;

        private void ShowResultsPanel(string header, ResultMode mode)
        {
            _lastResultMode = mode;
            _panelManuallyClosed = false;
            ResultsHeaderText.Text = header;
            ResultsListBox.ItemsSource = null;
            ResultsListBox.ItemsSource = _resultEntries;
            ResultsPanel.Visibility = Visibility.Visible;
        }

        private void HideResultsPanel()
        {
            _lastResultMode = ResultMode.None;
            _resultEntries.Clear();
            ResultsListBox.ItemsSource = null;
            ResultsPanel.Visibility = Visibility.Collapsed;
        }

        private void NavigateToEntry(int offset)
        {
            if (offset < 0 || offset > DecompiledEditor.Document.TextLength)
                return;
            DecompiledEditor.TextArea.Focus();
            DecompiledEditor.CaretOffset = offset;
            DecompiledEditor.ScrollToLine(DecompiledEditor.Document.GetLineByOffset(offset).LineNumber);
        }

        private void ResultsListBox_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (ResultsListBox.SelectedItem is CodeEditorResultEntry entry)
                NavigateToEntry(entry.Offset);
        }

        private void ResultsListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (ResultsListBox.SelectedItem is CodeEditorResultEntry entry)
                ResultsListBox.ScrollIntoView(entry);
        }

        private void ResultsCloseButton_Click(object sender, RoutedEventArgs e)
        {
            _panelManuallyClosed = true;
            HideResultsPanel();
        }

        // Command handlers for F12 / Shift+F12 / Ctrl+T

        private void Command_GoToDefinition(object sender, ExecutedRoutedEventArgs e)
        {
            HandleGoToDefinition();
        }

        private void Command_FindReferences(object sender, ExecutedRoutedEventArgs e)
        {
            HandleFindReferences();
        }

        private void Command_FindSymbol(object sender, ExecutedRoutedEventArgs e)
        {
            HandleFindSymbol();
        }

        // Public entry points so the main window's Edit menu can invoke the same logic.
        public void ExecuteGoToDefinitionCommand() => HandleGoToDefinition();
        public void ExecuteFindReferencesCommand() => HandleFindReferences();
        public void ExecuteFindSymbolCommand() => HandleFindSymbol();
        public void ExecuteOpenFindCommand() => Command_OpenFind(null, null);
        public void ExecuteOpenReplaceCommand() => Command_OpenReplace(null, null);

        private void HandleGoToDefinition()
        {
            if (!DecompiledTab.IsSelected)
                return;
            if (DecompiledEditor.IsReadOnly)
                return;

            UndertaleData data = mainWindow.Data;
            if (data is null)
                return;

            FillObjectDicts();

            string code = DecompiledEditor.Text;
            int offset = DecompiledEditor.CaretOffset;
            if (offset < 0 || offset > code.Length)
                return;

            UndertaleCode currentCode = DataContext as UndertaleCode;
            GmlDefinition definition = GmlLanguageService.ResolveDefinition(
                data, code, offset, CurrentLocals, currentCode, NamedObjDict, ScriptsDict, FunctionsDict, CodeDict);

            switch (definition.Kind)
            {
                case GmlDefinition.DefinitionKind.Local:
                {
                    int declOffset = definition.LocalDeclarationOffset;
                    if (declOffset < 0)
                        break;
                    // If the declaration doesn't exist any more, fall back to the current position
                    if (declOffset < code.Length)
                        NavigateToEntry(declOffset);
                    break;
                }
                case GmlDefinition.DefinitionKind.Function:
                {
                    if (definition.LocalDeclarationOffset >= 0)
                    {
                        NavigateToEntry(definition.LocalDeclarationOffset);
                        break;
                    }
                    if (definition.Resource is not null)
                        mainWindow.ChangeSelection(definition.Resource);
                    break;
                }
                case GmlDefinition.DefinitionKind.Resource:
                {
                    if (definition.Resource is not null)
                        mainWindow.ChangeSelection(definition.Resource);
                    break;
                }
                case GmlDefinition.DefinitionKind.Builtin:
                {
                    // Show hover-style info for builtins instead of navigating
                    break;
                }
                case GmlDefinition.DefinitionKind.Constant:
                {
                    break;
                }
            }
        }

        private void HandleFindReferences()
        {
            if (!DecompiledTab.IsSelected)
                return;

            string code = DecompiledEditor.Text;
            int offset = DecompiledEditor.CaretOffset;
            if (offset < 0 || offset > code.Length)
                return;

            IReadOnlyList<GmlReference> references = GmlLanguageService.FindReferences(code, offset, out string symbol);
            if (symbol is null)
                return;

            _resultEntries.Clear();
            foreach (GmlReference reference in references)
            {
                _resultEntries.Add(new CodeEditorResultEntry
                {
                    Offset = reference.TextPosition,
                    Line = reference.Line,
                    Column = 1,
                    Display = $"{reference.Line}: {reference.LineText}",
                    IsReference = true
                });
            }

            if (references.Count == 0)
            {
                ShowResultsPanel(string.Format(LocalizationSource.GetString("Editor_NoReferences"), symbol), ResultMode.References);
                return;
            }

            ShowResultsPanel(string.Format(LocalizationSource.GetString("Editor_ReferencesFound"), symbol, references.Count), ResultMode.References);
        }

        private void HandleFindSymbol()
        {
            UndertaleData data = mainWindow.Data;
            if (data is null)
                return;

            SymbolSearchWindow window = new(data) { Owner = Window.GetWindow(this) };
            bool? result = window.ShowDialog();
            if (result == true && window.SelectedResource is not null)
            {
                mainWindow.ChangeSelection(window.SelectedResource);
            }
        }

        private void UndertaleCodeEditor_Unloaded(object sender, RoutedEventArgs e)
        {
            if (DataContext is UndertaleCode oldObj)
            {
                oldObj.PropertyChanged -= OnCodePropertyChanged;
            }

            _diagnosticsCancellation?.Cancel();
            _diagnosticsTimer?.Stop();
            _foldingTimer?.Stop();
            CloseCompletionWindow();

            OverriddenDecompPos = default;
            OverriddenDisasmPos = default;
            OverriddenZoomFontSize = 0;
        }

        private void UndertaleCodeEditor_Loaded(object sender, RoutedEventArgs e)
        {
            // Make sure the colors match the theme if it changed while this editor was hidden
            ApplyTheme(Settings.IsCodeEditorDark);
            FillInCodeViewer();
        }
        private void FillInCodeViewer(bool overrideFirst = false)
        {
            UndertaleCode code = DataContext as UndertaleCode;
            if (DisassemblyTab.IsSelected && code != CurrentDisassembled)
            {
                if (!overrideFirst)
                {
                    DisassembleCode(code, !DisassembledYet);
                    DisassembledYet = true;
                }
                else
                    DisassembleCode(code, true);
            }
            if (DecompiledTab.IsSelected && code != CurrentDecompiled)
            {
                if (!overrideFirst)
                {
                    _ = DecompileCode(code, !DecompiledYet);
                    DecompiledYet = true;
                }
                else
                    _ = DecompileCode(code, true);
            }
            if (DecompiledTab.IsSelected)
            {
                // Re-populate local variables when in decompiled code, fixing #1320
                PopulateCurrentLocals(mainWindow.Data, code);
            }
        }

        private async void TabControl_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            UndertaleCode code = this.DataContext as UndertaleCode;
            if (code == null)
                return;

            DecompiledSearchReplacePanel.ClosePanel();
            DisassemblySearchReplacePanel.ClosePanel();

            await DecompiledLostFocusBody(sender, null);
            DisassemblyEditor_LostFocus(sender, null);

            if (!IsLoaded)
            {
                // If it's not loaded, then "FillInCodeViewer()" will be executed on load.
                // This prevents a bug with freezing on code opening.
                return;
            }

            FillInCodeViewer();
        }

        private async void UserControl_DataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (e.OldValue is UndertaleCode oldObj)
            {
                oldObj.PropertyChanged -= OnCodePropertyChanged;
            }
            if (e.NewValue is UndertaleCode newObj)
            {
                newObj.PropertyChanged += OnCodePropertyChanged;
            }

            UndertaleCode code = this.DataContext as UndertaleCode;
            if (code == null)
                return;

            FillObjectDicts();

            // Reset diagnostics/references from the previously shown code entry
            _diagnosticsCancellation?.Cancel();
            _diagnosticsTimer?.Stop();
            _diagnosticsRenderer?.SetDiagnostics(Array.Empty<GmlDiagnostic>(), DecompiledEditor?.Document);
            _panelManuallyClosed = false;
            HideResultsPanel();
            CloseCompletionWindow();

            // compile/disassemble previously edited code (save changes)
            if (DecompiledTab.IsSelected && DecompiledFocused && DecompiledChanged &&
                CurrentDecompiled is not null && CurrentDecompiled != code)
            {
                DecompiledSkipped = true;
                await DecompiledLostFocusBody(sender, null);
            }
            else if (DisassemblyTab.IsSelected && DisassemblyFocused && DisassemblyChanged &&
                     CurrentDisassembled is not null && CurrentDisassembled != code)
            {
                DisassemblySkipped = true;
                DisassemblyEditor_LostFocus(sender, null);
            }

            await DecompiledLostFocusBody(sender, null);
            DisassemblyEditor_LostFocus(sender, null);

            DecompiledYet = false;
            DisassembledYet = false;
            CurrentDecompiled = null;
            CurrentDisassembled = null;

            if (EditorTab != CodeEditorTab.Unknown) // If opened from the code search results "link"
            {
                if (EditorTab == CodeEditorTab.Disassembly && code != CurrentDisassembled)
                {
                    if (CodeModeTabs.SelectedItem != DisassemblyTab)
                        CodeModeTabs.SelectedItem = DisassemblyTab;
                    else
                        DisassembleCode(code, true);
                }

                if (EditorTab == CodeEditorTab.Decompiled && code != CurrentDecompiled)
                {
                    if (CodeModeTabs.SelectedItem != DecompiledTab)
                        CodeModeTabs.SelectedItem = DecompiledTab;
                    else
                        _ = DecompileCode(code, true);
                }

                EditorTab = CodeEditorTab.Unknown;
            }
            else
                FillInCodeViewer(true);
        }

        private void OnCodePropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            OnAssetUpdated();
        }

        private void OnAssetUpdated()
        {
            if (mainWindow.Project is null || !mainWindow.IsSelectedProjectExportable)
            {
                return;
            }
            Dispatcher.BeginInvoke(() =>
            {
                if (DataContext is UndertaleCode obj)
                {
                    mainWindow.Project?.MarkAssetForExport(obj);
                }
            });
        }

        public static readonly RoutedEvent CtrlKEvent = EventManager.RegisterRoutedEvent(
            "CtrlK", RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(UndertaleCodeEditor));

        private async Task CompileCommandBody(object sender, EventArgs e)
        {
            if (DecompiledFocused)
            {
                await DecompiledLostFocusBody(sender, new RoutedEventArgs(CtrlKEvent));
            }
            else if (DisassemblyFocused)
            {
                DisassemblyEditor_LostFocus(sender, new RoutedEventArgs(CtrlKEvent));
                DisassemblyEditor_GotFocus(sender, null);
            }
        }
        private void Command_Compile(object sender, EventArgs e)
        {
            _ = CompileCommandBody(sender, e);
        }

        private void Command_OpenFind(object sender, ExecutedRoutedEventArgs e)
        {
            if (DecompiledTab.IsSelected)
                DecompiledSearchReplacePanel.Open(false);
            else
                DisassemblySearchReplacePanel.Open(false);
        }

        private void Command_OpenReplace(object sender, ExecutedRoutedEventArgs e)
        {
            if (DecompiledTab.IsSelected)
                DecompiledSearchReplacePanel.Open(true);
            else
                DisassemblySearchReplacePanel.Open(true);
        }
        public async Task SaveChanges()
        {
            await CompileCommandBody(null, null);
        }

        public void RestoreState(CodeTabState tabState)
        {
            if (tabState.IsDecompiledOpen)
                CodeModeTabs.SelectedItem = DecompiledTab;
            else
                CodeModeTabs.SelectedItem = DisassemblyTab;

            ZoomFontSize = tabState.ZoomFontSize;
            LastZoomFontSize = ZoomFontSize;

            TextEditor textEditor = DecompiledEditor;
            textEditor.FontSize = ZoomFontSize;
            textEditor.UpdateLayout();
            (int linePos, int columnPos, double scrollPos) = tabState.DecompiledCodePosition;
            RestoreCaretPosition(textEditor, linePos, columnPos, scrollPos);

            textEditor = DisassemblyEditor;
            textEditor.FontSize = ZoomFontSize;
            textEditor.UpdateLayout();
            (linePos, columnPos, scrollPos) = tabState.DisassemblyCodePosition;
            RestoreCaretPosition(textEditor, linePos, columnPos, scrollPos);
        }
        private static void RestoreCaretPosition(TextEditor textEditor, int linePos, int columnPos, double scrollPos)
        {
            if (linePos <= textEditor.LineCount)
            {
                if (linePos == -1)
                    linePos = textEditor.Document.LineCount;

                int lineLen = textEditor.Document.GetLineByNumber(linePos).Length;
                textEditor.TextArea.Caret.Line = linePos;
                if (columnPos != -1)
                    textEditor.TextArea.Caret.Column = columnPos;
                else
                    textEditor.TextArea.Caret.Column = lineLen + 1;

                textEditor.ScrollToLine(linePos);
                if (scrollPos != -1)
                    textEditor.ScrollToVerticalOffset(scrollPos);
            }
            else
            {
                textEditor.CaretOffset = textEditor.Text.Length;
                textEditor.ScrollToEnd();
            }
        }
        public static void ChangeLineNumber(int lineNum, CodeEditorTab editorTab)
        {
            if (lineNum < 1)
                return;

            if (editorTab == CodeEditorTab.Unknown)
            {
                Debug.WriteLine($"The \"{nameof(editorTab)}\" argument of \"{nameof(ChangeLineNumber)}()\" is \"{nameof(CodeEditorTab.Unknown)}\".");
                return;
            }

            if (editorTab == CodeEditorTab.Decompiled)
                OverriddenDecompPos = (lineNum, -1, -1);
            else
                OverriddenDisasmPos = (lineNum, -1, -1);
            OverriddenZoomFontSize = LastZoomFontSize;
        }
        public static void ChangeLineNumber(int lineNum, TextEditor textEditor)
        {
            if (lineNum < 1)
                return;

            if (textEditor is null)
            {
                Debug.WriteLine($"The \"{nameof(textEditor)}\" argument of \"{nameof(ChangeLineNumber)}()\" is null.");
                return;
            }

            RestoreCaretPosition(textEditor, lineNum, -1, -1);
        }

        private static void FillObjectDicts()
        {
            var data = mainWindow.Data;
            var objLists = new IEnumerable[] {
                data.Sounds,
                data.Sprites,
                data.Backgrounds,
                data.Paths,
                data.Scripts,
                data.Fonts,
                data.GameObjects,
                data.Rooms,
                data.Extensions,
                data.Shaders,
                data.Timelines,
                data.AnimationCurves,
                data.Sequences,
                data.AudioGroups
            };

            NamedObjDict.Clear();
            ScriptsDict.Clear();
            FunctionsDict.Clear();
            CodeDict.Clear();
            ResourceIdDict.Clear();

            foreach (var list in objLists)
            {
                if (list is null)
                    continue;

                int index = 0;
                foreach (var obj in list)
                {
                    if (obj is UndertaleNamedResource namedObj)
                    {
                        NamedObjDict[namedObj.Name.Content] = namedObj;
                        ResourceIdDict[namedObj] = index;
                    }
                    index++;
                }
            }
            foreach (var scr in data.Scripts)
            {
                if (scr is null)
                    continue;

                ScriptsDict[scr.Name.Content] = scr;
            }
            foreach (var func in data.Functions)
            {
                if (func is null)
                    continue;

                FunctionsDict[func.Name.Content] = func;
            }
            foreach (var code in data.Code)
            {
                if (code is null)
                    continue;

                CodeDict[code.Name.Content] = code;
            }
        }

        private void DisassembleCode(UndertaleCode code, bool first)
        {
            string text;

            int currLine = 1;
            int currColumn = 1;
            double scrollPos = 0;
            if (!first)
            {
                var caret = DisassemblyEditor.TextArea.Caret;
                currLine = caret.Line;
                currColumn = caret.Column;
                scrollPos = DisassemblyEditor.VerticalOffset;
            }
            else if (OverriddenDisasmPos != default)
            {
                currLine = OverriddenDisasmPos.Line;
                currColumn = OverriddenDisasmPos.Column;
                scrollPos = OverriddenDisasmPos.ScrollPos;

                OverriddenDisasmPos = default;
            }
            if (OverriddenZoomFontSize != 0)
            {
                ZoomFontSize = OverriddenZoomFontSize;
                LastZoomFontSize = ZoomFontSize;
                OverriddenZoomFontSize = 0;
            }

            DisassemblyEditor.TextArea.ClearSelection();
            if (code.ParentEntry != null)
            {
                DisassemblyEditor.IsReadOnly = true;
                text = "; " + string.Format(LocalizationSource.GetString("Msg_CodeEntryReference"), code.ParentEntry.Name.Content);
                DisassemblyChanged = false;
            }
            else
            {
                DisassemblyEditor.IsReadOnly = false;

                try
                {
                    var data = mainWindow.Data;
                    text = code.Disassemble(data.Variables, data.CodeLocals?.For(code), data.CodeLocals is null);

                    CurrentLocals.Clear();
                }
                catch (Exception ex)
                {
                    DisassemblyEditor.IsReadOnly = true;

                    string exStr = ex.ToString();
                    exStr = String.Join("\n;", exStr.Split('\n'));
                    text = $";  EXCEPTION!\n;   {exStr}\n";
                }
            }

            DisassemblyEditor.Document.BeginUpdate();
            _isLoadingCode = true;
            try
            {
                DisassemblyEditor.Document.Text = text;
            }
            finally
            {
                _isLoadingCode = false;
            }

            DisassemblyEditor.FontSize = ZoomFontSize;
            if (!DisassemblyEditor.IsReadOnly)
                RestoreCaretPosition(DisassemblyEditor, currLine, currColumn, scrollPos);

            DisassemblyEditor.Document.EndUpdate();

            if (first)
                DisassemblyEditor.Document.UndoStack.ClearAll();

            CurrentDisassembled = code;
            DisassemblyChanged = false;
            if (Settings.Instance?.ChangeTrackingEnabled ?? true)
                _disassemblyModifiedRenderer.SetOriginalText(DisassemblyEditor.Text, DisassemblyEditor.Document);
            SaveOriginalBytecodeSnapshot(code);
        }

        public static Dictionary<string, string> gettext = null;
        private static void UpdateGettext(UndertaleData data, UndertaleCode gettextCode)
        {
            gettext = new Dictionary<string, string>();
            GlobalDecompileContext context = new(data);
            string[] decompilationOutput;
            try
            {
                decompilationOutput =
                    new Underanalyzer.Decompiler.DecompileContext(context, gettextCode, data.ToolInfo.DecompilerSettings).DecompileToString().Split('\n');
            }
            catch (Exception)
            {
                decompilationOutput = Array.Empty<string>();
            }
            Regex textdataRegex = new("^ds_map_add\\(global\\.text_data_en, \\\"(.*)\\\", \\\"(.*)\\\"\\)", RegexOptions.Compiled);
            Regex textdataRegex2 = new("^ds_map_add\\(global\\.text_data_en, \\\"(.*)\\\", '(.*)'\\)", RegexOptions.Compiled);
            foreach (var line in decompilationOutput)
            {
                Match m = textdataRegex.Match(line);
                if (m.Success)
                {
                    try
                    {
                        if (!data.IsGameMaker2() && m.Groups[2].Value.Contains("'\"'"))
                        {
                            gettext.Add(m.Groups[1].Value, $"\"{m.Groups[2].Value}\"");
                        }
                        else
                        {
                            gettext.Add(m.Groups[1].Value, m.Groups[2].Value);
                        }
                    }
                    catch (ArgumentException)
                    {
                        mainWindow.ShowError(string.Format(LocalizationSource.GetString("Msg_DuplicateKeyInTextdata"), m.Groups[1].Value));
                    }
                    catch
                    {
                        mainWindow.ShowError(LocalizationSource.GetString("Msg_UnknownErrorInTextdata"));
                    }
                }
                else
                {
                    m = textdataRegex2.Match(line);
                    if (m.Success)
                    {
                        try
                        {
                            if (!data.IsGameMaker2() && m.Groups[2].Value.Contains("\"'\""))
                            {
                                gettext.Add(m.Groups[1].Value, $"\'{m.Groups[2].Value}\'");
                            }
                            else
                            {
                                gettext.Add(m.Groups[1].Value, m.Groups[2].Value);
                            }
                        }
                        catch (ArgumentException)
                        {
                            mainWindow.ShowError(string.Format(LocalizationSource.GetString("Msg_DuplicateKeyInTextdata"), m.Groups[1].Value));
                        }
                        catch
                        {
                            mainWindow.ShowError(LocalizationSource.GetString("Msg_UnknownErrorInTextdata"));
                        }
                    }
                }
            }
        }

        public static Dictionary<string, string> gettextJSON = null;
        private static readonly Regex gettextRegex = new(@"scr_gettext\(\""(.*?)\""(?:\s*,[^)]*)?\)(?!(.*?\/\/.*?$))", RegexOptions.Compiled);
        private static readonly Regex getlangRegex = new(@"scr_84_get_lang_string(?:.*?)\(\""(.*?)\""\)(?!(.*?\/\/.*?$))", RegexOptions.Compiled);
        private string UpdateGettextJSON(string json)
        {
            try
            {
                gettextJSON = JsonConvert.DeserializeObject<Dictionary<string, string>>(json);
            }
            catch (Exception e)
            {
                gettextJSON = new Dictionary<string, string>();
                return string.Format(LocalizationSource.GetString("Msg_FailedToParseLangFile"), e.Message);
            }
            return null;
        }

        private async Task DecompileCode(UndertaleCode code, bool first, LoaderDialog existingDialog = null)
        {
            DecompiledEditor.IsReadOnly = true;

            int currLine = 1;
            int currColumn = 1;
            double scrollPos = 0;
            if (!first)
            {
                var caret = DecompiledEditor.TextArea.Caret;
                currLine = caret.Line;
                currColumn = caret.Column;
                scrollPos = DecompiledEditor.VerticalOffset;
            }
            else if (OverriddenDecompPos != default)
            {
                currLine = OverriddenDecompPos.Line;
                currColumn = OverriddenDecompPos.Column;
                scrollPos = OverriddenDecompPos.ScrollPos;

                OverriddenDecompPos = default;
            }
            if (OverriddenZoomFontSize != 0)
            {
                ZoomFontSize = OverriddenZoomFontSize;
                LastZoomFontSize = ZoomFontSize;
                OverriddenZoomFontSize = 0;
            }

            DecompiledEditor.TextArea.ClearSelection();

            if (code.ParentEntry != null)
            {
                _isLoadingCode = true;
                try
                {
                    DecompiledEditor.Text = "// " + string.Format(LocalizationSource.GetString("Msg_CodeEntryReference"), code.ParentEntry.Name.Content);
                }
                finally
                {
                    _isLoadingCode = false;
                }
                DecompiledChanged = false;
                CurrentDecompiled = code;
                UpdateFolding();
                if (Settings.Instance?.ChangeTrackingEnabled ?? true)
                    _decompiledModifiedRenderer.SetOriginalText(DecompiledEditor.Text, DecompiledEditor.Document);
                SaveOriginalBytecodeSnapshot(code);
                existingDialog?.TryClose();
            }
            else
            {
                LoaderDialog dialog;
                if (existingDialog != null)
                {
                    dialog = existingDialog;
                    dialog.Message = LocalizationSource.GetString("Msg_DecompilingPleaseWait");
                }
                else
                {
                    dialog = new LoaderDialog(LocalizationSource.GetString("Dialog_Decompileing"), LocalizationSource.GetString("Msg_DecompilingPleaseWait"));
                    dialog.Owner = Window.GetWindow(this);
                    try
                    {
                        _ = Dispatcher.BeginInvoke(new Action(() => { if (!dialog.IsClosed) dialog.TryShowDialog(); }));
                    }
                    catch
                    {
                        // This is still a problem in rare cases for some unknown reason
                    }
                }

                bool openSaveDialog = false;

                UndertaleCode gettextCode = null;
                if (gettext == null)
                    gettextCode = mainWindow.Data.Code.ByName("gml_Script_textdata_en");

                string dataPath = Path.GetDirectoryName(mainWindow.FilePath);
                string gettextJsonPath = null;
                if (dataPath is not null)
                {
                    gettextJsonPath = Path.Join(dataPath, "lang", "lang_en.json");
                    if (!File.Exists(gettextJsonPath))
                        gettextJsonPath = Path.Join(dataPath, "lang", "lang_en_ch1.json");
                }

                var dataa = mainWindow.Data;
                string decompiledCodeName = code.Name?.Content ?? "";
                string decompiledBytecodeHash = UndertaleModLib.Qmd.QmdBytecodeFingerprint.Compute(dataa, code);
                Task t = Task.Run(() =>
                {
                    string decompiled = null;
                    Exception e = null;
                    try
                    {
                        // First, try to retrieve source from project (if available)
                        if (mainWindow.Project is not null && mainWindow.Project.TryGetCodeSource(code, out decompiled))
                        {
                            decompiled = dataa.ToolInfo.Qmd.MergeDecompiled(decompiledCodeName, decompiledBytecodeHash, decompiled ?? "");
                        }
                        else if (!dataa.ToolInfo.Qmd.TryGetExactText(decompiledCodeName, decompiledBytecodeHash, out decompiled))
                        {
                            // Source isn't available - perform decompile
                            GlobalDecompileContext context = new(dataa);
                            decompiled = new Underanalyzer.Decompiler.DecompileContext(context, code, dataa.ToolInfo.DecompilerSettings).DecompileToString();
                            decompiled = dataa.ToolInfo.Qmd.MergeDecompiled(decompiledCodeName, decompiledBytecodeHash, decompiled);
                        }
                    }
                    catch (Exception ex)
                    {
                        e = ex;
                    }

                    if (gettextCode != null)
                        UpdateGettext(dataa, gettextCode);

                    try
                    {
                        if (gettextJSON == null && gettextJsonPath != null && File.Exists(gettextJsonPath))
                        {
                            string err = UpdateGettextJSON(File.ReadAllText(gettextJsonPath));
                            if (err != null)
                                e = new Exception(err);
                        }
                    }
                    catch (Exception exc)
                    {
                        mainWindow.ShowError(exc.ToString());
                    }

                    // Add `// string` at the end of lines with `scr_gettext()` or `scr_84_get_lang_string()`
                    if (decompiled is not null)
                    {
                        StringReader decompLinesReader;
                        StringBuilder decompLinesBuilder;
                        Dictionary<string, string> currDict = null;
                        Regex currRegex = null;
                        if (gettext is not null && decompiled.Contains("scr_gettext"))
                        {
                            currDict = gettext;
                            currRegex = gettextRegex;
                        }
                        else if (gettextJSON is not null && decompiled.Contains("scr_84_get_lang_string"))
                        {
                            currDict = gettextJSON;
                            currRegex = getlangRegex;
                        }

                        if (currDict is not null && currRegex is not null)
                        {
                            decompLinesReader = new(decompiled);
                            decompLinesBuilder = new();
                            string line;
                            while ((line = decompLinesReader.ReadLine()) is not null)
                            {
                                // Not `currRegex.Match()`, because one line could contain several calls
                                // if non-decompiled source code is being used.
                                var matches = currRegex.Matches(line).Where(m => m.Success).ToArray();
                                if (matches.Length > 0)
                                {
                                    decompLinesBuilder.Append($"{line} // ");

                                    for (int i = 0; i < matches.Length; i++)
                                    {
                                        Match match = matches[i];
                                        if (!currDict.TryGetValue(match.Groups[1].Value, out string text))
                                            text = "<localization fetch error>";

                                        if (i != matches.Length - 1) // If not the last
                                            decompLinesBuilder.Append($"{text}; ");
                                        else
                                            decompLinesBuilder.Append(text + '\n');
                                    }
                                }
                                else
                                {
                                    decompLinesBuilder.Append(line + '\n');
                                }
                            }

                            decompiled = decompLinesBuilder.ToString();
                        }
                    }

                    Dispatcher.Invoke(() =>
                    {
                        if (DataContext != code)
                            return;

                        _isLoadingCode = true;
                        try
                        {
                            DecompiledEditor.Document.BeginUpdate();
                            if (e != null)
                                DecompiledEditor.Document.Text = "/* EXCEPTION!\n   " + e.ToString() + "\n*/";
                            else if (decompiled != null)
                            {
                                DecompiledEditor.Document.Text = decompiled;
                                PopulateCurrentLocals(dataa, code);

                                DecompiledEditor.FontSize = ZoomFontSize;
                                RestoreCaretPosition(DecompiledEditor, currLine, currColumn, scrollPos);

                                if (existingDialog is not null)
                                {
                                    openSaveDialog = mainWindow.IsSaving;
                                }
                            }

                            DecompiledEditor.Document.EndUpdate();
                            DecompiledEditor.IsReadOnly = false;
                            if (first)
                                DecompiledEditor.Document.UndoStack.ClearAll();

                            DecompiledChanged = false;

                            CurrentDecompiled = code;
                            UpdateFolding();
                            if (Settings.Instance?.ChangeTrackingEnabled ?? true)
                                _decompiledModifiedRenderer.SetOriginalText(DecompiledEditor.Text, DecompiledEditor.Document);
                            SaveOriginalBytecodeSnapshot(code);
                            _ = RunDiagnosticsAsync();
                        }
                        finally
                        {
                            _isLoadingCode = false;
                        }
                        dialog.TryClose();
                    });
                });
                await t;
                dialog.Close();

                mainWindow.IsSaving = false;

                if (openSaveDialog)
                    await mainWindow.DoSaveDialog();
            }
        }

        private void PopulateCurrentLocals(UndertaleData data, UndertaleCode code)
        {
            CurrentLocals.Clear();

            // Look up locals for given code entry's name, for syntax highlighting
            var locals = data.CodeLocals?.ByName(code.Name.Content);
            if (locals != null)
            {
                foreach (var local in locals.Locals)
                    CurrentLocals.Add(local.Name.Content);
            }
        }

        private void DecompiledEditor_GotFocus(object sender, RoutedEventArgs e)
        {
            if (DecompiledEditor.IsReadOnly)
                return;
            DecompiledFocused = true;
        }

        private static string Truncate(string value, int maxChars)
        {
            return value.Length <= maxChars ? value : value.Substring(0, maxChars) + "...";
        }

        private async Task DecompiledLostFocusBody(object sender, RoutedEventArgs e)
        {
            if (!DecompiledFocused)
                return;
            if (DecompiledEditor.IsReadOnly)
                return;
            DecompiledFocused = false;

            if (!DecompiledChanged)
                return;

            UndertaleCode code;
            if (DecompiledSkipped)
            {
                code = CurrentDecompiled;
                DecompiledSkipped = false;
            }
            else
                code = this.DataContext as UndertaleCode;

            if (code == null)
            {
                if (IsLoaded)
                    code = CurrentDecompiled; // switched to the tab with different object type
                else
                    return;                   // probably loaded another data.win or something.
            }

            if (code.ParentEntry != null)
                return;

            // Check to make sure this isn't an element inside of the textbox, or another tab
            IInputElement elem = Keyboard.FocusedElement;
            if (elem is UIElement)
            {
                if (e != null && e.RoutedEvent?.Name != "CtrlK" && (elem as UIElement).IsDescendantOf(DecompiledEditor))
                    return;
            }

            // Get source code from editor
            string sourceCode = DecompiledEditor.Text;

            // Before compiling, update project source code and mark as exportable, if applicable
            if (mainWindow.Project is ProjectContext project && mainWindow.IsSelectedProjectExportable)
            {
                project.UpdateCodeSource(code, sourceCode);
                project.MarkAssetForExport(code);
            }

            // Create compiling dialog
            LoaderDialog dialog = new(LocalizationSource.GetString("Dialog_Compiling"), LocalizationSource.GetString("Msg_CompilingPleaseWait"))
            {
                Owner = Window.GetWindow(this)
            };
            try
            {
                _ = Dispatcher.BeginInvoke(() => 
                { 
                    if (!dialog.IsClosed) 
                        dialog.TryShowDialog(); 
                });
            }
            catch
            {
                // This is still a problem in rare cases for some unknown reason
            }

            CompileResult compileResult = new();
            string rootException = null;
            var originalSnapshot = GetOriginalBytecodeSnapshot(code);
            var dispatcher = Dispatcher;
            Task t = Task.Run(() =>
            {
                try
                {
                    CompileGroup group = new(mainWindow.Data)
                    {
                        MainThreadAction = (f) => { dispatcher.Invoke(() => f()); }
                    };
                    string sourceToCompile = Settings.Instance?.EnableQmSugar ?? true
                        ? UndertaleModLib.QmSupport.QmSugarProcessor.Transform(sourceCode).Text
                        : sourceCode;
                    group.QueueCodeReplace(code, sourceToCompile);
                    compileResult = group.Compile();
                }
                catch (Exception ex)
                {
                    rootException = ex.ToString();
                }
            });
            await t;

            if (rootException is not null)
            {
                dialog.TryClose();
                mainWindow.ShowError(Truncate(rootException, 512), LocalizationSource.GetString("Dialog_CompilerError"));
                return;
            }

            if (!compileResult.Successful)
            {
                dialog.TryClose();
                mainWindow.ShowError(Truncate(compileResult.PrintAllErrors(false), 512), LocalizationSource.GetString("Dialog_CompilerError"));
                return;
            }

            if (Settings.Instance?.ChangeTrackingEnabled ?? true)
            {
                if (!BytecodeEquals(originalSnapshot, code))
                    mainWindow.ChangeTracker.MarkModified(code);
                else
                    mainWindow.ChangeTracker.UnmarkModified(code);
            }

            if (mainWindow.Data is not null && code.Name?.Content is string compiledCodeName)
            {
                string compiledBytecodeHash = UndertaleModLib.Qmd.QmdBytecodeFingerprint.Compute(mainWindow.Data, code);
                mainWindow.Data.ToolInfo.Qmd.RecordCompiledSource(compiledCodeName, compiledBytecodeHash, sourceCode);
            }

            _decompiledModifiedRenderer.ClearModifiedLines();
            DecompiledChanged = false;

            // Invalidate gettext if necessary
            if (code.Name.Content == "gml_Script_textdata_en")
                gettext = null;

            // Show new code, decompiled.
            CurrentDisassembled = null;
            CurrentDecompiled = null;

            // Tab switch
            if (e == null)
            {
                dialog.TryClose();
                return;
            }

            // Decompile new code
            await DecompileCode(code, false, dialog);
        }
        private void DecompiledEditor_LostFocus(object sender, RoutedEventArgs e)
        {
            _ = DecompiledLostFocusBody(sender, e);
        }

        private void DisassemblyEditor_GotFocus(object sender, RoutedEventArgs e)
        {
            if (DisassemblyEditor.IsReadOnly)
                return;
            DisassemblyFocused = true;
        }

        private void DisassemblyEditor_LostFocus(object sender, RoutedEventArgs e)
        {
            if (!DisassemblyFocused)
                return;
            if (DisassemblyEditor.IsReadOnly)
                return;
            DisassemblyFocused = false;

            if (!DisassemblyChanged)
                return;

            UndertaleCode code;
            if (DisassemblySkipped)
            {
                code = CurrentDisassembled;
                DisassemblySkipped = false;
            }
            else
                code = this.DataContext as UndertaleCode;

            if (code == null)
            {
                if (IsLoaded)
                    code = CurrentDisassembled; // switched to the tab with different object type
                else
                    return;                     // probably loaded another data.win or something.
            }

            // Check to make sure this isn't an element inside of the textbox, or another tab
            IInputElement elem = Keyboard.FocusedElement;
            if (elem is UIElement)
            {
                if (e != null && e.RoutedEvent?.Name != "CtrlK" && (elem as UIElement).IsDescendantOf(DisassemblyEditor))
                    return;
            }

            UndertaleData data = mainWindow.Data;
            var originalSnapshot = GetOriginalBytecodeSnapshot(code);
            try
            {
                var instructions = Assembler.Assemble(DisassemblyEditor.Text, data);
                code.Replace(instructions);
            }
            catch (Exception ex)
            {
                mainWindow.ShowError(ex.ToString(), LocalizationSource.GetString("Dialog_AssemblerError"));
                return;
            }

            if (Settings.Instance?.ChangeTrackingEnabled ?? true)
            {
                if (!BytecodeEquals(originalSnapshot, code))
                    mainWindow.ChangeTracker.MarkModified(code);
                else
                    mainWindow.ChangeTracker.UnmarkModified(code);
            }

            _disassemblyModifiedRenderer.ClearModifiedLines();
            DisassemblyChanged = false;

            // Get rid of old code
            CurrentDisassembled = null;
            CurrentDecompiled = null;

            // Tab switch
            if (e == null)
                return;

            // Disassemble new code
            DisassembleCode(code, false);

            // Code was modified, so mark it for export in project if we need to
            if (mainWindow.Project is ProjectContext project && project.TryGetCodeSource(code, out _))
            {
                // The user really shouldn't be editing disassembly - warn them about this in detail
                mainWindow.ShowWarning(LocalizationSource.GetString("Msg_EditingDisassemblyProjectWarning"));
            }

            if (!DisassemblyEditor.IsReadOnly)
            {
                if (mainWindow.IsSaving)
                {
                    mainWindow.IsSaving = false;

                    _ = mainWindow.DoSaveDialog();
                }
            }
        }

        public class NumberGenerator : VisualLineElementGenerator
        {
            private readonly IHighlighter highlighterInst;
            private readonly TextEditor textEditorInst;
            private readonly UndertaleCodeEditor codeEditorInst;

            // <offset, length>
            private readonly Dictionary<int, int> lineNumberSections = new();

            public NumberGenerator(UndertaleCodeEditor codeEditorInst, TextArea textAreaInst)
            {
                this.codeEditorInst = codeEditorInst;

                highlighterInst = textAreaInst.GetService(typeof(IHighlighter)) as IHighlighter;
                textEditorInst = textAreaInst.GetService(typeof(TextEditor)) as TextEditor;
            }

            public override void StartGeneration(ITextRunConstructionContext context)
            {
                lineNumberSections.Clear();

                var docLine = context.VisualLine.FirstDocumentLine;
                if (docLine.Length != 0)
                {
                    int line = docLine.LineNumber;
                    var highlighter = textEditorInst?.TextArea.GetService(typeof(IHighlighter)) as IHighlighter
                                      ?? highlighterInst;

                    HighlightedLine highlighted;
                    try
                    {
                        highlighted = highlighter.HighlightLine(line);
                    }
                    catch
                    {
                        Debug.WriteLine($"(NumberGenerator) Code editor line {line} highlight error.");
                        base.StartGeneration(context);
                        return;
                    }

                    foreach (var section in highlighted.Sections)
                    {
                        if (section.Color.Name == "Number")
                            lineNumberSections[section.Offset] = section.Length;
                    }
                }

                base.StartGeneration(context);
            }

            /// Gets the first offset >= startOffset where the generator wants to construct
            /// an element.
            /// Return -1 to signal no interest.
            public override int GetFirstInterestedOffset(int startOffset)
            {
                foreach (var section in lineNumberSections)
                {
                    if (startOffset <= section.Key)
                        return section.Key;
                }

                return -1;
            }

            /// Constructs an element at the specified offset.
            /// May return null if no element should be constructed.
            public override VisualLineElement ConstructElement(int offset)
            {
                int numLength = -1;
                if (!lineNumberSections.TryGetValue(offset, out numLength))
                    return null;

                var doc = CurrentContext.Document;
                string numText = doc.GetText(offset, numLength); 

                var line = new ClickVisualLineText(numText, CurrentContext.VisualLine, numLength);
                
                line.Clicked += (text, button) =>
                {
                    if (int.TryParse(text, out int id))
                    {
                        codeEditorInst.DecompiledFocused = true;
                        UndertaleData data = mainWindow.Data;
                        int documentOffset = line.ParentVisualLine.StartOffset + line.RelativeTextOffset;

                        List<UndertaleNamedResource> possibleObjects = GetResourceIdCandidates(data, id);

                        List<object> menuItems = new List<object>();
                        foreach (UndertaleNamedResource obj in possibleObjects)
                        {
                            if (obj is null)
                            {
                                continue;
                            }
                            MenuItemDark item = new();
                            item.Header = obj.ToString().Replace("_", "__");
                            item.PreviewMouseDown += (sender2, ev2) =>
                            {
                                if (ev2.ChangedButton != Input.MouseButton.Left
                                    && ev2.ChangedButton != Input.MouseButton.Middle)
                                    return;

                                if (ev2.ChangedButton == Input.MouseButton.Middle)
                                {
                                    mainWindow.Focus();
                                    mainWindow.ChangeSelection(obj, true);
                                    
                                }
                                else if ((Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift)
                                    mainWindow.ChangeSelection(obj);
                                else
                                {
                                    codeEditorInst.RecordLiteralAdjustment(doc, documentOffset, text, obj.Name.Content, text);
                                    doc.Replace(documentOffset,
                                                text.Length, obj.Name.Content, null);
                                    codeEditorInst.DecompiledChanged = true;
                                }
                            };
                            menuItems.Add(item);
                        }
                        if (id > 0x00050000)
                        {
                            MenuItemDark item = new();
                            item.Header = "0x" + id.ToString("X6") + " " + LocalizationSource.GetString("Editor_Color");
                            item.Click += (sender2, ev2) =>
                            {
                                if (!((Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift))
                                {
                                    string color = "0x" + id.ToString("X6");
                                    codeEditorInst.RecordLiteralAdjustment(doc, documentOffset, text, color, text);
                                    doc.Replace(documentOffset,
                                                text.Length, color, null);
                                    codeEditorInst.DecompiledChanged = true;
                                }
                            };
                            menuItems.Add(item);
                        }
                        BuiltinList list = mainWindow.Data.BuiltinList;
                        var myKey = list.Constants.FirstOrDefault(x => x.Value == (double)id).Key;
                        if (myKey != null)
                        {
                            MenuItemDark item = new();
                            item.Header = myKey.Replace("_", "__") + " " + LocalizationSource.GetString("Editor_Constant");
                            item.Click += (sender2, ev2) =>
                            {
                                if (!((Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift))
                                {
                                    codeEditorInst.RecordLiteralAdjustment(doc, documentOffset, text, myKey, text);
                                    doc.Replace(documentOffset,
                                                text.Length, myKey, null);
                                    codeEditorInst.DecompiledChanged = true;
                                }
                            };
                            menuItems.Add(item);
                        }
                        menuItems.Add(new MenuItemDark() { Header = id + " " + LocalizationSource.GetString("Editor_Number"), IsEnabled = false });

                        if (button == Input.MouseButton.Right)
                            codeEditorInst.SetPendingTokenItems(menuItems);
                        else
                        {
                            ContextMenuDark tokenMenu = new();
                            foreach (object item in menuItems)
                                tokenMenu.Items.Add(item);
                            tokenMenu.IsOpen = true;
                        }
                    }
                };

                return line;
            }

            /// <summary>
            /// Returns every resource that a legacy numeric asset ID can refer to, in the order the
            /// number context menu lists them.
            /// </summary>
            internal static List<UndertaleNamedResource> GetResourceIdCandidates(UndertaleData data, int id)
            {
                List<UndertaleNamedResource> candidates = new();
                if (id < 0)
                    return candidates;

                if (id < data.Sprites.Count)
                    candidates.Add(data.Sprites[id]);
                if (id < data.Rooms.Count)
                    candidates.Add(data.Rooms[id]);
                if (id < data.GameObjects.Count)
                    candidates.Add(data.GameObjects[id]);
                if (id < data.Backgrounds.Count)
                    candidates.Add(data.Backgrounds[id]);
                if (id < data.Scripts.Count)
                    candidates.Add(data.Scripts[id]);
                if (id < data.Paths.Count)
                    candidates.Add(data.Paths[id]);
                if (id < data.Fonts.Count)
                    candidates.Add(data.Fonts[id]);
                if (id < data.Sounds.Count)
                    candidates.Add(data.Sounds[id]);
                if (id < data.Shaders.Count)
                    candidates.Add(data.Shaders[id]);
                if (id < data.Timelines.Count)
                    candidates.Add(data.Timelines[id]);
                if (id < (data.AnimationCurves?.Count ?? 0))
                    candidates.Add(data.AnimationCurves[id]);
                if (id < (data.Sequences?.Count ?? 0))
                    candidates.Add(data.Sequences[id]);
                if (id < (data.ParticleSystems?.Count ?? 0))
                    candidates.Add(data.ParticleSystems[id]);
                if (id < (data.AudioGroups?.Count ?? 0))
                    candidates.Add(data.AudioGroups[id]);

                return candidates;
            }
        }

        public class NameGenerator : VisualLineElementGenerator
        {
            private readonly IHighlighter highlighterInst;
            private readonly TextEditor textEditorInst;
            private readonly UndertaleCodeEditor codeEditorInst;

            private static readonly SolidColorBrush FunctionBrushDark = new(Color.FromRgb(0xFF, 0xB8, 0x71));
            private static readonly SolidColorBrush GlobalBrushDark = new(Color.FromRgb(0xF9, 0x7B, 0xF9));
            private static readonly SolidColorBrush ConstantBrushDark = new(Color.FromRgb(0xFF, 0x80, 0x80));
            private static readonly SolidColorBrush InstanceBrushDark = new(Color.FromRgb(0x58, 0xE3, 0x5A));
            private static readonly SolidColorBrush LocalBrushDark = new(Color.FromRgb(0xFF, 0xF8, 0x99));

            private static readonly SolidColorBrush FunctionBrushLight = new(Color.FromRgb(0x79, 0x5E, 0x26));
            private static readonly SolidColorBrush GlobalBrushLight = new(Color.FromRgb(0xA0, 0x3A, 0xCB));
            private static readonly SolidColorBrush ConstantBrushLight = new(Color.FromRgb(0xC0, 0x00, 0x00));
            private static readonly SolidColorBrush InstanceBrushLight = new(Color.FromRgb(0x2E, 0x7D, 0x32));
            private static readonly SolidColorBrush LocalBrushLight = new(Color.FromRgb(0x9A, 0x67, 0x00));

            private SolidColorBrush FunctionBrush;
            private SolidColorBrush GlobalBrush;
            private SolidColorBrush ConstantBrush;
            private SolidColorBrush InstanceBrush;
            private SolidColorBrush LocalBrush;

            // <offset, length>
            private readonly Dictionary<int, int> lineNameSections = new();

            public NameGenerator(UndertaleCodeEditor codeEditorInst, TextArea textAreaInst)
            {
                this.codeEditorInst = codeEditorInst;

                highlighterInst = textAreaInst.GetService(typeof(IHighlighter)) as IHighlighter;
                textEditorInst = textAreaInst.GetService(typeof(TextEditor)) as TextEditor;

                UpdateBrushTheme(Settings.IsCodeEditorDark);
            }

            /// <summary>
            /// Applies the brush set that fits the current (dark or light) theme.
            /// </summary>
            public void UpdateBrushTheme(bool isDark)
            {
                FunctionBrush = isDark ? FunctionBrushDark : FunctionBrushLight;
                GlobalBrush = isDark ? GlobalBrushDark : GlobalBrushLight;
                ConstantBrush = isDark ? ConstantBrushDark : ConstantBrushLight;
                InstanceBrush = isDark ? InstanceBrushDark : InstanceBrushLight;
                LocalBrush = isDark ? LocalBrushDark : LocalBrushLight;
            }

            public override void StartGeneration(ITextRunConstructionContext context)
            {
                lineNameSections.Clear();

                var docLine = context.VisualLine.FirstDocumentLine;
                if (docLine.Length != 0)
                {
                    int line = docLine.LineNumber;
                    var highlighter = textEditorInst?.TextArea.GetService(typeof(IHighlighter)) as IHighlighter
                                      ?? highlighterInst;

                    HighlightedLine highlighted;
                    try
                    {
                        highlighted = highlighter.HighlightLine(line);
                    }
                    catch
                    {
                        Debug.WriteLine($"(NameGenerator) Code editor line {line} highlight error.");
                        base.StartGeneration(context);
                        return;
                    }

                    foreach (var section in highlighted.Sections)
                    {
                        if (section.Color.Name == "Identifier" || section.Color.Name == "Function")
                            lineNameSections[section.Offset] = section.Length;
                    }
                }

                base.StartGeneration(context);
            }

            /// Gets the first offset >= startOffset where the generator wants to construct
            /// an element.
            /// Return -1 to signal no interest.
            public override int GetFirstInterestedOffset(int startOffset)
            {
                foreach (var section in lineNameSections)
                {
                    if (startOffset <= section.Key)
                        return section.Key;
                }

                return -1;
            }

            /// Constructs an element at the specified offset.
            /// May return null if no element should be constructed.
            public override VisualLineElement ConstructElement(int offset)
            {
                int nameLength = -1;
                if (!lineNameSections.TryGetValue(offset, out nameLength))
                    return null;

                var doc = CurrentContext.Document;
                string nameText = doc.GetText(offset, nameLength);

                UndertaleData data = mainWindow.Data;
                bool func = (offset + nameLength + 1 < CurrentContext.VisualLine.LastDocumentLine.EndOffset) &&
                            (doc.GetCharAt(offset + nameLength) == '(');
                UndertaleNamedResource val = null;
                bool nonResourceReference = false;

                var editor = textEditorInst;

                // Process the content of this identifier/function
                if (func)
                {
                    val = null;
                    if (!data.IsVersionAtLeast(2, 3)) // in GMS2.3 every custom "function" is in fact a member variable and scripts are never referenced directly
                        ScriptsDict.TryGetValue(nameText, out val);
                    if (val == null)
                    {
                        FunctionsDict.TryGetValue(nameText, out val);
                        if (data.IsVersionAtLeast(2, 3))
                        {
                            if (val != null)
                            {
                                if (CodeDict.TryGetValue(val.Name.Content, out _))
                                    val = null; // in GMS2.3 every custom "function" is in fact a member variable, and the names in functions make no sense (they have the gml_Script_ prefix)
                            }
                            else
                            {
                                // Resolve 2.3 sub-functions for their parent entry
                                if (data.GlobalFunctions?.TryGetFunction(nameText, out Underanalyzer.IGMFunction f) == true)
                                {
                                    ScriptsDict.TryGetValue(f.Name.Content, out val);
                                    val = (val as UndertaleScript)?.Code?.ParentEntry;
                                }
                            }
                        }
                    }
                    if (val == null)
                    {
                        if (data.BuiltinList.Functions.ContainsKey(nameText))
                        {
                            var res = new ColorVisualLineText(nameText, CurrentContext.VisualLine, nameLength,
                                                              FunctionBrush);
                            res.Bold = true;
                            return res;
                        }
                    }
                }
                else
                {
                    NamedObjDict.TryGetValue(nameText, out val);
                    if (data.IsVersionAtLeast(2, 3))
                    { 
                        if (val is UndertaleScript)
                            val = null; // in GMS2.3 scripts are never referenced directly

                        if (data.GlobalFunctions?.TryGetFunction(nameText, out Underanalyzer.IGMFunction globalFunc) == true &&
                            globalFunc is UndertaleFunction utGlobalFunc)
                        {
                            // Try getting script that this function reference belongs to
                            if (NamedObjDict.TryGetValue("gml_Script_" + nameText, out val) && val is UndertaleScript script)
                            {
                                // Highlight like a function as well
                                val = script.Code;
                                func = true;
                            }
                        }

                        if (val == null)
                        {
                            // Try to get basic function
                            if (FunctionsDict.TryGetValue(nameText, out val))
                            {
                                func = true;
                            }
                        }

                        if (val == null)
                        {
                            // Try resolving to room instance ID
                            string instanceIdPrefix = data.ToolInfo.InstanceIdPrefix();
                            if (nameText.StartsWith(instanceIdPrefix) &&
                                int.TryParse(nameText[instanceIdPrefix.Length..], out int id) && id >= 100000)
                            {
                                // TODO: We currently mark this as a non-resource reference, but ideally
                                // we resolve this to the room that this instance ID occurs in.
                                // However, we should only do this when actually clicking on it.
                                nonResourceReference = true;
                            }
                        }
                    }
                }
                if (val == null && !nonResourceReference)
                {
                    // Check for variable name colors
                    if (offset >= 7)
                    {
                        if (doc.GetText(offset - 7, 7) == "global.")
                        {
                            return new ColorVisualLineText(nameText, CurrentContext.VisualLine, nameLength,
                                                           GlobalBrush);
                        }
                    }
                    if (data.BuiltinList.Constants.ContainsKey(nameText))
                        return new ColorVisualLineText(nameText, CurrentContext.VisualLine, nameLength,
                                                       ConstantBrush);
                    if (data.BuiltinList.GlobalVars.ContainsKey(nameText) ||
                        data.BuiltinList.GlobalArrayVars.ContainsKey(nameText))
                        return new ColorVisualLineText(nameText, CurrentContext.VisualLine, nameLength,
                                                       GlobalBrush);
                    if (data.BuiltinList.InstanceVars.ContainsKey(nameText))
                        return new ColorVisualLineText(nameText, CurrentContext.VisualLine, nameLength,
                                                       InstanceBrush);
                    if (codeEditorInst?.CurrentLocals?.Contains(nameText) == true)
                        return new ColorVisualLineText(nameText, CurrentContext.VisualLine, nameLength,
                                                       LocalBrush);
                    return null;
                }

                var line = new ClickVisualLineText(nameText, CurrentContext.VisualLine, nameLength,
                                                   func ? FunctionBrush : ConstantBrush);
                if (func)
                {
                    // Make function references bold as well as a different color
                    line.Bold = true;
                }
                if (val is not null)
                {
                    // Add click operation when we have a resource
                    line.Clicked += async (text, button) =>
                    {
                        await codeEditorInst?.SaveChanges();

                        if (button == Input.MouseButton.Right)
                        {
                            List<object> menuItems = new();

                            MenuItemDark openItem = new()
                            {
                                Header = LocalizationSource.GetString("Menu_OpenInNewTab"),
                                DataContext = val
                            };
                            openItem.Click += (sender2, _) =>
                                mainWindow.ChangeSelection((sender2 as FrameworkElement).DataContext, true);
                            menuItems.Add(openItem);

                            // A name can be replaced with its own numeric ID, and with the names of
                            // the other resource types that share that ID.
                            int id = data.IndexOf(val, false);
                            List<UndertaleNamedResource> possibleResources = NumberGenerator.GetResourceIdCandidates(data, id);
                            if (possibleResources.Contains(val))
                            {
                                int documentOffset = line.ParentVisualLine.StartOffset + line.RelativeTextOffset;
                                menuItems.Add(new Separator());

                                void AddReplaceItem(string header, string replacement, string original)
                                {
                                    MenuItemDark item = new() { Header = header };
                                    item.Click += (_, _) =>
                                    {
                                        codeEditorInst?.RecordLiteralAdjustment(doc, documentOffset, text, replacement, original);
                                        doc.Replace(documentOffset, text.Length, replacement, null);
                                    };
                                    menuItems.Add(item);
                                }

                                AddReplaceItem(id + " " + LocalizationSource.GetString("Editor_Number"), id.ToString(), id.ToString());
                                foreach (UndertaleNamedResource obj in possibleResources)
                                {
                                    if (obj is null || ReferenceEquals(obj, val) || string.IsNullOrEmpty(obj.Name?.Content))
                                        continue;

                                    AddReplaceItem(obj.ToString().Replace("_", "__"), obj.Name.Content, id.ToString());
                                }
                            }

                            codeEditorInst?.SetPendingTokenItems(menuItems);
                        }
                        else
                            mainWindow.ChangeSelection(val, button == Input.MouseButton.Middle);
                    };
                }

                return line;
            }
        }

        public class ColorVisualLineText : VisualLineText
        {
            private string Text { get; set; }
            private Brush ForegroundBrush { get; set; }

            public bool Bold { get; set; } = false;

            /// <summary>
            /// Creates a visual line text element with the specified length.
            /// It uses the <see cref="ITextRunConstructionContext.VisualLine"/> and its
            /// <see cref="VisualLineElement.RelativeTextOffset"/> to find the actual text string.
            /// </summary>
            public ColorVisualLineText(string text, VisualLine parentVisualLine, int length, Brush foregroundBrush)
                : base(parentVisualLine, length)
            {
                Text = text;
                ForegroundBrush = foregroundBrush;
            }

            public override TextRun CreateTextRun(int startVisualColumn, ITextRunConstructionContext context)
            {
                if (ForegroundBrush != null)
                    TextRunProperties.SetForegroundBrush(ForegroundBrush);
                if (Bold)
                    TextRunProperties.SetTypeface(new Typeface(TextRunProperties.Typeface.FontFamily, FontStyles.Normal, FontWeights.Bold, FontStretches.Normal));
                return base.CreateTextRun(startVisualColumn, context);
            }

            protected override VisualLineText CreateInstance(int length)
            {
                return new ColorVisualLineText(Text, ParentVisualLine, length, null);
            }
        }

        public class ClickVisualLineText : VisualLineText
        {

            public delegate void ClickHandler(string text, Input.MouseButton button);

            public event ClickHandler Clicked;

            private string Text { get; set; }
            private Brush ForegroundBrush { get; set; }

            public bool Bold { get; set; } = false;

            /// <summary>
            /// Creates a visual line text element with the specified length.
            /// It uses the <see cref="ITextRunConstructionContext.VisualLine"/> and its
            /// <see cref="VisualLineElement.RelativeTextOffset"/> to find the actual text string.
            /// </summary>
            public ClickVisualLineText(string text, VisualLine parentVisualLine, int length, Brush foregroundBrush = null)
                : base(parentVisualLine, length)
            {
                Text = text;
                ForegroundBrush = foregroundBrush;
            }


            public override TextRun CreateTextRun(int startVisualColumn, ITextRunConstructionContext context)
            {
                if (ForegroundBrush != null)
                    TextRunProperties.SetForegroundBrush(ForegroundBrush);
                if (Bold)
                    TextRunProperties.SetTypeface(new Typeface(TextRunProperties.Typeface.FontFamily, FontStyles.Normal, FontWeights.Bold, FontStretches.Normal));
                return base.CreateTextRun(startVisualColumn, context);
            }

            bool LinkIsClickable()
            {
                if (string.IsNullOrEmpty(Text))
                    return false;
                return (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;
            }


            protected override void OnQueryCursor(QueryCursorEventArgs e)
            {
                if (LinkIsClickable())
                {
                    e.Handled = true;
                    e.Cursor = Cursors.Hand;
                }
            }

            protected override void OnMouseDown(MouseButtonEventArgs e)
            {
                if (e.Handled)
                    return;
                if ((e.ChangedButton == Input.MouseButton.Left && LinkIsClickable())
                    || e.ChangedButton == Input.MouseButton.Middle || e.ChangedButton == Input.MouseButton.Right)
                {
                    if (Clicked != null)
                    {
                        Clicked(Text, e.ChangedButton);
                        e.Handled = true;
                    }
                }
            }

            protected override VisualLineText CreateInstance(int length)
            {
                var res = new ClickVisualLineText(Text, ParentVisualLine, length);
                res.Clicked += Clicked;
                return res;
            }
        }

        private void ZoomChange(bool zoomingIn)
        {
            bool fontSizeChanged = false;
            TextView view1 = DecompiledEditor.TextArea.TextView;
            TextViewPosition? position1 = view1.GetPosition(new Point(0.0, view1.ScrollOffset.Y + 0.5));
            TextView view2 = DisassemblyEditor.TextArea.TextView;
            TextViewPosition? position2 = view2.GetPosition(new Point(0.0, view2.ScrollOffset.Y + 0.5));
            if (zoomingIn)
            {
                if (ZoomFontSize < 100)
                {
                    ZoomFontSize += 1;
                    fontSizeChanged = true;
                }
            }
            else
            {
                if (ZoomFontSize > 5)
                {
                    ZoomFontSize -= 1;
                    fontSizeChanged = true;
                }
            }
            if (fontSizeChanged)
            {
                DecompiledEditor.FontSize = ZoomFontSize;
                DisassemblyEditor.FontSize = ZoomFontSize;
                LastZoomFontSize = ZoomFontSize;
                if (position1.HasValue)
                {
                    DecompiledEditor.UpdateLayout();
                    DecompiledEditor.ScrollTo(position1.Value.Line, -1, VisualYPosition.LineTop, 0.0, 0.0);
                }
                if (position2.HasValue)
                {
                    DisassemblyEditor.UpdateLayout();
                    DisassemblyEditor.ScrollTo(position2.Value.Line, -1, VisualYPosition.LineTop, 0.0, 0.0);
                }
            }
        }

        private void Grid_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (Keyboard.Modifiers == ModifierKeys.Control)
            {
                e.Handled = true;
                ZoomChange(e.Delta > 0);
            }
        }

        private void Grid_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.OemPlus || e.Key == Key.Add)
            {
                if (Keyboard.Modifiers == ModifierKeys.Control)
                {
                    e.Handled = true;
                    ZoomChange(true);
                }
            }
            else if ((e.Key == Key.OemMinus || e.Key == Key.Subtract))
            {
                if (Keyboard.Modifiers == ModifierKeys.Control)
                {
                    e.Handled = true;
                    ZoomChange(false);
                }
            }
            else if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
            {
                e.Handled = true;
                if (DecompiledTab.IsSelected)
                    DecompiledSearchReplacePanel.Open(false);
                else
                    DisassemblySearchReplacePanel.Open(false);
            }
            else if (e.Key == Key.H && Keyboard.Modifiers == ModifierKeys.Control)
            {
                e.Handled = true;
                if (DecompiledTab.IsSelected)
                    DecompiledSearchReplacePanel.Open(true);
                else
                    DisassemblySearchReplacePanel.Open(true);
            }
        }

        private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';

        /// <summary>
        /// A single entry in the results panel (diagnostics or references).
        /// </summary>
        public class CodeEditorResultEntry
        {
            public int Offset { get; set; }
            public int Line { get; set; }
            public int Column { get; set; }
            public string Display { get; set; }
            public bool IsReference { get; set; }
        }

        /// <summary>
        /// Completion item implementation shown by the AvalonEdit completion window.
        /// </summary>
        private sealed class GmlCompletionData : ICompletionData
        {
            private readonly GmlCompletionItem _item;

            public GmlCompletionData(GmlCompletionItem item)
            {
                _item = item;
            }

            public void Complete(TextArea textArea, ISegment completionSegment, EventArgs insertionRequestEventArgs)
            {
                textArea.Document.Replace(completionSegment, _item.Text);
            }

            public ImageSource Image => CompletionItemStyle.GetIcon(_item.Kind);

            public string Text => _item.Text;

            public object Content => new TextBlock
            {
                Text = _item.Text,
                Foreground = CompletionItemStyle.GetBrush(_item.Kind),
                VerticalAlignment = VerticalAlignment.Center
            };

            public object Description => _item.Type;

            public double Priority => 0;
        }

        /// <summary>
        /// Small vector icons and colors used to visually distinguish completion item categories
        /// (builtin functions/constants/variables, resources, locals, instance and global variables).
        /// </summary>
        private static class CompletionItemStyle
        {
            private static readonly Dictionary<string, ImageSource> _darkIcons = new();
            private static readonly Dictionary<string, ImageSource> _lightIcons = new();
            private static readonly Dictionary<string, Brush> _darkBrushes = new();
            private static readonly Dictionary<string, Brush> _lightBrushes = new();

            private static bool IsDark => Settings.IsCodeEditorDark;

            public static ImageSource GetIcon(string kind)
            {
                Dictionary<string, ImageSource> cache = IsDark ? _darkIcons : _lightIcons;
                if (!cache.TryGetValue(kind, out ImageSource icon))
                {
                    icon = CreateIcon(kind, IsDark);
                    cache[kind] = icon;
                }
                return icon;
            }

            public static Brush GetBrush(string kind)
            {
                Dictionary<string, Brush> cache = IsDark ? _darkBrushes : _lightBrushes;
                if (!cache.TryGetValue(kind, out Brush brush))
                {
                    Color color = GetColor(kind, IsDark);
                    brush = new SolidColorBrush(color);
                    brush.Freeze();
                    cache[kind] = brush;
                }
                return brush;
            }

            private static Color GetColor(string kind, bool dark)
            {
                (Color DarkColor, Color LightColor) = kind switch
                {
                    "function" => (Color.FromRgb(0xA5, 0x73, 0xE8), Color.FromRgb(0x7A, 0x3D, 0xB8)),
                    "constant" => (Color.FromRgb(0xC9, 0xA6, 0xF2), Color.FromRgb(0x8A, 0x5C, 0xB8)),
                    "variable" => (Color.FromRgb(0xC9, 0xA6, 0xF2), Color.FromRgb(0x8A, 0x5C, 0xB8)),
                    "local" => (Color.FromRgb(0x8F, 0xC7, 0xFF), Color.FromRgb(0x1F, 0x6F, 0xB2)),
                    "instance_var" => (Color.FromRgb(0x4A, 0x7A, 0xDE), Color.FromRgb(0x12, 0x3C, 0x96)),
                    "global_var" => (Color.FromRgb(0x4D, 0xC9, 0xC9), Color.FromRgb(0x00, 0x8C, 0x8C)),
                    "keyword" => (Color.FromRgb(0xF9, 0xB4, 0x6F), Color.FromRgb(0xB0, 0x5A, 0x00)),
                    "user" => (Color.FromRgb(0x9D, 0xA5, 0xB4), Color.FromRgb(0x56, 0x59, 0x5E)),
                    _ => (Color.FromRgb(0xFF, 0x6B, 0x6B), Color.FromRgb(0xC0, 0x19, 0x19)) // scripts and all asset kinds
                };
                return dark ? DarkColor : LightColor;
            }

            private static ImageSource CreateIcon(string kind, bool dark)
            {
                Color color = GetColor(kind, dark);
                SolidColorBrush brush = new(color);
                brush.Freeze();
                Pen pen = new(brush, 1.4);
                pen.Freeze();

                // All variable kinds (builtin, instance, global) use a cube icon
                if (kind is "variable" or "instance_var" or "global_var")
                    return CreateCubeIcon(pen);

                // Functions use a pair of curly braces
                if (kind == "function")
                    return CreateTextIcon("{ }", 12, "Consolas", FontWeights.Normal, brush);

                // Scripts and all asset kinds use a "RES" text badge
                if (kind is not ("constant" or "local" or "keyword" or "user"))
                    return CreateTextIcon("RES", 9, "Segoe UI", FontWeights.Bold, brush);

                // Remaining kinds keep simple geometric glyphs
                Geometry outline = null;
                Geometry filledShape = kind switch
                {
                    "constant" => CreatePolygon(new Point(8, 3), new Point(13, 8), new Point(8, 13), new Point(3, 8)),
                    "local" => CreatePolygon(new Point(5, 4), new Point(12, 8), new Point(5, 12)),
                    "keyword" => new RectangleGeometry(new Rect(4.5, 5, 7, 6), 3, 3),
                    _ => null // user
                };
                if (kind == "user")
                    outline = new RectangleGeometry(new Rect(3.5, 3.5, 9, 9), 2, 2);

                DrawingGroup drawings = new();
                if (outline is not null)
                    drawings.Children.Add(new GeometryDrawing(null, pen, outline));
                if (filledShape is not null)
                    drawings.Children.Add(new GeometryDrawing(brush, null, filledShape));

                DrawingImage image = new(drawings);
                image.Freeze();
                return image;
            }

            private static ImageSource CreateCubeIcon(Pen pen)
            {
                PathGeometry cube = new();
                cube.Figures.Add(new PathFigure(new Point(8, 2.5), new PathSegment[]
                {
                    new LineSegment(new Point(3.5, 5.25), true),
                    new LineSegment(new Point(8, 8), true),
                    new LineSegment(new Point(12.5, 5.25), true),
                    new LineSegment(new Point(8, 2.5), true)
                }, true));
                cube.Figures.Add(new PathFigure(new Point(3.5, 5.25), new PathSegment[]
                {
                    new LineSegment(new Point(3.5, 10.75), true),
                    new LineSegment(new Point(8, 13.5), true),
                    new LineSegment(new Point(8, 8), true),
                    new LineSegment(new Point(3.5, 5.25), true)
                }, true));
                cube.Figures.Add(new PathFigure(new Point(12.5, 5.25), new PathSegment[]
                {
                    new LineSegment(new Point(12.5, 10.75), true),
                    new LineSegment(new Point(8, 13.5), true),
                    new LineSegment(new Point(8, 8), true),
                    new LineSegment(new Point(12.5, 5.25), true)
                }, true));
                cube.Freeze();

                DrawingGroup drawings = new();
                drawings.Children.Add(new GeometryDrawing(null, pen, cube));

                DrawingImage image = new(drawings);
                image.Freeze();
                return image;
            }

            private static ImageSource CreateTextIcon(string text, double fontSize, string fontFamily, FontWeight weight, Brush brush)
            {
                FormattedText formatted = new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    new Typeface(new FontFamily(fontFamily), FontStyles.Normal, weight, FontStretches.Normal),
                    fontSize, Brushes.Black, 1.0);
                Geometry glyph = FitGeometry(formatted.BuildGeometry(new Point(0, 0)), 1.5);

                DrawingGroup drawings = new();
                drawings.Children.Add(new GeometryDrawing(brush, null, glyph));

                DrawingImage image = new(drawings);
                image.Freeze();
                return image;
            }

            private static Geometry FitGeometry(Geometry source, double padding)
            {
                Rect bounds = source.Bounds;
                if (bounds.IsEmpty)
                    return source;

                double scale = Math.Min((16 - 2 * padding) / bounds.Width, (16 - 2 * padding) / bounds.Height);
                double offsetX = (16 - bounds.Width * scale) / 2 - bounds.X * scale;
                double offsetY = (16 - bounds.Height * scale) / 2 - bounds.Y * scale;

                TransformGroup transform = new();
                transform.Children.Add(new ScaleTransform(scale, scale));
                transform.Children.Add(new TranslateTransform(offsetX, offsetY));
                transform.Freeze();

                Geometry result = source.Clone();
                result.Transform = transform;
                result.Freeze();
                return result;
            }

            private static Geometry CreatePolygon(params Point[] points)
            {
                List<PathSegment> segments = new(points.Length - 1);
                for (int i = 1; i < points.Length; i++)
                    segments.Add(new LineSegment(points[i], true));

                PathGeometry geometry = new();
                geometry.Figures.Add(new PathFigure(points[0], segments, true));
                geometry.Freeze();
                return geometry;
            }
        }
    }
}
