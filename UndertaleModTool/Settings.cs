using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using System.Windows;
using Underanalyzer.Decompiler;
using UndertaleModLib.Scripting;
using UndertaleModTool.Localization;
using UndertaleModRunner;
using UndertaleModTool.Update;

namespace UndertaleModTool
{
    /// <summary>
    /// Theme mode of the code editor (independently of the main app theme).
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter<CodeEditorThemeKind>))]
    public enum CodeEditorThemeKind
    {
        /// <summary>Match the main app dark mode setting.</summary>
        FollowApp,
        /// <summary>Always use the light editor theme.</summary>
        Light,
        /// <summary>Always use the dark editor theme.</summary>
        Dark,
        /// <summary>Use the opposite of the main app dark mode setting.</summary>
        InverseApp
    }

    public class Settings
    {
        public static readonly string AppDataFolder = Path.Join(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "UndertaleModTool");

        /// <summary>
        /// Whether the first-time setup window (language and file associations) should be shown on startup.
        /// </summary>
        public static bool ShouldShowSetupWindow { get; set; } = false;

        /// <summary>
        /// Whether the first-time setup window has been shown at least once.
        /// </summary>
        public bool SetupWindowShown { get; set; } = false;

        public string Version { get; set; } = MainWindow.Version;
        public string GameMakerStudioPath { get; set; } = "%appdata%\\GameMaker-Studio";
        public string GameMakerStudio2RuntimesPath { get; set; } = "%ProgramData%\\GameMakerStudio2\\Cache\\runtimes";
        public bool AssetOrderSwappingEnabled { get; set; } = false;
        public bool AutomaticFileAssociation { get; set; } = true;
        public bool TempRunMessageShow { get; set; } = true;
        public bool CheckForUpdates { get; set; } = true;

        /// <summary>
        /// Which update channel is used when checking for updates.
        /// </summary>
        public UpdateChannel UpdateChannel { get; set; } = Update.UpdateChannel.Nightly;

        /// <summary>
        /// Where stable releases are downloaded from. Nightly builds always come from GitHub.
        /// </summary>
        public UpdateSource UpdateSource { get; set; } = Update.UpdateSource.GitHub;

        /// <summary>
        /// MirrorChyan activation key used to download stable releases. Stored in the local settings
        /// file only and never shown in messages or logs.
        /// </summary>
        public string MirrorChyanCdk { get; set; } = "";

        /// <summary>
        /// Tag of the last stable release installed through the updater; used as the installed
        /// version for stable update checks.
        /// </summary>
        public string LastStableVersion { get; set; } = "";

        public bool WarnOnClose { get; set; } = true;

        private double _globalGridWidth = 20;
        private double _globalGridHeight = 20;
        public double GlobalGridWidth { get => _globalGridWidth; set { if (value >= 0) _globalGridWidth = value; } }
        public bool GridWidthEnabled { get; set; } = false;
        public double GlobalGridHeight { get => _globalGridHeight; set { if (value >= 0) _globalGridHeight = value; } }
        public bool GridHeightEnabled { get; set; } = false;

        public double GlobalGridThickness { get; set; } = 1;
        public bool GridThicknessEnabled { get; set; } = false;

        public string TransparencyGridColor1 { get; set; } = "#FF666666";
        public string TransparencyGridColor2 { get; set; } = "#FF999999";

        public string BackgroundImagePath { get; set; } = "";
        public double BackgroundOpacity { get; set; } = 0.3;
        public string BackgroundStretchMode { get; set; } = "UniformToFill";

        public bool EnableDarkMode { get; set; } = false;
        public CodeEditorThemeKind CodeEditorTheme { get; set; } = CodeEditorThemeKind.FollowApp;
        public bool TabMultiLine { get; set; } = false;
        public bool ShowDebuggerOption { get; set; } = false;
        public bool ShowButterscotchDebug { get; set; } = true;

        /// <summary>
        /// Which Butterscotch runtime "Run/Debug with Butterscotch" uses. Auto picks
        /// an out-of-process host from the game's native DLLs; InProcess keeps the
        /// embedded session for Android and troubleshooting.
        /// </summary>
        public ButterscotchArchitecture ButterscotchArchitecture { get; set; } = ButterscotchArchitecture.Auto;

        /// <summary>
        /// Optional path to a bsdbg-host.exe. Empty means auto-probe next to
        /// UndertaleModTool.exe and in native/win-&lt;arch&gt;.
        /// </summary>
        public string ButterscotchExecutablePath { get; set; } = "";
        public DecompilerSettings DecompilerSettings { get; set; }
        public const string DefaultInstanceIdPrefix = "inst_";
        public string InstanceIdPrefix { get; set; } = DefaultInstanceIdPrefix;

        public bool ShowNullEntriesInResourceTree { get; set; } = false;

        public bool CodeEditorShowCutCopyPaste { get; set; } = true;

        public WindowPlacementExtensions.WindowPlacement? MainWindowPlacement { get; set; } = null;
        public bool RememberWindowPlacements { get; set; } = false;

        public bool RecompileAllCodeSourcesOnProjectSave { get; set; } = false;

        /// <summary>
        /// Whether project edits are auto-saved to the project's own files on a timer, so a crash
        /// or a killed process cannot lose all unsaved work.
        /// </summary>
        public bool AutoSaveProjectEnabled { get; set; } = true;

        private int _autoSaveProjectIntervalSeconds = 120;

        /// <summary>
        /// Interval between project auto-saves, in seconds. Clamped to 30..3600 seconds when read.
        /// </summary>
        public int AutoSaveProjectIntervalSeconds
        {
            get => Math.Clamp(_autoSaveProjectIntervalSeconds, 30, 3600);
            set => _autoSaveProjectIntervalSeconds = value;
        }

        public bool ChangeTrackingEnabled { get; set; } = true;

        public List<string> RecentFiles { get; set; } = new();

        public bool CodeEditorWordWrap { get; set; } = true;
        public bool CodeEditorShowWhitespace { get; set; } = false;
        public bool CodeEditorShowHoverInfo { get; set; } = true;
        public bool CodeEditorAutoDiagnostics { get; set; } = true;
        public bool CodeEditorCheckArgumentCount { get; set; } = true;

        /// <summary>
        /// Enables dedicated qmdata/qmlua syntax sugar (@.path literals, qm./ql. calls) in the GML
        /// editor/compiler. Disable to treat all source as ordinary GML.
        /// </summary>
        public bool EnableQmSugar { get; set; } = true;

        /// <summary>
        /// User-defined GML code snippets available in the code editor's context menu.
        /// </summary>
        public List<CodeSnippet> CodeSnippets { get; set; } = new();

        public string Language { get; set; } = "en";

        /// <summary>
        /// How script names are shown in the Scripts menu.
        /// </summary>
        [JsonConverter(typeof(JsonStringEnumConverter<ScriptNameDisplayMode>))]
        public ScriptNameDisplayMode ScriptNameDisplay { get; set; } = ScriptNameDisplayMode.FileName;

        public static Settings Instance { get; private set; }

        /// <summary>
        /// Whether the code editor should currently use its dark theme,
        /// resolved from the code editor theme setting and the app dark mode setting.
        /// </summary>
        public static bool IsCodeEditorDark
        {
            get
            {
                if (Instance is null)
                    return false;

                return Instance.CodeEditorTheme switch
                {
                    CodeEditorThemeKind.Light => false,
                    CodeEditorThemeKind.Dark => true,
                    CodeEditorThemeKind.InverseApp => !Instance.EnableDarkMode,
                    _ => Instance.EnableDarkMode
                };
            }
        }

        public static JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true,
            AllowTrailingCommas = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        public Settings()
        {
            Instance = this;
        }

        public static void Load()
        {
            DecompilerSettings existingDecompilerSettings = Instance?.DecompilerSettings;

            try
            {
                string path = Path.Join(AppDataFolder, "settings.json");
                if (!File.Exists(path))
                {
                    // No settings JSON exists, so make a new one
                    _ = new Settings() { DecompilerSettings = existingDecompilerSettings ?? new() };
                    Save();

                    // This is theoretically a first bootup, so prompt for file associations
                    ShouldShowSetupWindow = true;
                    return;
                }

                // Read in data
                byte[] bytes = File.ReadAllBytes(path);
                JsonSerializer.Deserialize<Settings>(bytes, JsonOptions);

                // Handle upgrading settings here when needed
                bool changed = false;
                if (Instance.Version != MainWindow.Version)
                {
                    changed = true;
                    // Upgraded from an older version: show the first-time setup window if it has never been shown before
                    if (!Instance.SetupWindowShown)
                        ShouldShowSetupWindow = true;
                    // TODO: When necessary, account for any version upgrades
                }

                // Use existing decompiler settings (from last settings instance)
                if (existingDecompilerSettings is not null)
                    Instance.DecompilerSettings = existingDecompilerSettings;

                // If no settings were supplied at all, generate a new one (can be caused from downgrading)
                Instance.DecompilerSettings ??= new();

                // Auto-remove "argument{0}" syntax (become "arg{0}" by default)
                if (Instance.DecompilerSettings.UnknownArgumentNamePattern == "argument{0}")
                {
                    Instance.DecompilerSettings.UnknownArgumentNamePattern = "arg{0}";
                }

                // Update the version to this version
                Instance.Version = MainWindow.Version;
                if (changed)
                {
                    // Update settings to new version on disk as well
                    Save();
                }
            } 
            catch (Exception e)
            {
                MessageBox.Show(string.Format(LocalizationSource.GetString("Msg_FailedLoadSettings"), e.Message));
                new Settings() { DecompilerSettings = existingDecompilerSettings ?? new() };
            }
        }

        public static void Save()
        {
            try
            {
                Directory.CreateDirectory(AppDataFolder);
                string path = Path.Join(AppDataFolder, "settings.json");
                byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(Instance, JsonOptions);
                File.WriteAllBytes(path, bytes);
            }
            catch (Exception e)
            {
                MessageBox.Show(string.Format(LocalizationSource.GetString("Msg_FailedSaveSettings"), e.Message));
            }
        }
    }

    /// <summary>
    /// GML decompiler settings instance used by the main UndertaleModTool tool.
    /// </summary>
    public class DecompilerSettings : IDecompileSettings
    {
        /// <summary>
        /// Types of indents provided for in-tool decompilation.
        /// </summary>
        [JsonConverter(typeof(JsonStringEnumConverter<IndentStyleKind>))]
        public enum IndentStyleKind
        {
            FourSpaces,
            TwoSpaces,
            Tabs
        }

        // Inner settings used to store values that we don't have any business reimplementing
        [JsonIgnore]
        private DecompileSettings _innerSettings;

        /// <summary>
        /// Indentation style being used for decompilation.
        /// </summary>
        public IndentStyleKind IndentStyle { get; set; }

        /// <inheritdoc/>
        [JsonIgnore]
        public string IndentString
        {
            get => IndentStyle switch
            {
                IndentStyleKind.FourSpaces => "    ",
                IndentStyleKind.TwoSpaces => "  ",
                IndentStyleKind.Tabs => "\t",
                _ => throw new Exception("Unknown indent style")
            };
        }

        // Interface implementation (passes through to inner settings instance)
        public bool UseSemicolon { get => _innerSettings.UseSemicolon; set => _innerSettings.UseSemicolon = value; }
        public bool UseCSSColors { get => _innerSettings.UseCSSColors; set => _innerSettings.UseCSSColors = value; }
        public bool PrintWarnings { get => _innerSettings.PrintWarnings; set => _innerSettings.PrintWarnings = value; }
        public bool MacroDeclarationsAtTop { get => _innerSettings.MacroDeclarationsAtTop; set => _innerSettings.MacroDeclarationsAtTop = value; }
        public bool EmptyLineAfterBlockLocals { get => _innerSettings.EmptyLineAfterBlockLocals; set => _innerSettings.EmptyLineAfterBlockLocals = value; }
        public bool EmptyLineAroundEnums { get => _innerSettings.EmptyLineAroundEnums; set => _innerSettings.EmptyLineAroundEnums = value; }
        public bool EmptyLineAroundBranchStatements { get => _innerSettings.EmptyLineAroundBranchStatements; set => _innerSettings.EmptyLineAroundBranchStatements = value; }
        public bool EmptyLineBeforeSwitchCases { get => _innerSettings.EmptyLineBeforeSwitchCases; set => _innerSettings.EmptyLineBeforeSwitchCases = value; }
        public bool EmptyLineAfterSwitchCases { get => _innerSettings.EmptyLineAfterSwitchCases; set => _innerSettings.EmptyLineAfterSwitchCases = value; }
        public bool EmptyLineAroundFunctionDeclarations { get => _innerSettings.EmptyLineAroundFunctionDeclarations; set => _innerSettings.EmptyLineAroundFunctionDeclarations = value; }
        public bool EmptyLineAroundStaticInitialization { get => _innerSettings.EmptyLineAroundStaticInitialization; set => _innerSettings.EmptyLineAroundStaticInitialization = value; }
        public bool OpenBlockBraceOnSameLine { get => _innerSettings.OpenBlockBraceOnSameLine; set => _innerSettings.OpenBlockBraceOnSameLine = value; }
        public bool RemoveSingleLineBlockBraces { get => _innerSettings.RemoveSingleLineBlockBraces; set => _innerSettings.RemoveSingleLineBlockBraces = value; }
        public bool CleanupTry { get => _innerSettings.CleanupTry; set => _innerSettings.CleanupTry = value; }
        public bool CleanupElseToContinue { get => _innerSettings.CleanupElseToContinue; set => _innerSettings.CleanupElseToContinue = value; }
        public bool CleanupDefaultArgumentValues { get => _innerSettings.CleanupDefaultArgumentValues; set => _innerSettings.CleanupDefaultArgumentValues = value; }
        public bool CleanupBuiltinArrayVariables { get => _innerSettings.CleanupBuiltinArrayVariables; set => _innerSettings.CleanupBuiltinArrayVariables = value; }
        public bool CleanupLocalVarDeclarations { get => _innerSettings.CleanupLocalVarDeclarations; set => _innerSettings.CleanupLocalVarDeclarations = value; }
        public bool CleanupTemplateStrings { get => _innerSettings.CleanupTemplateStrings; set => _innerSettings.CleanupTemplateStrings = value; }
        public bool CreateEnumDeclarations { get => _innerSettings.CreateEnumDeclarations; set => _innerSettings.CreateEnumDeclarations = value; }
        public bool InferFunctionArgumentTypes { get => _innerSettings.InferFunctionArgumentTypes; set => _innerSettings.InferFunctionArgumentTypes = value; }
        public bool ReverseInferVariableTypes { get => _innerSettings.ReverseInferVariableTypes; set => _innerSettings.ReverseInferVariableTypes = value; }
        public bool InlinePropagateVariableTypes { get => _innerSettings.InlinePropagateVariableTypes; set => _innerSettings.InlinePropagateVariableTypes = value; }
        public bool InferObjectIdFromMemberAccess { get => _innerSettings.InferObjectIdFromMemberAccess; set => _innerSettings.InferObjectIdFromMemberAccess = value; }
        public bool PreScanAllCodeForTypes { get => _innerSettings.PreScanAllCodeForTypes; set => _innerSettings.PreScanAllCodeForTypes = value; }
        public string UnknownEnumName { get => _innerSettings.UnknownEnumName; set => _innerSettings.UnknownEnumName = value; }
        public string UnknownEnumValuePattern { get => _innerSettings.UnknownEnumValuePattern; set => _innerSettings.UnknownEnumValuePattern = value; }
        public string UnknownArgumentNamePattern { get => _innerSettings.UnknownArgumentNamePattern; set => _innerSettings.UnknownArgumentNamePattern = value; }
        public bool AllowLeftoverDataOnStack { get => _innerSettings.AllowLeftoverDataOnStack; set => _innerSettings.AllowLeftoverDataOnStack = value; }

        public DecompilerSettings()
        {
            RestoreDefaults();
        }

        /// <summary>
        /// Restores default values for all decompiler settings.
        /// </summary>
        public void RestoreDefaults()
        {
            _innerSettings = new DecompileSettings()
            {
                UnknownArgumentNamePattern = "arg{0}",
                RemoveSingleLineBlockBraces = true,
                EmptyLineAroundBranchStatements = true,
                EmptyLineBeforeSwitchCases = true
            };
            IndentStyle = IndentStyleKind.FourSpaces;
        }

        /// <inheritdoc/>
        public bool TryGetPredefinedDouble(double value, [MaybeNullWhen(false)] out string result, out bool isResultMultiPart)
        {
            // Pass through to inner settings instance, which has some predefined values already
            return _innerSettings.TryGetPredefinedDouble(value, out result, out isResultMultiPart);
        }
    }
}
