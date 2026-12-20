#pragma warning disable CA1416 // Validate platform compatibility

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Scripting;
using Microsoft.CodeAnalysis.Scripting;
using Microsoft.Win32;
using Newtonsoft.Json;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using UndertaleModLib;
using UndertaleModLib.Decompiler;
using UndertaleModLib.Models;
using UndertaleModLib.ModelsDebug;
using UndertaleModLib.Scripting;
using UndertaleModLib.Util;
using UndertaleModTool.Windows;
using UndertaleModTool.Localization;
using UndertaleModTool.Update;
using System.IO.Pipes;
using Ookii.Dialogs.Wpf;
using UndertaleModTool.Debugging;
using UndertaleModRunner;

using System.Windows.Data;
using System.Security.Cryptography;
using System.Collections.Concurrent;
using System.Runtime;
using SystemJson = System.Text.Json;
using System.Net.Http;
using System.Net;
using System.Globalization;
using System.Windows.Controls.Primitives;
using System.Runtime.CompilerServices;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Underanalyzer.Decompiler;
using UndertaleModLib.Project;

namespace UndertaleModTool
{
    public partial class MainWindow : Window, INotifyPropertyChanged, IScriptInterface, IWindowHost
    {
        /// Note for those who don't know what is "PropertyChanged.Fody" -
        /// it automatically adds "OnPropertyChanged()" to every property (or modify existing) of the class that implements INotifyPropertyChanged.
        /// It does that on code compilation.

        private Tab _currentTab;

        // Periodic auto-save of the open project's pending assets; null when no project is open or
        // auto-save is disabled (and temporarily during a whole-data-file save).
        private ProjectAutoSaver _projectAutoSaver;

        public UndertaleData Data { get; set; }
        public string FilePath { get; set; }
        public ProjectContext Project { get; set; } = null;
        public string ScriptPath { get; set; } // For the scripting interface specifically
        public DebugSessionService DebugSession { get; private set; } = null;

        public string TitleMain { get; set; }

        public static readonly RoutedUICommand CloseTabCommand = new RoutedUICommand(LocalizationSource.GetString("Cmd_CloseCurrentTab"), "CloseTab", typeof(MainWindow));
        public static readonly RoutedUICommand CloseAllTabsCommand = new RoutedUICommand(LocalizationSource.GetString("Cmd_CloseAllTabs"), "CloseAllTabs", typeof(MainWindow));
        public static readonly RoutedUICommand RestoreClosedTabCommand = new RoutedUICommand(LocalizationSource.GetString("Cmd_RestoreClosedTab"), "RestoreClosedTab", typeof(MainWindow));
        public static readonly RoutedUICommand SwitchToNextTabCommand = new RoutedUICommand(LocalizationSource.GetString("Cmd_SwitchToNextTab"), "SwitchToNextTab", typeof(MainWindow));
        public static readonly RoutedUICommand SwitchToPrevTabCommand = new RoutedUICommand(LocalizationSource.GetString("Cmd_SwitchToPrevTab"), "SwitchToPrevTab", typeof(MainWindow));
        public static readonly RoutedUICommand SearchInCodeCommand = new(LocalizationSource.GetString("Cmd_SearchInCode"), "SearchInCode", typeof(MainWindow));
        public static readonly RoutedUICommand NewProjectCommand = new(LocalizationSource.GetString("Cmd_NewProject"), "NewProject", typeof(MainWindow));
        public static readonly RoutedUICommand OpenProjectCommand = new(LocalizationSource.GetString("Cmd_OpenProject"), "OpenProject", typeof(MainWindow));
        public static readonly RoutedUICommand SaveProjectCommand = new(LocalizationSource.GetString("Cmd_SaveProject"), "SaveProject", typeof(MainWindow));
        public static readonly RoutedUICommand ViewProjectAssetsCommand = new(LocalizationSource.GetString("Cmd_ViewProjectAssets"), "ViewProjectAssets", typeof(MainWindow));
        public static readonly RoutedUICommand CloseProjectCommand = new(LocalizationSource.GetString("Cmd_CloseProject"), "CloseProject", typeof(MainWindow));
        public static readonly RoutedUICommand RunButterscotchCommand = new RoutedUICommand("Run with Butterscotch", "RunButterscotch", typeof(MainWindow), new InputGestureCollection { new KeyGesture(Key.F6) });
        public static readonly RoutedUICommand DebugButterscotchCommand = new RoutedUICommand("Debug with Butterscotch", "DebugButterscotch", typeof(MainWindow), new InputGestureCollection { new KeyGesture(Key.F6, ModifierKeys.Shift) });
        public static readonly RoutedUICommand CompareDataFilesCommand = new(LocalizationSource.GetString("Menu_Tools_CompareDataFiles"), "CompareDataFiles", typeof(MainWindow));
        public static readonly RoutedUICommand ApplyDataFilePatchCommand = new(LocalizationSource.GetString("Menu_Tools_ApplyDataFilePatch"), "ApplyDataFilePatch", typeof(MainWindow));
        public static readonly RoutedUICommand InstallQmSupportCommand = new(LocalizationSource.GetString("Menu_Tools_InstallQmSupport"), "InstallQmSupport", typeof(MainWindow));

        public ObservableCollection<Tab> Tabs { get; set; } = new();
        public Tab CurrentTab
        {
            get => _currentTab;
            set
            {
                _currentTab = value;
                OnPropertyChanged();
                OnPropertyChanged("Selected");
            }
        }
        public int CurrentTabIndex { get; set; } = 0;

        public object Highlighted { get; set; }
        public object Selected
        {
            get => CurrentTab?.CurrentObject;
            set
            {
                OnPropertyChanged();
                OpenInTab(value);
            } 
        }

        /// <summary>
        /// Whether the currently-selected object is exportable to a project.
        /// </summary>
        public bool IsSelectedProjectExportable { get; private set; }

        private static Visibility ToVisibility(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

        public Visibility IsGMS2 => (Data?.GeneralInfo?.Major ?? 0) >= 2 ? Visibility.Visible : Visibility.Collapsed;
        // God this is so ugly, if there's a better way, please, put in a pull request
        public Visibility IsExtProductIDEligible => (((Data?.GeneralInfo?.Major ?? 0) >= 2) || (((Data?.GeneralInfo?.Major ?? 0) == 1) && (((Data?.GeneralInfo?.Build ?? 0) >= 1773) || ((Data?.GeneralInfo?.Build ?? 0) == 1539)))) ? Visibility.Visible : Visibility.Collapsed;

        public List<Tab> ClosedTabsHistory { get; } = new();
        IList<Tab> IWindowHost.ClosedTabsHistory => ClosedTabsHistory;

        private ConditionalWeakTable<GMImage, BitmapSource> _bitmapSourceLookup { get; set; } = new();

        private ProjectAssetsWindow _projectAssetsWindow = null;

        public ChangeTracker ChangeTracker { get; } = new();
        private DispatcherTimer _treeRefreshTimer;
        private DispatcherTimer _searchRefreshTimer;

        public bool CanSave { get; set; }
        public bool CanSafelySave = false;
        public bool WasWarnedAboutTempRun = false;
        public bool FinishedMessageEnabled = true;
        public bool ScriptExecutionSuccess { get; set; } = true;
        public bool IsSaving { get; set; }
        public string ScriptErrorMessage { get; set; } = "";
        public string ExePath { get; private set; } = Program.GetExecutableDirectory();
        public string ScriptErrorType { get; set; } = "";

        public Action<Action> MainThreadAction => (f) => Dispatcher.Invoke(() => f());

        public enum SaveResult
        {
            NotSaved,
            Saved,
            Error
        }
        public enum ScrollDirection
        {
            Left,
            Right
        }

        private int progressValue;
        private Task updater;
        private CancellationTokenSource cts;
        private CancellationToken cToken;
        private readonly object bindingLock = new();
        private HashSet<string> syncBindings = new();
        private bool _roomRendererEnabled;

        public bool RoomRendererEnabled
        {
            get => _roomRendererEnabled;
            set
            {
                if (UndertaleRoomRenderer.RoomRendererTemplate is null)
                    UndertaleRoomRenderer.RoomRendererTemplate = (DataTemplate)DataEditor.FindResource("roomRendererTemplate");

                if (value)
                {
                    DataEditor.ContentTemplate = UndertaleRoomRenderer.RoomRendererTemplate;
                    UndertaleCachedImageLoader.ReuseTileBuffer = true;
                }
                else
                {
                    DataEditor.ContentTemplate = null;
                    CurrentTab.CurrentObject = LastOpenedObject;
                    LastOpenedObject = null;
                    UndertaleCachedImageLoader.Reset();
                    CachedTileDataLoader.Reset();
                }

                _roomRendererEnabled = value;
            }
        }
        public object LastOpenedObject { get; set; } // for restoring the object that was opened before room rendering

        public bool IsAppClosed { get; set; }

        public event PropertyChangedEventHandler PropertyChanged;
        protected void OnPropertyChanged([CallerMemberName] string name = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
        public void RaiseOnSelectedChanged()
        {
            OnPropertyChanged("Selected");
        }

        Window IWindowHost.Window => this;
        ContentControl IWindowHost.DataEditor => DataEditor;
        TabControlDark IWindowHost.TabController => TabController;

        // For delivering messages to LoaderDialogs
        public delegate void FileMessageEventHandler(string message);
        public event FileMessageEventHandler FileMessageEvent;

        private LoaderDialog scriptDialog;

        // Folder used for configuration, etc.
        public static string AppDataFolder => Settings.AppDataFolder;

        // Scripting interface-related
        private ScriptOptions scriptOptions;
        private Task scriptSetupTask;

        // Version info
        public static string Edition = "(Git: " + GitVersion.GetGitVersion().Substring(0, 7) + ")";

        // On debug, build with git versions and provided release version. Otherwise, use the provided release version only.
#if DEBUG || SHOW_COMMIT_HASH
        public static string Version = Assembly.GetExecutingAssembly().GetName().Version.ToString() + (Edition != "" ? " - " + Edition : "");
#else
        public static string Version = Assembly.GetExecutingAssembly().GetName().Version.ToString();
#endif

        private static readonly Color darkColor = Color.FromArgb(255, 32, 32, 32);
        private static readonly Color darkLightColor = Color.FromArgb(255, 48, 48, 48);
        private static readonly Color whiteColor = Color.FromArgb(255, 222, 222, 222);
        private static readonly SolidColorBrush grayTextBrush = new(Color.FromArgb(255, 179, 179, 179));
        private static readonly SolidColorBrush inactiveSelectionBrush = new(Color.FromArgb(255, 212, 212, 212));

        // Semi-transparent colors for background image mode
        // Two-tier transparency: decorative areas fully transparent, input controls semi-transparent
        private const byte bgAreaAlpha = 0;       // Fully transparent for TreeView, panels, editor area, tabs
        private const byte bgControlAlpha = 200;   // Semi-transparent for TextBox, Button, ComboBox (readability)
        private static readonly Dictionary<ResourceKey, object> appBgTranspLightStyle = new()
        {
            { SystemColors.WindowBrushKey, new SolidColorBrush(Color.FromArgb(bgAreaAlpha, 255, 255, 255)) },
            { SystemColors.ControlBrushKey, new SolidColorBrush(Color.FromArgb(bgAreaAlpha, 240, 240, 240)) },
            { SystemColors.ControlLightBrushKey, new SolidColorBrush(Color.FromArgb(bgAreaAlpha, 224, 224, 224)) },
            { SystemColors.MenuBrushKey, new SolidColorBrush(Color.FromArgb(bgControlAlpha, 240, 240, 240)) },
            // Ensure text colors are dark in light mode (in case dark mode keys weren't fully removed)
            { SystemColors.WindowTextBrushKey, new SolidColorBrush(Colors.Black) },
            { SystemColors.ControlTextBrushKey, new SolidColorBrush(Colors.Black) },
            { SystemColors.MenuTextBrushKey, new SolidColorBrush(Colors.Black) },
            { SystemColors.GrayTextBrushKey, new SolidColorBrush(Color.FromRgb(128, 128, 128)) },
            { SystemColors.HighlightTextBrushKey, new SolidColorBrush(Colors.White) },
        };
        private static readonly Dictionary<ResourceKey, object> appBgTranspDarkStyle = new()
        {
            { SystemColors.WindowBrushKey, new SolidColorBrush(Color.FromArgb(bgAreaAlpha, darkColor.R, darkColor.G, darkColor.B)) },
            { SystemColors.ControlBrushKey, new SolidColorBrush(Color.FromArgb(bgAreaAlpha, darkLightColor.R, darkLightColor.G, darkLightColor.B)) },
            { SystemColors.ControlLightBrushKey, new SolidColorBrush(Color.FromArgb(bgAreaAlpha, 60, 60, 60)) },
            { SystemColors.MenuBrushKey, new SolidColorBrush(Color.FromArgb(bgControlAlpha, darkLightColor.R, darkLightColor.G, darkLightColor.B)) },
            // Ensure text colors are white in dark mode
            { SystemColors.WindowTextBrushKey, new SolidColorBrush(whiteColor) },
            { SystemColors.ControlTextBrushKey, new SolidColorBrush(whiteColor) },
            { SystemColors.MenuTextBrushKey, new SolidColorBrush(whiteColor) },
            { SystemColors.GrayTextBrushKey, new SolidColorBrush(Color.FromArgb(255, 136, 136, 136)) },
            { SystemColors.HighlightTextBrushKey, new SolidColorBrush(whiteColor) },
        };
        private static readonly Dictionary<ResourceKey, object> appDarkStyle = new()
        {
            { SystemColors.WindowTextBrushKey, new SolidColorBrush(whiteColor) },
            { SystemColors.ControlTextBrushKey, new SolidColorBrush(whiteColor) },
            { SystemColors.WindowBrushKey, new SolidColorBrush(darkColor) },
            { SystemColors.ControlBrushKey, new SolidColorBrush(darkLightColor) },
            { SystemColors.ControlLightBrushKey, new SolidColorBrush(Color.FromArgb(255, 60, 60, 60)) },
            { SystemColors.MenuTextBrushKey, new SolidColorBrush(whiteColor) },
            { SystemColors.MenuBrushKey, new SolidColorBrush(darkLightColor) },
            { SystemColors.GrayTextBrushKey, new SolidColorBrush(Color.FromArgb(255, 136, 136, 136)) },
            { SystemColors.InactiveSelectionHighlightBrushKey, new SolidColorBrush(Color.FromArgb(255, 112, 112, 112)) },
            { SystemColors.HighlightBrushKey, new SolidColorBrush(Color.FromArgb(255, 80, 80, 80)) },
            { SystemColors.HighlightTextBrushKey, new SolidColorBrush(whiteColor) },
            { SystemColors.ControlDarkBrushKey, new SolidColorBrush(Color.FromArgb(255, 70, 70, 70)) },
            { SystemColors.ControlLightLightBrushKey, new SolidColorBrush(Color.FromArgb(255, 50, 50, 50)) }
        };

        // Filters for all data files, and for only main data files
        private static string DataFileFilter => LocalizationSource.GetString("Filter_DataFiles") + "|*.win;*.unx;*.ios;*.droid;*.wad;audiogroup*.dat|" + LocalizationSource.GetString("Filter_AllFiles") + "|*";
        private static string MainDataFileFilter => LocalizationSource.GetString("Filter_MainDataFiles") + "|*.win;*.unx;*.ios;*.droid;*.wad|" + LocalizationSource.GetString("Filter_AllFiles") + "|*";

        public MainWindow()
        {
            InitializeComponent();
            this.DataContext = this;
            DebugSession = new DebugSessionService(this);
            DebugSession.Updated += UpdateDebugPanelState;
            DebugSession.Stopped += state =>
            {
                foreach (UndertaleCodeEditor editor in FindVisualChildren<UndertaleCodeEditor>(this))
                    editor.ClearStoppedLineHighlight();

                StackFrameInfo frame = state?.Stop?.Frame;
                if (frame is not null)
                {
                    foreach (UndertaleCodeEditor editor in FindVisualChildren<UndertaleCodeEditor>(this))
                        editor.HighlightStoppedLine(frame.CodeIndex, frame.Ip);
                }
            };

            Highlighted = new DescriptionView(LocalizationSource.GetString("Main_WelcomeHeading"), LocalizationSource.GetString("Main_WelcomeDescription"));
            OpenInTab(Highlighted);

            TitleMain = LocalizationSource.GetString("Common_UndertaleModTool") + " by krzys_h by GenOuka v:" + Version;

            CanSave = false;
            CanSafelySave = false;

            scriptSetupTask = Task.Run(() =>
            {
                scriptOptions = ScriptingUtil.CreateDefaultScriptOptions()
                                             .AddImports("UndertaleModTool")
                                             .AddReferences(GetType().GetTypeInfo().Assembly,
                                                            typeof(JsonConvert).GetTypeInfo().Assembly);
            });

            var resources = Application.Current.Resources;
            resources["CustomTextBrush"] = SystemColors.ControlTextBrush;
            resources["CustomControlBrush"] = SystemColors.ControlBrush;
            resources["CustomTextBoxBrush"] = SystemColors.WindowBrush;
            resources[SystemColors.GrayTextBrushKey] = grayTextBrush;
            resources[SystemColors.InactiveSelectionHighlightBrushKey] = inactiveSelectionBrush;

            _treeRefreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            _treeRefreshTimer.Tick += (s, e) =>
            {
                _treeRefreshTimer.Stop();
                UpdateTree();
            };

            _searchRefreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            _searchRefreshTimer.Tick += (s, e) =>
            {
                _searchRefreshTimer.Stop();
                UpdateTree();
            };

            ChangeTracker.ModifiedChanged += (s, e) =>
            {
                if (!_treeRefreshTimer.IsEnabled)
                    _treeRefreshTimer.Start();
            };
        }

        /// <summary>
        /// Returns a <see cref="BitmapSource"/> instance for the given <see cref="GMImage"/>.
        /// If a previously-created instance has not yet been garbage collected, this will return that instance.
        /// </summary>
        public BitmapSource GetBitmapSourceForImage(GMImage image)
        {
            if (_bitmapSourceLookup.TryGetValue(image, out BitmapSource foundSource))
            {
                return foundSource;
            }

            GMImage srcImage = image;
            if (image.Format == GMImage.ImageFormat.Unknown)
            {
                srcImage = new GMImage(1, 1);
            }

            GMImage rawImage = srcImage.ConvertToRawBgra();
            int stride = rawImage.Width * 4;
            byte[] pixelData = (rawImage == srcImage)
                ? rawImage.GetRawImageData().ToArray()
                : rawImage.GetRawImageDataArray();
            BitmapSource bitmap = BitmapSource.Create(rawImage.Width, rawImage.Height, 96, 96, PixelFormats.Bgra32, null, pixelData, stride);
            bitmap.Freeze();

            try
            {
                _bitmapSourceLookup.Add(image, bitmap);
            }
            catch (ArgumentException)
            {
                if (_bitmapSourceLookup.TryGetValue(image, out BitmapSource existing))
                    return existing;
            }

            return bitmap;
        }

        // "attr" is actually "DwmWindowAttribute", but I only need the one value from it
        [DllImport("dwmapi.dll", PreserveSig = true)]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, uint attr, ref int attrValue, int attrSize);
        private const uint DWMWA_USE_IMMERSIVE_DARK_MODE = 20;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        public void UpdateTree()
        {
            foreach (var child in (MainTree.Items[0] as TreeViewItem).Items)
                ((child as TreeViewItem).ItemsSource as ICollectionView)?.Refresh();
        }
        /*
        private static bool IsLikelyRunFromZipFolder()
        {
            var path = System.Environment.CurrentDirectory;
            var fileInfo = new FileInfo(path);
            return fileInfo.Attributes.HasFlag(FileAttributes.ReadOnly);
        }

        private static bool IsRunFromTempFolder()
        {
            var path = System.Environment.CurrentDirectory;
            var temp = Path.GetTempPath();
            return path.IndexOf(temp, StringComparison.OrdinalIgnoreCase) == 0;
        }
        */
        private void Window_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            // This event is used because on initialization the window handle is null,
            // and on "Window_Loaded" the dark mode for title bar is rendered incorrectly.

            if (!IsVisible || IsLoaded)
                return;

            Settings.Load();

            string lang = Settings.Instance.Language ?? "en";
            LocalizationSource.Instance.CurrentCulture = new System.Globalization.CultureInfo(lang);

            if (Settings.Instance.RememberWindowPlacements)
                this.SetPlacement(Settings.Instance.MainWindowPlacement);

            if (Settings.Instance.EnableDarkMode)
            {
                SetDarkMode(true, true);
                SetDarkTitleBarForWindow(this, true, false);
            }

            try
            {
                SetTransparencyGridColors(Settings.Instance.TransparencyGridColor1, Settings.Instance.TransparencyGridColor2);
            }
            catch (FormatException) { }

            ApplyCustomBackground();
        }
        private async void Window_Loaded(object sender, RoutedEventArgs e)
        {
            try
            {
                // Load settings to see if we should run the first-time setup
                if (Settings.Instance is null)
                {
                    Settings.Load();
                }

                // First-time setup: pick a language and whether to associate files
                if (Settings.ShouldShowSetupWindow)
                {
                    new SetupWindow { Owner = this }.ShowDialog();
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine(ex.ToString());
            }

            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                try
                {
                    bool shouldAssociate = true;
                    if (File.Exists("dna.txt"))
                    {
                        shouldAssociate = false;
                    }
                    if (!shouldAssociate)
                    {
                        // Shouldn't associate, so turn it off and save that setting
                        Settings.Instance.AutomaticFileAssociation = false;
                        Settings.Save();
                    }

                    // Associate file types if enabled
                    if (Settings.Instance.AutomaticFileAssociation)
                    {
                        FileAssociations.CreateAssociations();
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine(ex.ToString());
                }
            }

            _ = CheckForUpdatesAutomatically();

            var args = Environment.GetCommandLineArgs();
            bool isLaunch = false;
            bool isSpecialLaunch = false;
            if (args.Length > 1)
            {
                if (args.Length > 2)
                {
                    isLaunch = args[2] == "launch";
                    isSpecialLaunch = args[2] == "special_launch";
                }

                string arg = args[1];
                if (File.Exists(arg))
                {
                    await OpenFileGeneric(arg, true, isLaunch || isSpecialLaunch);
                }
                else if (arg == "deleteTempFolder") // if was launched from UndertaleModToolUpdater
                {
                    _ = Task.Run(() =>
                    {
                        Process[] updaterInstances = Process.GetProcessesByName("UndertaleModToolUpdater");
                        bool updaterClosed = false;

                        if (updaterInstances.Length > 0)
                        {
                            foreach (Process instance in updaterInstances)
                            {
                                if (!instance.WaitForExit(5000))
                                    this.ShowWarning(LocalizationSource.GetString("Msg_UpdaterDidntExit"));
                                else
                                    updaterClosed = true;
                            }
                        }
                        else
                            updaterClosed = true;

                        if (updaterClosed)
                        {
                            bool deleted = false;
                            string exMessage = "(error message is missing)";
                            string tempFolder = Path.Join(Path.GetTempPath(), "UndertaleModTool");

                            for (int i = 0; i <= 5; i++)
                            {
                                try
                                {
                                    Directory.Delete(tempFolder, true);

                                    deleted = true;
                                    break;
                                }
                                catch (Exception ex)
                                {
                                    exMessage = ex.Message;
                                }

                                Thread.Sleep(1000);
                            }

                            if (!deleted)
                                this.ShowWarning(string.Format(LocalizationSource.GetString("Msg_UpdaterTempFolderError"), exMessage));
                        }
                    });
                }

                if (isSpecialLaunch)
                {
                    RuntimePicker picker = new RuntimePicker();
                    picker.Owner = this;
                    var runtime = picker.Pick(FilePath, Data);
                    if (runtime == null)
                        return;
                    Process.Start(new ProcessStartInfo(runtime.Path, ["-game", FilePath]));
                    Environment.Exit(0);
                }
                else if (isLaunch)
                {
                    string gameExeName = Data?.GeneralInfo?.FileName?.Content;
                    if (gameExeName is null || FilePath is null)
                    {
                        ScriptError(LocalizationSource.GetString("Msg_NullGameExe"));
                        Environment.Exit(0);
                    }
                    string gameExePath = Paths.TryJoinVerifyWithinDirectory(Path.GetDirectoryName(FilePath), gameExeName + ".exe");
                    if (gameExePath is null)
                    {
                        ScriptError(LocalizationSource.GetString("Msg_GameExePathEscaped"));
                        Environment.Exit(0);
                    }
                    if (!File.Exists(gameExePath))
                    {
                        ScriptError(string.Format(LocalizationSource.GetString("Msg_CantFindGameExe"), gameExePath));
                        Environment.Exit(0);
                    }
                    if (!File.Exists(FilePath))
                    {
                        ScriptError(string.Format(LocalizationSource.GetString("Msg_CantFindDataFile"), FilePath));
                        Environment.Exit(0);
                    }
                    Process.Start(new ProcessStartInfo(gameExePath, ["-game", FilePath, "-debugoutput", Path.ChangeExtension(FilePath, ".gamelog.txt")]));
                    Environment.Exit(0);
                }
                else if (args.Length > 2)
                {
                    _ = ListenChildConnection(args[2]);
                }
            }

            RunGMSDebuggerItem.Visibility = ToVisibility(Settings.Instance.ShowDebuggerOption);

            Visibility butterscotchVisibility = ToVisibility(Settings.Instance.ShowButterscotchDebug);
            RunButterscotchItem.Visibility = butterscotchVisibility;
            DebugButterscotchItem.Visibility = butterscotchVisibility;

            IsTabMultiLine = Settings.Instance.TabMultiLine;
            UpdateTabLayout();

            Tabs.CollectionChanged += (s, args) => Dispatcher.BeginInvoke(() => UpdateTabScrollButtonsVisibility());
            TabsGrid.SizeChanged += (s, args) => UpdateTabScrollButtonsVisibility();
        }

        public Dictionary<string, NamedPipeServerStream> childFiles = new Dictionary<string, NamedPipeServerStream>();

        public void OpenChildFile(string filename, string chunkName, int itemIndex)
        {
            if (childFiles.ContainsKey(filename))
            {
                try
                {
                    StreamWriter existingwriter = new StreamWriter(childFiles[filename]);
                    existingwriter.WriteLine(chunkName + ":" + itemIndex);
                    existingwriter.Flush();
                    return;
                }
                catch (IOException e)
                {
                    Debug.WriteLine(e);
                    childFiles.Remove(filename);
                }
            }

            string key = Guid.NewGuid().ToString();

            string dir = Path.GetDirectoryName(FilePath);
            string childFilePath = Paths.TryJoinVerifyWithinDirectory(dir, filename);
            if (childFilePath is null)
            {
                ScriptError(LocalizationSource.GetString("Msg_ChildFileEscaped"));
                return;
            }
            Process.Start(new ProcessStartInfo(Environment.ProcessPath, [childFilePath, key]));

            var server = new NamedPipeServerStream(key);
            server.WaitForConnection();
            childFiles.Add(filename, server);

            StreamWriter writer = new StreamWriter(childFiles[filename]);
            writer.WriteLine(chunkName + ":" + itemIndex);
            writer.Flush();
        }

        public void CloseChildFiles()
        {
            foreach (var pair in childFiles)
            {
                pair.Value.Close();
            }
            childFiles.Clear();
        }

        public async Task ListenChildConnection(string key)
        {
            var client = new NamedPipeClientStream(key);
            client.Connect();
            StreamReader reader = new StreamReader(client);

            while (true)
            {
                string[] thingToOpen = (await reader.ReadLineAsync()).Split(':');
                if (thingToOpen.Length != 2)
                    throw new Exception("ummmmm");
                if (thingToOpen[0] != "AUDO") // Just pretend I'm not hacking it together that poorly
                    throw new Exception("errrrr");
                OpenInTab(Data.EmbeddedAudio[Int32.Parse(thingToOpen[1])], false, "Embedded Audio");
                Activate();
            }
        }

        public static void SetDarkMode(bool enable, bool isStartup = false)
        {
            var resources = Application.Current.Resources;

            var mainWindow = Application.Current.MainWindow as MainWindow;
            mainWindow.TabController.SetDarkMode(enable);
            
            if (enable)
            {
                foreach (var pair in appDarkStyle)
                    resources[pair.Key] = pair.Value;

                resources["CustomTextBrush"] = new SolidColorBrush(whiteColor);
                resources["CustomControlBrush"] = new SolidColorBrush(darkLightColor);
                resources["CustomTextBoxBrush"] = new SolidColorBrush(darkColor);

                Windows.TextInput.BGColor = System.Drawing.Color.FromArgb(darkColor.R,
                                                                          darkColor.G,
                                                                          darkColor.B);
                Windows.TextInput.TextBoxBGColor = System.Drawing.Color.FromArgb(darkLightColor.R,
                                                                                 darkLightColor.G,
                                                                                 darkLightColor.B);
                Windows.TextInput.TextColor = System.Drawing.Color.FromArgb(whiteColor.R,
                                                                            whiteColor.G,
                                                                            whiteColor.B);
            }
            else
            {
                foreach (ResourceKey key in appDarkStyle.Keys)
                    resources.Remove(key);

                resources["CustomTextBrush"] = SystemColors.ControlTextBrush;
                resources["CustomControlBrush"] = SystemColors.ControlBrush;
                resources["CustomTextBoxBrush"] = SystemColors.WindowBrush;
                resources[SystemColors.GrayTextBrushKey] = grayTextBrush;
                resources[SystemColors.InactiveSelectionHighlightBrushKey] = inactiveSelectionBrush;

                Windows.TextInput.BGColor = System.Drawing.SystemColors.Window;
                Windows.TextInput.TextBoxBGColor = System.Drawing.SystemColors.ControlLight;
                Windows.TextInput.TextColor = System.Drawing.SystemColors.ControlText;
            }

            if (!isStartup)
                SetDarkTitleBarForWindows(enable);

            // Re-apply background transparency if a background image is active
            if (Settings.Instance is not null && !string.IsNullOrEmpty(Settings.Instance.BackgroundImagePath))
                ApplyBackgroundTransparency(true);

            // Re-apply the code editor theme to every open window
            ApplyCodeEditorThemes();
        }

        /// <summary>
        /// Re-applies the theme of every currently open code editor,
        /// resolved from the code editor theme setting.
        /// </summary>
        public static void ApplyCodeEditorThemes()
        {
            foreach (Window w in Application.Current.Windows)
            {
                if (w is not IWindowHost host)
                    continue;
                UndertaleCodeEditor codeEditor = FindVisualChild<UndertaleCodeEditor>(host.DataEditor);
                codeEditor?.ApplyTheme(Settings.IsCodeEditorDark);
            }
        }
        private static void SetDarkTitleBarForWindows(bool enable)
        {
            Window activeWindow = null;
            foreach (Window w in Application.Current.Windows)
            {
                if (w.IsActive)
                {
                    activeWindow = w;
                    break;
                }
            }

            foreach (Window w in Application.Current.Windows)
                SetDarkTitleBarForWindow(w, enable);

            activeWindow?.Activate();
        }
        public static void SetDarkTitleBarForWindow(Window w, bool enable, bool isNotLoaded = true)
        {
            try
            {
                int enableValue = enable ? 1 : 0;
                IntPtr handle = new WindowInteropHelper(w).Handle;
                if (handle == IntPtr.Zero)
                    throw new InvalidOperationException("The window handle is null.");

                _ = DwmSetWindowAttribute(handle, DWMWA_USE_IMMERSIVE_DARK_MODE, ref enableValue, sizeof(int));
                if (isNotLoaded)
                    _ = SetWindowPos(handle, IntPtr.Zero, 0, 0, 0, 0, 0x0001 | 0x0002); // SWP_NOSIZE | SWP_NOMOVE
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"SetDarkTitleBarForWindow() error for window \"{w}\" - {ex.GetType()}: {ex.Message}");
            }
        }
        public static void SetDarkTitleBarForWindow(System.Windows.Forms.Form form, bool enable, bool isNotLoaded = true)
        {
            try
            {
                int enableValue = enable ? 1 : 0;
                if (form.Handle == IntPtr.Zero)
                    throw new InvalidOperationException("The window handle is null.");

                _ = DwmSetWindowAttribute(form.Handle, DWMWA_USE_IMMERSIVE_DARK_MODE, ref enableValue, sizeof(int));
                if (isNotLoaded)
                    _ = SetWindowPos(form.Handle, IntPtr.Zero, 0, 0, 0, 0, 0x0001 | 0x0002); // SWP_NOSIZE | SWP_NOMOVE
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"SetDarkTitleBarForWindow() error for window \"{form}\" - {ex.GetType()}: {ex.Message}");
            }
        }

        public static void SetTransparencyGridColors(string color1, string color2)
        {
            Application.Current.Resources["TransparencyGridColor1"] = new SolidColorBrush((Color)System.Windows.Media.ColorConverter.ConvertFromString(color1));
            Application.Current.Resources["TransparencyGridColor2"] = new SolidColorBrush((Color)System.Windows.Media.ColorConverter.ConvertFromString(color2));
        }

        public static void ApplyCustomBackground()
        {
            var mainWindow = Application.Current.MainWindow as MainWindow;
            if (mainWindow == null) return;

            var img = mainWindow.CustomBackgroundImage;
            var settings = Settings.Instance;

            bool hasBackground = !string.IsNullOrEmpty(settings.BackgroundImagePath) && File.Exists(settings.BackgroundImagePath);

            if (!hasBackground)
            {
                img.Source = null;
                ApplyBackgroundTransparency(false);
                return;
            }

            try
            {
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.UriSource = new Uri(settings.BackgroundImagePath);
                bitmap.EndInit();
                bitmap.Freeze();

                img.Source = bitmap;
                img.Opacity = Math.Clamp(settings.BackgroundOpacity, 0.0, 1.0);

                img.Stretch = settings.BackgroundStretchMode switch
                {
                    "None" => Stretch.None,
                    "Fill" => Stretch.Fill,
                    "Uniform" => Stretch.Uniform,
                    _ => Stretch.UniformToFill
                };

                ApplyBackgroundTransparency(true);
            }
            catch (Exception)
            {
                img.Source = null;
                ApplyBackgroundTransparency(false);
            }
        }

        public static void ApplyBackgroundTransparency(bool enable)
        {
            var mainWindow = Application.Current.MainWindow as MainWindow;
            if (mainWindow == null) return;

            // Use mainWindow.Resources instead of Application.Current.Resources
            // so that sub-windows (Settings, Find, etc.) are not affected
            var resources = mainWindow.Resources;

            bool isDarkMode = Settings.Instance.EnableDarkMode;
            var transpStyle = isDarkMode ? appBgTranspDarkStyle : appBgTranspLightStyle;

            if (enable)
            {
                // Apply transparent/semi-transparent background brushes at window level only
                foreach (var pair in transpStyle)
                    resources[pair.Key] = pair.Value;

                // Semi-transparent CustomControlBrush for ButtonDark, ComboBoxDark etc.
                if (isDarkMode)
                    resources["CustomControlBrush"] = new SolidColorBrush(Color.FromArgb(bgControlAlpha, darkLightColor.R, darkLightColor.G, darkLightColor.B));
                else
                    resources["CustomControlBrush"] = new SolidColorBrush(Color.FromArgb(bgControlAlpha, 240, 240, 240));

                // Semi-transparent CustomTextBoxBrush for TextBoxDark
                if (isDarkMode)
                    resources["CustomTextBoxBrush"] = new SolidColorBrush(Color.FromArgb(bgControlAlpha, darkColor.R, darkColor.G, darkColor.B));
                else
                    resources["CustomTextBoxBrush"] = new SolidColorBrush(Color.FromArgb(bgControlAlpha, 255, 255, 255));

                // Ensure CustomTextBrush matches the mode
                resources["CustomTextBrush"] = isDarkMode
                    ? new SolidColorBrush(whiteColor)
                    : new SolidColorBrush(Colors.Black);

                // Make tab items transparent
                mainWindow.TabController.SetBackgroundTransparency(true);

                // Make code editor backgrounds semi-transparent
                var codeEditor = FindVisualChild<UndertaleCodeEditor>(mainWindow.DataEditor);
                codeEditor?.SetBackgroundTransparency(true);
            }
            else
            {
                // Remove transparency overrides from window-level resources
                foreach (ResourceKey key in transpStyle.Keys)
                    resources.Remove(key);

                if (isDarkMode)
                {
                    // Re-apply dark mode opaque brushes at window level
                    foreach (var pair in appDarkStyle)
                        resources[pair.Key] = pair.Value;
                    resources["CustomControlBrush"] = new SolidColorBrush(darkLightColor);
                    resources["CustomTextBoxBrush"] = new SolidColorBrush(darkColor);
                }
                else
                {
                    resources["CustomControlBrush"] = SystemColors.ControlBrush;
                    resources["CustomTextBoxBrush"] = SystemColors.WindowBrush;
                }

                // Restore tab items to normal
                mainWindow.TabController.SetBackgroundTransparency(false);

                // Restore code editor backgrounds to opaque
                var codeEditor = FindVisualChild<UndertaleCodeEditor>(mainWindow.DataEditor);
                codeEditor?.SetBackgroundTransparency(false);
            }
        }

        private void Command_New(object sender, ExecutedRoutedEventArgs e)
        {
            MakeNewDataFile();
        }
        public bool MakeNewDataFile()
        {
            if (Data != null)
            {
                if (this.ShowQuestion(LocalizationSource.GetString("Msg_ProjectOpenNewConfirm")) == MessageBoxResult.No)
                    return false;
            }
            _ = this.Dispatcher.BeginInvoke(() =>
            {
                CommandBox.Text = "";
            });

            DisposeGameData();

            FilePath = null;
            Data = UndertaleData.CreateNew();
            Data.ToolInfo.DecompilerSettings = SettingsWindow.DecompilerSettings;
            Data.ToolInfo.InstanceIdPrefix = () => SettingsWindow.InstanceIdPrefix;
            CloseChildFiles();
            ChangeTracker.Initialize(Data);
            OnPropertyChanged("Data");
            OnPropertyChanged("FilePath");
            OnPropertyChanged("IsGMS2");

            BackgroundsItemsList.Header = IsGMS2 == Visibility.Visible ? LocalizationSource.GetString("Main_TileSets") : LocalizationSource.GetString("Main_BackgroundsTileSets");

            Highlighted = new DescriptionView(LocalizationSource.GetString("Main_WelcomeHeading"), LocalizationSource.GetString("Main_NewFileDescription"));
            OpenInTab(Highlighted);

            CanSave = true;
            CanSafelySave = true;

            return true;
        }

        private async void Window_Drop(object sender, DragEventArgs e)
        {
            // ignore drop events inside the main window (e.g. resource tree)
            if (sender is MainWindow)
            {
                // try to detect stuff, autoConvert is false because we don't want any conversion.
                if (e.Data.GetDataPresent(DataFormats.FileDrop, false))
                {
                    string filepath = ((string[])e.Data.GetData(DataFormats.FileDrop))[0];
                    string fileext = Path.GetExtension(filepath);

                    if (fileext == ".csx")
                    {
                        if (this.ShowQuestion(string.Format(LocalizationSource.GetString("Msg_RunScriptQuestion"), filepath)) == MessageBoxResult.Yes)
                            await RunScript(filepath);
                    }
                    else if (FileAssociations.Extensions.Contains(fileext) || fileext == ".dat" /* audiogroup */ || fileext.Equals(".wad", StringComparison.OrdinalIgnoreCase))
                    {
                        if (this.ShowQuestion(string.Format(LocalizationSource.GetString("Msg_OpenDataFileQuestion"), filepath)) == MessageBoxResult.Yes)
                            await OpenFileGeneric(filepath, true);
                    }
                    // else, do something?
                }
            }
        }

        public async Task<bool> DoOpenDialog()
        {
            OpenFileDialog dlg = new()
            {
                DefaultExt = "win",
                Filter = DataFileFilter
            };

            if (dlg.ShowDialog(this) == true)
            {
                await OpenFileGeneric(dlg.FileName, true);
                return true;
            }
            return false;
        }
        public async Task<bool> DoSaveDialog(bool suppressDebug = false)
        {
            // If a project is open, save to its save data file specifically
            if (Project is not null)
            {
                if (this.ShowQuestionWithCancel(LocalizationSource.GetString("Msg_SaveToProjectDataFile")) == MessageBoxResult.Yes)
                {
                    await SaveFile(Project.SaveDataPath, suppressDebug);
                    return true;
                }
                return false;
            }

            // Regular save dialog
            SaveFileDialog dlg = new()
            {
                DefaultExt = "win",
                Filter = DataFileFilter,
                FileName = FilePath
            };
            if (dlg.ShowDialog(this) == true)
            {
                await SaveFile(dlg.FileName, suppressDebug);
                return true;
            }
            return false;
        }

        public async Task<SaveResult> SaveCodeChanges()
        {
            SaveResult result = SaveResult.NotSaved;

            UndertaleCodeEditor codeEditor;
            try
            {
                DependencyObject child = VisualTreeHelper.GetChild(DataEditor, 0);
                var editor = VisualTreeHelper.GetChild(child, 0);
                if (editor is null)
                    return SaveResult.Error;

                codeEditor = editor as UndertaleCodeEditor;
                if (codeEditor is null)
                    return result;
            }
            catch (Exception ex)
            {
                Debug.WriteLine(ex);
                return SaveResult.Error;
            }
            
            if (codeEditor.DecompiledChanged || codeEditor.DisassemblyChanged)
            {
                IsSaving = true;

                await codeEditor.SaveChanges();
                //"IsSaving" should became false on success

                result = IsSaving ? SaveResult.Error : SaveResult.Saved;
                IsSaving = false;
            }

            return result;
        }

        private void Command_Open(object sender, ExecutedRoutedEventArgs e)
        {
            if (Project is not null)
            {
                if (this.ShowQuestionWithCancel(LocalizationSource.GetString("Msg_ProjectOpenOpenDataFile"), MessageBoxImage.Warning, LocalizationSource.GetString("Msg_ProjectCurrentlyOpen")) != MessageBoxResult.Yes)
                {
                    // Abort opening new file
                    return;
                }
            }

            _ = DoOpenDialog();
        }

        /// <summary>
        /// Single open-file dispatch used by every entry point (Open menu / Ctrl+O,
        /// recent files, drag&amp;drop, command line): wad asset packages are handed to the
        /// WAD module's own window, everything else goes to the regular data.win pipeline.
        /// </summary>
        private async Task OpenFileGeneric(string filePath, bool preventClose = false, bool onlyGeneralInfo = false)
        {
            if (string.Equals(Path.GetExtension(filePath), ".wad", StringComparison.OrdinalIgnoreCase))
                UndertaleModWad.WadEditorWindow.ShowWad(filePath);
            else
                await LoadFile(filePath, preventClose, onlyGeneralInfo);
        }

        private const int MaxRecentFiles = 10;

        public static void AddRecentFile(string filePath)
        {
            var recentFiles = Settings.Instance.RecentFiles;
            recentFiles.Remove(filePath);
            recentFiles.Insert(0, filePath);
            if (recentFiles.Count > MaxRecentFiles)
                recentFiles.RemoveRange(MaxRecentFiles, recentFiles.Count - MaxRecentFiles);
            Settings.Save();
        }

        public static void RemoveRecentFile(string filePath)
        {
            Settings.Instance.RecentFiles.Remove(filePath);
            Settings.Save();
        }

        public static void ClearRecentFiles()
        {
            Settings.Instance.RecentFiles.Clear();
            Settings.Save();
        }

        private void RecentFilesItem_SubmenuOpened(object sender, RoutedEventArgs e)
        {
            var item = sender as MenuItemDark;
            item.Items.Clear();

            var recentFiles = Settings.Instance.RecentFiles;
            if (recentFiles is null || recentFiles.Count == 0)
            {
                var emptyItem = new MenuItem
                {
                    Header = LocalizationSource.GetString("Menu_File_RecentFiles_None"),
                    IsEnabled = false
                };
                item.Items.Add(emptyItem);
                return;
            }

            for (int i = 0; i < recentFiles.Count; i++)
            {
                string path = recentFiles[i];
                var menuItem = new MenuItem
                {
                    Header = $"_{i + 1} {path}",
                    Tag = path
                };
                menuItem.Click += RecentFile_Click;
                item.Items.Add(menuItem);
            }

            item.Items.Add(new Separator());
            var clearItem = new MenuItem
            {
                Header = LocalizationSource.GetString("Menu_File_RecentFiles_Clear")
            };
            clearItem.Click += (s, args) =>
            {
                ClearRecentFiles();
            };
            item.Items.Add(clearItem);

            item.UpdateLayout();
            Popup popup = FindVisualChild<Popup>(item);
            var content = popup?.Child as Border;
            if (content is not null)
            {
                if (Settings.Instance.EnableDarkMode)
                    content.Background = appDarkStyle[SystemColors.MenuBrushKey] as SolidColorBrush;
                else
                    content.Background = SystemColors.MenuBrush;
            }
        }

        private async void RecentFile_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not MenuItem menuItem)
                return;

            string filePath = menuItem.Tag as string;
            if (filePath is null)
                return;

            if (!File.Exists(filePath))
            {
                this.ShowWarning(string.Format(LocalizationSource.GetString("Msg_RecentFileNotFound"), filePath));
                RemoveRecentFile(filePath);
                return;
            }

            if (Project is not null)
            {
                if (this.ShowQuestionWithCancel(LocalizationSource.GetString("Msg_ProjectOpenOpenDataFile"), MessageBoxImage.Warning, LocalizationSource.GetString("Msg_ProjectCurrentlyOpen")) != MessageBoxResult.Yes)
                    return;
            }

            await OpenFileGeneric(filePath, true);
        }

        private async void Command_Save(object sender, ExecutedRoutedEventArgs e)
        {
            if (CanSave)
            {
                if (!CanSafelySave)
                    this.ShowWarning(LocalizationSource.GetString("Msg_ErrorsDuringLoading"));

                var result = await SaveCodeChanges();
                if (result == SaveResult.NotSaved)
                    _ = DoSaveDialog();
                else if (result == SaveResult.Error)
                    this.ShowError(LocalizationSource.GetString("Msg_CodeEditorSaveError"));
            }
        }
        private async void DataWindow_Closing(object sender, CancelEventArgs e)
        {
            DebugSession?.Dispose();
            _debugPanel?.Close();
            _debugPanel = null;
            if (Data != null)
            {
                e.Cancel = true;

                bool save = false;

                if (Project is not null && Project.HasUnexportedAssets)
                {
                    MessageBoxResult result = this.ShowQuestionWithCancel(LocalizationSource.GetString("Msg_UnexportedAssetsQuit"), MessageBoxImage.Warning, LocalizationSource.GetString("Common_Warning"));

                    if (result != MessageBoxResult.Yes)
                    {
                        return;
                    }
                }
                else if (SettingsWindow.WarnOnClose)
                {
                    MessageBoxResult result = this.ShowQuestionWithCancel(LocalizationSource.GetString("Msg_SaveBeforeQuit"));

                    if (result == MessageBoxResult.Cancel)
                    {
                        return;
                    }

                    if (result == MessageBoxResult.Yes)
                    {
                        if (scriptDialog is null || (this.ShowQuestion(LocalizationSource.GetString("Msg_ScriptStillRunsSave")) == MessageBoxResult.Yes))
                            save = true;
                    }
                }

                if (save)
                {
                    SaveResult saveRes = await SaveCodeChanges();

                    if (saveRes == SaveResult.NotSaved)
                    {
                        _ = DoSaveDialog();
                    }
                    else if (saveRes == SaveResult.Error)
                    {
                        this.ShowError(LocalizationSource.GetString("Msg_CodeEditorSaveError"));
                        return;
                    }
                }

                CloseOtherWindows();

                IsAppClosed = true;

                // No background project auto-save while the app is shutting down.
                StopProjectAutoSaver();

                Closing -= DataWindow_Closing; // Disable "on window closed" event handler (prevent recursion)
                _ = Task.Run(() => Dispatcher.Invoke(Close));
            }

            Settings.Instance.MainWindowPlacement = null;
            if (Settings.Instance.RememberWindowPlacements)
                Settings.Instance.MainWindowPlacement = this.GetPlacement();

            Settings.Save();
        }
        private void Command_Close(object sender, ExecutedRoutedEventArgs e)
        {
            Close();
        }
        private void CloseOtherWindows() //close "standalone" windows (e.g. "ClickableTextOutput")
        {
            foreach (Window w in Application.Current.Windows)
            {
                if (w is not MainWindow && w.Owner is null) //&& is not a modal window
                    w.Close();
            }
        }

        private void Command_CloseTab(object sender, ExecutedRoutedEventArgs e)
        {
            CloseTab();
        }
        private void Command_CloseAllTabs(object sender, ExecutedRoutedEventArgs e)
        {
            if (Tabs.Count == 1 && CurrentTab.TabTitle == "Welcome!")
                return;

            ClosedTabsHistory.Clear();
            Tabs.Clear();
            CurrentTab = null;

            OpenInTab(new DescriptionView(LocalizationSource.GetString("Main_WelcomeHeading"),
                                          LocalizationSource.GetString("Main_WelcomeDescription2")));
            CurrentTab = Tabs[CurrentTabIndex];

            UpdateObjectLabel(CurrentTab.CurrentObject);
        }
        private void Command_RestoreClosedTab(object sender, ExecutedRoutedEventArgs e)
        {
            if (ClosedTabsHistory.Count > 0)
            {
                Tab lastTab = ClosedTabsHistory.Last();
                ClosedTabsHistory.RemoveAt(ClosedTabsHistory.Count - 1);

                if (CurrentTab.AutoClose)
                    CloseTab(false);

                Tabs.Insert(lastTab.TabIndex, lastTab);
                CurrentTabIndex = lastTab.TabIndex;

                for (int i = CurrentTabIndex + 1; i < Tabs.Count; i++)
                    Tabs[i].TabIndex = i;

                ScrollToTab(CurrentTabIndex);

                UpdateObjectLabel(lastTab.CurrentObject);
            }
        }
        private void Command_SwitchToNextTab(object sender, ExecutedRoutedEventArgs e)
        {
            if (CurrentTabIndex < Tabs.Count - 1)
                CurrentTabIndex++;
        }
        private void Command_SwitchToPrevTab(object sender, ExecutedRoutedEventArgs e)
        {
            if (CurrentTabIndex > 0)
                CurrentTabIndex--;
        }
        private void Command_GoBack(object sender, ExecutedRoutedEventArgs e)
        {
            GoBack();
        }
        private void Command_GoForward(object sender, ExecutedRoutedEventArgs e)
        {
            GoForward();
        }

        private void Command_SearchInCode(object sender, ExecutedRoutedEventArgs e)
        {
            string selectedCode = null;
            bool isDisassembly = false;

            var codeEditor = FindVisualChild<UndertaleCodeEditor>(DataEditor);
            if (codeEditor is not null)
            {
                isDisassembly = codeEditor.DisassemblyTab?.IsSelected ?? false;
                if (isDisassembly)
                {
                    selectedCode = codeEditor.DisassemblyEditor?.SelectedText;
                    if (string.IsNullOrEmpty(selectedCode))
                        isDisassembly = false; // Don't check "In assembly" if there is nothing selected in there.
                }
                else
                {
                    selectedCode = codeEditor.DecompiledEditor?.SelectedText;
                }
            }

            SearchInCodeWindow searchInCodeWindow = new(selectedCode, isDisassembly);
            searchInCodeWindow.Show();
        }

        // Edit-menu commands for the code editor (Go to Definition / Find References / Find Symbol).
        // They are only enabled while a code editor is the currently displayed page.

        private void Command_CodeEditorNavigation_CanExecute(object sender, CanExecuteRoutedEventArgs e)
        {
            e.CanExecute = FindVisualChild<UndertaleCodeEditor>(DataEditor) is not null;
        }

        private void Command_GoToDefinition(object sender, ExecutedRoutedEventArgs e)
        {
            FindVisualChild<UndertaleCodeEditor>(DataEditor)?.ExecuteGoToDefinitionCommand();
        }

        private void Command_FindReferences(object sender, ExecutedRoutedEventArgs e)
        {
            FindVisualChild<UndertaleCodeEditor>(DataEditor)?.ExecuteFindReferencesCommand();
        }

        private void Command_FindSymbol(object sender, ExecutedRoutedEventArgs e)
        {
            FindVisualChild<UndertaleCodeEditor>(DataEditor)?.ExecuteFindSymbolCommand();
        }

        private void Command_CodeEditorFind(object sender, ExecutedRoutedEventArgs e)
        {
            FindVisualChild<UndertaleCodeEditor>(DataEditor)?.ExecuteOpenFindCommand();
        }

        private void Command_CodeEditorReplace(object sender, ExecutedRoutedEventArgs e)
        {
            FindVisualChild<UndertaleCodeEditor>(DataEditor)?.ExecuteOpenReplaceCommand();
        }

        // Edit menu: keep the code-editor option toggles in sync with the current settings,
        // and disable them when no code editor page is shown.

        private void EditMenu_SubmenuOpened(object sender, RoutedEventArgs e)
        {
            if (WordWrapMenuItem is null)
                return;

            bool enabled = FindVisualChild<UndertaleCodeEditor>(DataEditor) is not null;
            WordWrapMenuItem.IsEnabled = enabled;
            ShowWhitespaceMenuItem.IsEnabled = enabled;
            ShowHoverInfoMenuItem.IsEnabled = enabled;
            AutoDiagnosticsMenuItem.IsEnabled = enabled;

            if (Settings.Instance is not null)
            {
                WordWrapMenuItem.IsChecked = Settings.Instance.CodeEditorWordWrap;
                ShowWhitespaceMenuItem.IsChecked = Settings.Instance.CodeEditorShowWhitespace;
                ShowHoverInfoMenuItem.IsChecked = Settings.Instance.CodeEditorShowHoverInfo;
                AutoDiagnosticsMenuItem.IsChecked = Settings.Instance.CodeEditorAutoDiagnostics;
                ArgumentCountMenuItem.IsChecked = Settings.Instance.CodeEditorCheckArgumentCount;
            }
        }

        private void CodeEditorOptionMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not MenuItem item || Settings.Instance is null)
                return;

            bool value = item.IsChecked;
            if (item == WordWrapMenuItem)
                Settings.Instance.CodeEditorWordWrap = value;
            else if (item == ShowWhitespaceMenuItem)
                Settings.Instance.CodeEditorShowWhitespace = value;
            else if (item == ShowHoverInfoMenuItem)
                Settings.Instance.CodeEditorShowHoverInfo = value;
            else if (item == AutoDiagnosticsMenuItem)
                Settings.Instance.CodeEditorAutoDiagnostics = value;
            else if (item == ArgumentCountMenuItem)
                Settings.Instance.CodeEditorCheckArgumentCount = value;
            else
                return;
            Settings.Save();

            FindVisualChild<UndertaleCodeEditor>(DataEditor)?.ApplyEditorOptionsFromSettings();
        }

        private void DisposeGameData()
        {
            ChangeTracker.Initialize(null);

            if (Data is not null)
            {
                // The comparison window holds references to this data file; close it first.
                foreach (Window window in Application.Current.Windows.OfType<Windows.DataFileCompareWindow>().ToList())
                {
                    window.Close();
                }
                // This also clears all their game object references
                CurrentTab = null;
                Tabs.Clear();
                ClosedTabsHistory.Clear();

                // Get rid of project
                UnloadProject();

                _ = Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => { }));

                Data.Dispose();
                Data = null;

                GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
            }
        }
        private async Task LoadFile(string filename, bool preventClose = false, bool onlyGeneralInfo = false)
        {
            LoaderDialog dialog = new LoaderDialog(LocalizationSource.GetString("Main_Loading"), LocalizationSource.GetString("Main_LoadingPleaseWait"));
            dialog.PreventClose = preventClose;
            _ = this.Dispatcher.BeginInvoke(() =>
            {
                CommandBox.Text = "";
            });
            dialog.Owner = this;

            DisposeGameData();
            Highlighted = new DescriptionView(LocalizationSource.GetString("Main_WelcomeHeading"), LocalizationSource.GetString("Main_DoubleClickToView"));
            OpenInTab(Highlighted);

            GameSpecificResolver.BaseDirectory = ExePath;

            Task t = Task.Run(() =>
            {
                bool hadImportantWarnings = false;
                UndertaleData data = null;
                try
                {
                    using (var stream = new FileStream(filename, FileMode.Open, FileAccess.Read))
                    {
                        data = UndertaleIO.Read(stream, (string warning, bool isImportant) =>
                        {
                            this.ShowWarning(warning, LocalizationSource.GetString("Msg_LoadingWarning"));
                            if (isImportant)
                            {
                                hadImportantWarnings = true;
                            }
                        }, message =>
                        {
                            FileMessageEvent?.Invoke(message);
                        }, onlyGeneralInfo);
                    }
                }
                catch (Exception e)
                {
#if DEBUG
                    Debug.WriteLine(e);
#endif
                    this.ShowError(string.Format(LocalizationSource.GetString("Msg_LoadErrorDetail"), e.Message), LocalizationSource.GetString("Msg_LoadError"));
                }

                if (onlyGeneralInfo)
                {
                    _ = Dispatcher.BeginInvoke(() =>
                    {
                        dialog.TryClose();
                        Data = data;
                        FilePath = filename;
                    });

                    return;
                }

                Dispatcher.Invoke(() =>
                {
                    if (data is not null)
                    {
                        if (data.UnsupportedBytecodeVersion)
                        {
                            this.ShowWarning(string.Format(LocalizationSource.GetString("Msg_UnsupportedBytecodeVersion"), data.GeneralInfo.BytecodeVersion), LocalizationSource.GetString("Msg_UnsupportedBytecodeVersionTitle"));
                            CanSave = false;
                            CanSafelySave = false;
                        }
                        else if (hadImportantWarnings)
                        {
                            this.ShowWarning(LocalizationSource.GetString("Msg_LoadingWarningsDataLoss"), LocalizationSource.GetString("Msg_LoadingProblems"));
                            CanSave = true;
                            CanSafelySave = false;
                        }
                        else
                        {
                            CanSave = true;
                            CanSafelySave = true;
                            data.ToolInfo.DecompilerSettings = SettingsWindow.DecompilerSettings;
                            data.ToolInfo.InstanceIdPrefix = () => SettingsWindow.InstanceIdPrefix;
                        }
                        if (data.IsYYC())
                        {
                            this.ShowWarning(LocalizationSource.GetString("Msg_YYCWarning"), LocalizationSource.GetString("Msg_YYCTitle"));
                        }
                        if (data.GeneralInfo is not null)
                        {
                            if (!data.GeneralInfo.IsDebuggerDisabled)
                            {
                                this.ShowWarning(LocalizationSource.GetString("Msg_GMSDebuggerWarning"), LocalizationSource.GetString("Msg_GMSDebuggerTitle"));
                            }
                        }
                        if (data.EmbeddedTextures is not null)
                        {
                            foreach (UndertaleEmbeddedTexture tex in data.EmbeddedTextures)
                            {
                                if (tex?.TextureData?.Image?.Format == GMImage.ImageFormat.Unknown)
                                {
                                    this.ShowWarning(LocalizationSource.GetString("Msg_UnsupportedTexturesWarning"), LocalizationSource.GetString("Msg_UnsupportedTexturesTitle"));
                                    break;
                                }
                            }
                        }
                        if (Path.GetDirectoryName(FilePath) != Path.GetDirectoryName(filename))
                        {
                            CloseChildFiles();
                        }

                        string qmdError = null;
                        UndertaleModLib.Qmd.QmdSidecar.TryLoad(data, filename, out qmdError);

                        Data = data;

                        UndertaleCachedImageLoader.Reset();
                        CachedTileDataLoader.Reset();
                        _bitmapSourceLookup = new();

                        Data.ToolInfo.DecompilerSettings = SettingsWindow.DecompilerSettings;
                        Data.ToolInfo.InstanceIdPrefix = () => SettingsWindow.InstanceIdPrefix;
                        FilePath = filename;
                        AddRecentFile(filename);
                        ChangeTracker.Initialize(Data);
                        if (qmdError is not null)
                            this.ShowWarning("Failed to load QMD sidecar: " + qmdError, LocalizationSource.GetString("Msg_LoadingWarning"));
                        OnPropertyChanged("Data");
                        OnPropertyChanged("FilePath");
                        OnPropertyChanged("IsGMS2");

                        BackgroundsItemsList.Header = IsGMS2 == Visibility.Visible ? LocalizationSource.GetString("Main_TileSets") : LocalizationSource.GetString("Main_BackgroundsTileSets");

                        UndertaleCodeEditor.gettext = null;
                        UndertaleCodeEditor.gettextJSON = null;
                    }

                    dialog.TryClose();
                });
            });
            dialog.ShowDialog();
            await t;

            // https://docs.microsoft.com/en-us/dotnet/api/system.runtime.gcsettings.largeobjectheapcompactionmode?view=net-6.0
            GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        }

        private async Task<bool> SaveFile(string filename, bool suppressDebug = false)
        {
            if (Data == null || Data.UnsupportedBytecodeVersion)
            {
                return false;
            }

            bool isDifferentPath = FilePath != filename;

            LoaderDialog dialog = new LoaderDialog(LocalizationSource.GetString("Main_Saving"), LocalizationSource.GetString("Main_SavingPleaseWait"));
            dialog.PreventClose = true;
            IProgress<Tuple<int, string>> progress = new Progress<Tuple<int, string>>(i => { dialog.ReportProgress(i.Item2, i.Item1); });
            IProgress<double?> setMax = new Progress<double?>(i => { dialog.Maximum = i; });
            dialog.Owner = this;
            FilePath = filename;
            OnPropertyChanged("FilePath");
            if (Path.GetDirectoryName(FilePath) != Path.GetDirectoryName(filename))
            {
                CloseChildFiles();
            }

            DebugDataDialog.DebugDataMode debugMode = DebugDataDialog.DebugDataMode.NoDebug;
            if (!suppressDebug && Data.GeneralInfo != null && !Data.GeneralInfo.IsDebuggerDisabled)
                this.ShowWarning(LocalizationSource.GetString("Msg_GMSDebuggerSaveWarning"), LocalizationSource.GetString("Msg_GMSDebuggerTitle"));

            // Pause the periodic project auto-save while the data file itself is being written (which
            // may also recompile all code sources); it is restarted on the way out.
            StopProjectAutoSaver();
            Task<bool> t = Task.Run(() =>
            {
                // Recompile code sources before doing anything, if needed
                if (Settings.Instance.RecompileAllCodeSourcesOnProjectSave)
                {
                    try
                    {
                        if (Project is not null)
                        {
                            FileMessageEvent?.Invoke(LocalizationSource.GetString("Msg_RecompilingGML"));
                            Project.RecompileAllCodeSources(Settings.Instance?.EnableQmSugar ?? true);
                            FileMessageEvent?.Invoke(LocalizationSource.GetString("Msg_SavingDataFile"));
                        }
                    }
                    catch (ProjectException e)
                    {
                        Dispatcher.Invoke(() =>
                        {
                            dialog.TryClose();
                            this.ShowError(e.Message, LocalizationSource.GetString("Msg_RecompileError"));
                        });
                        return false;
                    }
                    catch (Exception e)
                    {
                        Dispatcher.Invoke(() =>
                        {
                            dialog.TryClose();
                            this.ShowError(string.Format(LocalizationSource.GetString("Msg_RecompileErrorDetail"), e.Message), LocalizationSource.GetString("Msg_RecompileError"));
                        });
                        return false;
                    }
                }

                bool saveSucceeded = true;
                bool tempFileCreated = false;

                try
                {
                    using (var stream = new FileStream(filename + "temp", FileMode.CreateNew, FileAccess.Write))
                    {
                        tempFileCreated = true;
                        UndertaleIO.Write(stream, Data, message =>
                        {
                            FileMessageEvent?.Invoke(message);
                        });

                        // Make sure it's on disk before overwriting the final file.
                        stream.Flush(flushToDisk: true);
                    }

                    if (debugMode != DebugDataDialog.DebugDataMode.NoDebug)
                    {
                        FileMessageEvent?.Invoke(LocalizationSource.GetString("Msg_GeneratingDebuggerData"));

                        UndertaleDebugData debugData = UndertaleDebugData.CreateNew();

                        setMax.Report(Data.Code.Count);
                        int count = 0;
                        object countLock = new object();
                        string[] outputs = new string[Data.Code.Count];
                        UndertaleDebugInfo[] outputsOffsets = new UndertaleDebugInfo[Data.Code.Count];
                        GlobalDecompileContext context = new(Data);
                        Parallel.For(0, Data.Code.Count, (i) =>
                        {
                            var code = Data.Code[i];

                            if (debugMode == DebugDataDialog.DebugDataMode.Decompiled)
                            {
                                //Debug.WriteLine("Decompiling " + code.Name.Content);
                                string output;
                                try
                                {
                                    output = new Underanalyzer.Decompiler.DecompileContext(context, code, Data.ToolInfo.DecompilerSettings)
                                        .DecompileToString();
                                }
                                catch (Exception e)
                                {
                                    Debug.WriteLine(e.Message);
                                    output = "/*\nEXCEPTION!\n" + e.ToString() + "\n*/";
                                }
                                outputs[i] = output;

                                UndertaleDebugInfo debugInfo = new UndertaleDebugInfo();
                                debugInfo.Add(new UndertaleDebugInfo.DebugInfoPair() { SourceCodeOffset = 0, BytecodeOffset = 0 }); // TODO: generate this too! :D
                                outputsOffsets[i] = debugInfo;
                            }
                            else
                            {
                                StringBuilder sb = new StringBuilder();
                                UndertaleDebugInfo debugInfo = new UndertaleDebugInfo();

                                uint addr = 0;
                                foreach (var instr in code.Instructions)
                                {
                                    if (debugMode == DebugDataDialog.DebugDataMode.FullAssembler || instr.Kind == UndertaleInstruction.Opcode.Pop || instr.Kind == UndertaleInstruction.Opcode.Popz || instr.Kind == UndertaleInstruction.Opcode.B || instr.Kind == UndertaleInstruction.Opcode.Bt || instr.Kind == UndertaleInstruction.Opcode.Bf || instr.Kind == UndertaleInstruction.Opcode.Ret || instr.Kind == UndertaleInstruction.Opcode.Exit)
                                        debugInfo.Add(new UndertaleDebugInfo.DebugInfoPair() { SourceCodeOffset = (uint)sb.Length, BytecodeOffset = addr * 4 });
                                    instr.ToString(sb, code, addr);
                                    addr += instr.CalculateInstructionSize();
                                    sb.Append('\n');
                                }
                                outputs[i] = sb.ToString();
                                outputsOffsets[i] = debugInfo;
                            }

                            lock (countLock)
                            {
                                progress.Report(new Tuple<int, string>(++count, code.Name.Content));
                            }
                        });
                        setMax.Report(null);

                        for (int i = 0; i < Data.Code.Count; i++)
                        {
                            debugData.SourceCode.Add(new UndertaleScriptSource() { SourceCode = debugData.Strings.MakeString(outputs[i]) });
                            debugData.DebugInfo.Add(outputsOffsets[i]);
                            // FIXME: Probably should write something regardless.
                            if (Data.CodeLocals is not null)
                            {
                                debugData.LocalVars.Add(Data.CodeLocals[i]);
                                if (debugData.Strings.IndexOf(Data.CodeLocals[i].Name) < 0)
                                    debugData.Strings.Add(Data.CodeLocals[i].Name);
                                foreach (var local in Data.CodeLocals[i].Locals)
                                    if (debugData.Strings.IndexOf(local.Name) < 0)
                                        debugData.Strings.Add(local.Name);
                            }
                        }

                        using (UndertaleWriter writer = new UndertaleWriter(new FileStream(Path.ChangeExtension(FilePath, ".yydebug"), FileMode.Create, FileAccess.Write)))
                        {
                            debugData.FORM.Serialize(writer);
                            writer.ThrowIfUnwrittenObjects();
                            writer.Flush();
                        }
                    }
                }
                catch (Exception e)
                {
                    _ = Dispatcher.BeginInvoke(() =>
                    {
                        this.ShowError(string.Format(LocalizationSource.GetString("Msg_SaveErrorDetail"), e.Message), LocalizationSource.GetString("Msg_SaveError"));
                    });

                    saveSucceeded = false;
                }
                // Don't make any changes unless the save succeeds.
                try
                {
                    if (saveSucceeded)
                    {
                        // It saved successfully!
                        // If we're overwriting a previously existing data file, we're going to overwrite it now.
                        // Then, we're renaming it back to the proper (non-temp) file name.
                        File.Move(filename + "temp", filename, true);

                        try
                        {
                            UndertaleModLib.Qmd.QmdSidecar.Save(Data, filename, Settings.Instance?.EnableQmSugar ?? true);
                        }
                        catch (Exception qmdExc)
                        {
                            _ = Dispatcher.BeginInvoke(() =>
                            {
                                this.ShowError("Failed to save QMD sidecar.\n\n" + qmdExc.Message, LocalizationSource.GetString("Msg_SaveError"));
                            });
                        }
                    }
                    else
                    {
                        // It failed, but since we made a temp file for saving, no data was overwritten or destroyed (hopefully)
                        // We need to delete the temp file though (if it exists).
                        if (tempFileCreated)
                        {
                            if (File.Exists(filename + "temp"))
                                File.Delete(filename + "temp");
                        }
                    }
                }
                catch (Exception exc)
                {
                    _ = Dispatcher.BeginInvoke(() =>
                    {
                        this.ShowError(string.Format(LocalizationSource.GetString("Msg_SaveErrorDetail"), exc.Message), LocalizationSource.GetString("Msg_SaveError"));
                    });

                    saveSucceeded = false;
                }

                UndertaleCodeEditor.gettextJSON = null;

                if (saveSucceeded)
                {
                    _ = Dispatcher.BeginInvoke(() =>
                    {
                        ChangeTracker.ClearAll();
                    });
                }

                _ = Dispatcher.BeginInvoke(() =>
                {
                    dialog.TryClose();
                });

                return saveSucceeded;
            });
            bool succeeded;
            try
            {
                dialog.ShowDialog();
                succeeded = await t;
            }
            finally
            {
                StartProjectAutoSaver();
            }

            GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;

            return succeeded;
        }

        public string GenerateMD5(string filename)
        {
            using (MD5 md5 = MD5.Create())
            {
                using (FileStream fs = File.OpenRead(filename))
                {
                    byte[] hash = md5.ComputeHash(fs);
                    return BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant();
                }
            }
        }
        private void TreeView_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
        {
            if (e.NewValue is TreeViewItem)
            {
                string item = (e.NewValue as TreeViewItem).Name?.ToString();
                string header = (e.NewValue as TreeViewItem).Header?.ToString();

                if (item == "Tree_Data")
                {
                    Highlighted = new DescriptionView(LocalizationSource.GetString("Main_WelcomeHeading"), Data != null ? LocalizationSource.GetString("Main_DoubleClickToView2") : LocalizationSource.GetString("Main_OpenDataWinToStart"));
                    return;
                }

                if (Data == null)
                {
                    Highlighted = new DescriptionView(header, LocalizationSource.GetString("Msg_LoadDataFileFirst"));
                    return;
                }

                Highlighted = item switch
                {
                    "Tree_GeneralInfo" => new GeneralInfoEditor(Data?.GeneralInfo, Data?.Options, Data?.Language),
                    "Tree_GlobalInit" => new GlobalInitEditor(Data?.GlobalInitScripts),
                    "Tree_GameEndScripts" => new GameEndEditor(Data?.GameEndScripts),
                    "Tree_Variables" => Data.FORM.Chunks["VARI"],
                    _ => new DescriptionView(header, LocalizationSource.GetString("Main_ExpandListToEdit")),
                };
            }
            else
            {
                Highlighted = e.NewValue;
            }
        }

        private void MainTree_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            OpenInTab(Highlighted);
        }
        private void MainTree_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed && e.ChangedButton == System.Windows.Input.MouseButton.Middle)
            {
                // Gets the clicked visual element by the mouse position (relative to "MainTree").
                // This is used instead of "VisualTreeHelper.HitTest()" because that ignores the visibility of elements,
                // which led to "ghost" hits on empty space.

                // Updated: why I simply didn't use "e.OriginalSource"?
                DependencyObject obj = MainTree.InputHitTest(e.GetPosition(MainTree)) as DependencyObject;
                if (obj is not TextBlock)
                    return;

                TreeViewItem item = GetNearestParent<TreeViewItem>(obj);
                if (item is null)
                    return;

                item.IsSelected = true;

                if (item.DataContext is not UndertaleResource
                    && (item.Tag as string) != "StandaloneTab")
                    return;

                OpenInTab(Highlighted, true);
            }
        }
        private void MainTree_KeyUp(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Return)
            {
                OpenInTab(Highlighted);
            }
        }

        private void TreeView_MouseMove(object sender, MouseEventArgs e)
        {
            if (e.LeftButton == MouseButtonState.Pressed)
            {
                DragDropEffects effects = DragDropEffects.Move | DragDropEffects.Link;

                UndertaleObject draggedItem = Highlighted as UndertaleObject;
                if (draggedItem != null)
                {
                    DataObject data = new DataObject(draggedItem);
                    //data.SetText(draggedItem.ToString());
                    /*if (draggedItem is UndertaleEmbeddedTexture)
                    {
                        UndertaleEmbeddedTexture tex = draggedItem as UndertaleEmbeddedTexture;
                        MemoryStream ms = new MemoryStream(tex.TextureData.TextureBlob);
                        PngBitmapDecoder decoder = new PngBitmapDecoder(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.Default);
                        data.SetImage(decoder.Frames[0]);
                        Debug.WriteLine("PNG data attached");
                        effects |= DragDropEffects.Copy;
                    }*/

                    try
                    {
                        DragDrop.DoDragDrop(MainTree, data, effects);
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"Error on handling \"MainTree\" drag&drop:\n{ex}");
                    }
                }
            }
        }
        private void TreeView_DragOver(object sender, DragEventArgs e)
        {
            UndertaleObject sourceItem = e.Data.GetData(e.Data.GetFormats()[e.Data.GetFormats().Length - 1]) as UndertaleObject; // TODO: make this more reliable

            TreeViewItem targetTreeItem = VisualUpwardSearch<TreeViewItem>(e.OriginalSource as UIElement);
            UndertaleObject targetItem = targetTreeItem.DataContext as UndertaleObject;

            e.Effects = e.AllowedEffects.HasFlag(DragDropEffects.Move) && sourceItem != null && targetItem != null && sourceItem != targetItem && sourceItem.GetType() == targetItem.GetType() ? DragDropEffects.Move : DragDropEffects.None;
            e.Handled = true;
        }
        private void TreeView_Drop(object sender, DragEventArgs e)
        {
            UndertaleObject sourceItem = e.Data.GetData(e.Data.GetFormats()[e.Data.GetFormats().Length - 1]) as UndertaleObject;

#if DEBUG
            Debug.WriteLine("Format(s) of dropped TreeViewItem - " + String.Join(", ", e.Data.GetFormats()));
#endif

            TreeViewItem targetTreeItem = VisualUpwardSearch<TreeViewItem>(e.OriginalSource as UIElement);
            UndertaleObject targetItem = targetTreeItem.DataContext as UndertaleObject;

            e.Effects = (e.AllowedEffects.HasFlag(DragDropEffects.Move) && sourceItem != null && targetItem != null && sourceItem != targetItem &&
                         sourceItem.GetType() == targetItem.GetType() && SettingsWindow.AssetOrderSwappingEnabled)
                            ? DragDropEffects.Move : DragDropEffects.None;
            if (e.Effects == DragDropEffects.Move)
            {
                object source = GetNearestParent<TreeViewItem>(targetTreeItem).ItemsSource;
                IList list = ((source as ICollectionView)?.SourceCollection as IList) ?? (source as IList);
                int sourceIndex = list.IndexOf(sourceItem);
                int targetIndex = list.IndexOf(targetItem);
                Debug.Assert(sourceIndex >= 0 && targetIndex >= 0);
                list[sourceIndex] = targetItem;
                list[targetIndex] = sourceItem;
            }
            e.Handled = true;
        }

        public static T VisualUpwardSearch<T>(DependencyObject element) where T : class
        {
            T container = element as T;
            while (container == null && element != null)
            {
                element = VisualTreeHelper.GetParent(element);
                container = element as T;
            }
            return container;
        }
        public static T GetNearestParent<T>(DependencyObject item) where T : class
        {
            return VisualTreeUtil.GetNearestParent<T>(item);
        }
        public static IEnumerable<T> FindVisualChildren<T>(DependencyObject depObj) where T : DependencyObject
        {
            return VisualTreeUtil.FindVisualChildren<T>(depObj);
        }
        public static childItem FindVisualChild<childItem>(DependencyObject obj, string name = null) where childItem : FrameworkElement
        {
            return VisualTreeUtil.FindVisualChild<childItem>(obj, name);
        }

        private TreeViewItem GetTreeViewItemFor(UndertaleObject obj)
        {
            foreach (var child in (MainTree.Items[0] as TreeViewItem).Items)
            {
                var twi = (child as TreeViewItem).ItemContainerGenerator.ContainerFromItem(obj) as TreeViewItem;
                if (twi != null)
                    return twi;
            }
            return null;
        }

        internal void DeleteItem(UndertaleObject obj)
        {
            TreeViewItem container = GetNearestParent<TreeViewItem>(GetTreeViewItemFor(obj));
            object source = container.ItemsSource;
            IList list = ((source as ICollectionView)?.SourceCollection as IList) ?? (source as IList);
            bool isLast = list.IndexOf(obj) == list.Count - 1;
            if (this.ShowQuestion(isLast ? string.Format(LocalizationSource.GetString("Msg_DeleteItemConfirm"), obj) : string.Format(LocalizationSource.GetString("Msg_DeleteItemConfirmWithWarning"), obj), isLast ? MessageBoxImage.Question : MessageBoxImage.Warning, LocalizationSource.GetString("Msg_Confirmation") ) == MessageBoxResult.Yes)
            {
                // Remove object from list
                list.Remove(obj);

                // Mark remaining items in the list as modified (deletion affects indices)
                foreach (var item in list)
                {
                    if (item is UndertaleResource res)
                        ChangeTracker.MarkModified(res);
                }

                // If we're in a project, and this asset is marked for export, unmark it
                if (Project is not null && obj is IProjectAsset projectAsset)
                {
                    Project.UnmarkAssetForExport(projectAsset);
                }

                // Close tabs and update tree
                while (CloseTab(obj)) ;
                UpdateTree();

                // remove all tabs with deleted object occurrences from the closed tabs history
                for (int i = 0; i < ClosedTabsHistory.Count; i++)
                {
                    if (ClosedTabsHistory[i].CurrentObject == obj)
                        ClosedTabsHistory.RemoveAt(i);
                }
                // remove consecutive duplicates ( { 1, 1, 2 } -> { 1, 2 } )
                for (int i = 0; i < ClosedTabsHistory.Count - 1; i++)
                {
                    if (ClosedTabsHistory[i] == ClosedTabsHistory[i + 1])
                    {
                        ClosedTabsHistory.RemoveAt(i);
                        i--;
                    }
                }

                // remove all deleted object occurrences from all tab histories
                foreach (Tab tab in Tabs)
                {
                    for (int i = 0; i < tab.History.Count; i++)
                    {
                        if (tab.History[i] == obj)
                        {
                            if (i < tab.HistoryPosition)
                                tab.HistoryPosition--;

                            tab.History.RemoveAt(i);
                        }
                    }

                    // remove consecutive duplicates ( { 1, 1, 2 } -> { 1, 2 } )
                    for (int i = 0; i < tab.History.Count - 1; i++)
                    {
                        if (tab.History[i] == tab.History[i + 1])
                        {
                            if (i < tab.HistoryPosition)
                                tab.HistoryPosition--;

                            tab.History.RemoveAt(i);
                            i--;
                        } 
                    }
                }
            }
        }
        internal void CopyItemName(object obj)
        {
            string name = null;

            if (obj is UndertaleNamedResource namedRes)
                name = namedRes.Name?.Content;
            else if (obj is UndertaleString str && str.Content?.Length > 0)
                name = StringTitleConverter.Instance.Convert(str.Content, null, null, null) as string;

            if (name is not null)
            {
                try
                {
                    Clipboard.SetText(name);
                }
                catch (Exception ex)
                {
                    this.ShowError(string.Format(LocalizationSource.GetString("Msg_ClipboardCopyError"), ex.Message));
                }
            }
            else
                this.ShowWarning(LocalizationSource.GetString("Msg_ItemNameNull"));
        }

        private void MainTree_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Delete)
            {
                if (Highlighted is UndertaleObject obj)
                    DeleteItem(obj);
            }
        }

        private async void CommandBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
            {
                Debug.WriteLine(CommandBox.Text);
                e.Handled = true;
                CommandBox.IsEnabled = false;
                object result;
                try
                {
                    if (!scriptSetupTask.IsCompleted)
                    {
                        await scriptSetupTask;
                    }

                    ScriptPath = null;

                    result = await CSharpScript.EvaluateAsync(CommandBox.Text, scriptOptions, this, typeof(IScriptInterface));
                }
                catch (CompilationErrorException exc)
                {
                    result = exc.Message;
                    Debug.WriteLine(exc);
                }
                catch (Exception exc)
                {
                    result = exc;
                }
                if (FinishedMessageEnabled)
                {
                    _ = Dispatcher.BeginInvoke(() => CommandBox.Text = result != null ? result.ToString() : "");
                }
                else
                {
                    FinishedMessageEnabled = true;
                }

                CommandBox.IsEnabled = true;
            }
        }

        private void Command_Copy(object sender, ExecutedRoutedEventArgs e)
        {
            // TODO: ugly, but I can't get focus to work properly
            /*var command = FindVisualChild<UndertaleRoomEditor>(DataEditor)?.CommandBindings.OfType<CommandBinding>()
                .FirstOrDefault(cmd => cmd.Command == e.Command);

            if (command != null && command.Command.CanExecute(e.Parameter))
                command.Command.Execute(e.Parameter);*/
            FindVisualChild<UndertaleRoomEditor>(DataEditor)?.Command_Copy(sender, e);
        }

        private void Command_Paste(object sender, ExecutedRoutedEventArgs e)
        {
            FindVisualChild<UndertaleRoomEditor>(DataEditor)?.Command_Paste(sender, e);
        }

        private void MainTree_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            TreeViewItem treeViewItem = VisualUpwardSearch<TreeViewItem>(e.OriginalSource as DependencyObject);

            if (treeViewItem != null)
            {
                treeViewItem.Focus();
                e.Handled = true;
            }
        }

        private void MenuItem_FindUnreferencedAssets_Click(object sender, RoutedEventArgs e)
        {
            FindReferencesTypesDialog dialog = null;
            try
            {
                dialog = new(Data);
                dialog.ShowDialog();
            }
            catch (Exception ex)
            {
                this.ShowError(string.Format(LocalizationSource.GetString("Msg_ReferencesWindowError"), ex));
            }
            finally
            {
                dialog?.Close();
            }
        }
    
        private void MenuItem_OpenInNewTab_Click(object sender, RoutedEventArgs e)
        {
            OpenInTab(Highlighted, true);
        }

        private static bool IsValidAssetIdentifier(string name)
        {
            if (string.IsNullOrEmpty(name))
            {
                return false;
            }

            char firstChar = name[0];
            if (!char.IsAsciiLetter(firstChar) && firstChar != '_')
            {
                return false;
            }
            foreach (char c in name.Skip(1))
            {
                if (!char.IsAsciiLetterOrDigit(c) && c != '_')
                {
                    return false;
                }
            }

            return true;
        }

        private void MenuItem_Add_Click(object sender, RoutedEventArgs e)
        {
            object source;
            try
            {
                source = (MainTree.SelectedItem as TreeViewItem).ItemsSource;
            }
            catch (Exception ex)
            {
                ScriptError(string.Format(LocalizationSource.GetString("Msg_AddMenuItemError"), ex.ToString()));
                return;
            }
            IList list = ((source as ICollectionView)?.SourceCollection as IList) ?? (source as IList);
            Type t = list.GetType().GetGenericArguments()[0];
            Debug.Assert(typeof(UndertaleResource).IsAssignableFrom(t));
            UndertaleResource obj = Activator.CreateInstance(t) as UndertaleResource;
            if (obj is UndertaleNamedResource namedResource)
            {
                bool doMakeString = obj is not (UndertaleTexturePageItem or UndertaleEmbeddedAudio or UndertaleEmbeddedTexture);
                string notDataNewName = null;
                if (obj is UndertaleTexturePageItem)
                {
                    notDataNewName = "PageItem " + list.Count;
                }
                if (obj is UndertaleEmbeddedAudio)
                {
                    notDataNewName = "EmbeddedSound " + list.Count;
                }
                if (obj is UndertaleEmbeddedTexture)
                {
                    notDataNewName = "Texture " + list.Count;
                }

                if (doMakeString)
                {
                    string assetTypeName = obj.GetType().Name.Replace("Undertale", "").Replace("GameObject", "Object").ToLower();
                    string newName = $"{assetTypeName}{list.Count}";
                    string userNewName = ScriptInputDialog(string.Format(LocalizationSource.GetString("Msg_ChooseNewAssetName"), assetTypeName), LocalizationSource.GetString("Msg_NameOfNewAsset"), newName, LocalizationSource.GetString("Common_Cancel"), LocalizationSource.GetString("Common_Create"), false, false);
                    if (userNewName is null)
                    {
                        // Presume user canceled the action
                        return;
                    }
                    if (IsValidAssetIdentifier(userNewName))
                    {
                        newName = userNewName;
                    }
                    else
                    {
                        if (this.ShowQuestionWithCancel(string.Format(LocalizationSource.GetString("Msg_InvalidAssetName"), userNewName),
                            MessageBoxImage.Warning, LocalizationSource.GetString("Msg_InvalidName")) != MessageBoxResult.Yes)
                        {
                            return;
                        }
                    }
                    namedResource.Name = Data.Strings.MakeString(newName);
                    if (obj is UndertaleRoom roomResource)
                    {
                        if (Data.IsGameMaker2())
                        {
                            roomResource.Caption = null;
                            roomResource.Backgrounds.Clear();
                            if (Data.IsVersionAtLeast(2024, 13))
                            {
                                roomResource.Flags |= Data.IsVersionAtLeast(2024, 13) ? UndertaleRoom.RoomEntryFlags.IsGM2024_13 : UndertaleRoom.RoomEntryFlags.IsGMS2;
                                roomResource.InstanceCreationOrderIDs ??= new();
                            }
                            else
                            {
                                roomResource.Flags |= UndertaleRoom.RoomEntryFlags.IsGMS2;
                                if (Data.IsVersionAtLeast(2, 3))
                                {
                                    roomResource.Flags |= UndertaleRoom.RoomEntryFlags.IsGMS2_3;
                                }
                            }
                        }
                        else
                        {
                            roomResource.Caption = Data.Strings.MakeString("");
                        }

                        if (this.ShowQuestion(LocalizationSource.GetString("Msg_AddToRoomOrderList"), MessageBoxImage.Question, LocalizationSource.GetString("Msg_AddToRoomOrderListTitle")) == MessageBoxResult.Yes)
                        {
                            Data.GeneralInfo.RoomOrder.Add(new(roomResource));
                        }
                    }
                    else if (obj is UndertaleScript scriptResource)
                    {
                        if (Data.IsVersionAtLeast(2, 3))
                        {
                            scriptResource.Code = UndertaleCode.CreateEmptyEntry(Data, $"gml_GlobalScript_{newName}");
                            if (Data.GlobalInitScripts is IList<UndertaleGlobalInit> globalInitScripts)
                            {
                                globalInitScripts.Add(new UndertaleGlobalInit()
                                {
                                    Code = scriptResource.Code
                                });
                            }
                        }
                        else
                        {
                            scriptResource.Code = UndertaleCode.CreateEmptyEntry(Data, $"gml_Script_{newName}");
                        }

                        // If we're in a project, mark code entry for export
                        Project?.MarkAssetForExport(scriptResource.Code);
                    }
                    else if (obj is UndertaleCode codeResource)
                    {
                        if (Data.CodeLocals is not null)
                        {
                            codeResource.LocalsCount = 1;
                            UndertaleCodeLocals.CreateEmptyEntry(Data, codeResource.Name);
                        }
                        else
                        {
                            codeResource.WeirdLocalFlag = true;
                        }
                    }
                    else if (obj is UndertaleExtension extension && IsExtProductIDEligible == Visibility.Visible)
                    {
                        // Provide some reasonable defaults that won't crash upon load
                        extension.FolderName = Data.Strings.MakeString("");
                        extension.ClassName = Data.Strings.MakeString("");
                        extension.Version = Data.Strings.MakeString("1.0.0");

                        var newProductID = new byte[] { 0xBA, 0x5E, 0xBA, 0x11, 0xBA, 0xDD, 0x06, 0x60, 0xBE, 0xEF, 0xED, 0xBA, 0x0B, 0xAB, 0xBA, 0xBE };
                        Data.FORM.EXTN.productIdData.Add(newProductID);
                    }
                    else if (obj is UndertaleShader shader)
                    {
                        shader.GLSL_ES_Vertex = Data.Strings.MakeString("", true);
                        shader.GLSL_ES_Fragment = Data.Strings.MakeString("", true);
                        shader.GLSL_Vertex = Data.Strings.MakeString("", true);
                        shader.GLSL_Fragment = Data.Strings.MakeString("", true);
                        shader.HLSL9_Vertex = Data.Strings.MakeString("", true);
                        shader.HLSL9_Fragment = Data.Strings.MakeString("", true);
                    }
                }
                else
                {
                    namedResource.Name = new UndertaleString(notDataNewName); // not Data.MakeString!
                }
            }
            else if (obj is UndertaleString str)
            {
                str.Content = "string" + list.Count;
            }
            list.Add(obj);

            // If object is a project asset type, and we're in a project, mark it for export
            if (Project is not null && obj is IProjectAsset projectAsset)
            {
                Project.MarkAssetForExport(projectAsset);
            }

            UpdateTree();
            HighlightObject(obj);
            OpenInTab(obj, true);
        }

        private void RootMenuItem_SubmenuOpened(object sender, RoutedEventArgs e)
        {
            MenuItem_RunScript_SubmenuOpened(sender, e, Path.Join(ExePath, "Scripts"));
        }

        private void MenuItem_RunScript_SubmenuOpened(object sender, RoutedEventArgs e, string folderDir)
        {
            MenuItem item = sender as MenuItem;

            // DUMB Wpf behaviour. If a child submenu gets triggered, it triggers ALL parent events.
            // So this is needed to prevent triggering parent events.
            e.Handled = true;

            DirectoryInfo directory = new DirectoryInfo(folderDir);
            item.Items.Clear();
            try
            {
                // exit out early if the path does not exist.
                if (!directory.Exists)
                {
                    item.Items.Add(new MenuItem {Header = string.Format(LocalizationSource.GetString("Msg_PathNotExist"), folderDir), IsEnabled = false});

                    if (item.Name == "RootScriptItem")
                    {
                        var otherScripts1 = new MenuItem {Header = LocalizationSource.GetString("Msg_RunOtherScript")};
                        otherScripts1.Click += MenuItem_RunOtherScript_Click;
                        item.Items.Add(otherScripts1);
                    }

                    return;
                }

                // Go over each csx file
                foreach (var file in directory.EnumerateFiles("*.csx"))
                {
                    ScriptMetadata metadata = ScriptMetadata.FromFile(file.FullName);
                    string displayName = metadata.GetDisplayName(file.FullName, Settings.Instance.ScriptNameDisplay,
                                                                  LocalizationSource.Instance.CurrentCulture);
                    // Replace _ with __ because WPF uses _ for keyboard navigation
                    MenuItem subitem = new MenuItem {Header = displayName.Replace("_", "__")};
                    string description = metadata.GetLocalizedDescription(LocalizationSource.Instance.CurrentCulture);
                    if (!string.IsNullOrWhiteSpace(description))
                        subitem.ToolTip = description;
                    subitem.Click += MenuItem_RunBuiltinScript_Item_Click;
                    subitem.CommandParameter = file.FullName;
                    item.Items.Add(subitem);
                }

                foreach (var subDirectory in directory.EnumerateDirectories())
                {
                    // Don't add directories which don't have script files
                    if (!subDirectory.EnumerateFiles("*.csx").Any())
                        continue;

                    var subDirName = subDirectory.Name;
                    // In addition to the _ comment from above, we also need to add at least one item, so that WPF uses this as a submenuitem
                    MenuItemDark subItem = new() {Header = subDirName.Replace("_", "__"), Items = {new MenuItem {Header = LocalizationSource.GetString("Main_LoadingEllipsis"), IsEnabled = false}}};
                    subItem.SubmenuOpened += (o, args) => MenuItem_RunScript_SubmenuOpened(o, args, subDirectory.FullName);
                    item.Items.Add(subItem);
                }

                if (item.Items.Count == 0)
                    item.Items.Add(new MenuItem {Header = LocalizationSource.GetString("Msg_NoScriptsFound"), IsEnabled = false});
            }
            catch (Exception err)
            {
                item.Items.Add(new MenuItem {Header = err.ToString(), IsEnabled = false});
            }

            item.UpdateLayout();
            Popup popup = FindVisualChild<Popup>(item);
            var content = popup?.Child as Border;
            if (content is not null)
            {
                if (Settings.Instance.EnableDarkMode)
                    content.Background = appDarkStyle[SystemColors.MenuBrushKey] as SolidColorBrush;
                else
                    content.Background = SystemColors.MenuBrush;
            }

            // If we're at the complete root, we need to add the "Run other script" button as well
            if (item.Name != "RootScriptItem") return;

            var otherScripts = new MenuItem {Header = LocalizationSource.GetString("Msg_RunOtherScript")};
            otherScripts.Click += MenuItem_RunOtherScript_Click;
            item.Items.Add(otherScripts);
        }

        private async void MenuItem_RunBuiltinScript_Item_Click(object sender, RoutedEventArgs e)
        {
            string path = (string)(sender as MenuItem).CommandParameter;
            if (!File.Exists(path))
                path = Paths.TryJoinVerifyWithinDirectory(Program.GetExecutableDirectory(), path);

            if (File.Exists(path))
                await RunScript(path);
            else
                this.ShowError(LocalizationSource.GetString("Msg_ScriptFileNotExist"));
        }

        private async void MenuItem_RunOtherScript_Click(object sender, RoutedEventArgs e)
        {
            OpenFileDialog dlg = new OpenFileDialog();

            dlg.DefaultExt = "csx";
            dlg.Filter = LocalizationSource.GetString("Filter_ScriptFiles") + "|*.csx|" + LocalizationSource.GetString("Filter_AllFiles") + "|*";

            if (dlg.ShowDialog() == true)
            {
                await RunScript(dlg.FileName);
            }
        }

        // Apparently, one null check is not enough for `scriptDialog`
        public void UpdateProgressBar(string message, string status, double progressValue, double maxValue)
        {
            scriptDialog?.Dispatcher.Invoke(DispatcherPriority.Normal, () => {
                scriptDialog?.Update(message, status, progressValue, maxValue);
            });
        }

        public void SetProgressBar(string message, string status, double progressValue, double maxValue)
        {
            if (scriptDialog != null)
            {
                this.progressValue = (int)progressValue;
                scriptDialog.SavedStatusText = status;

                UpdateProgressBar(message, status, progressValue, maxValue);
            }
        }
        public void SetProgressBar()
        {
            if (scriptDialog != null && !scriptDialog.IsVisible)
                scriptDialog.Dispatcher.Invoke(() => {
                    scriptDialog?.Show();
                });
        }

        public void UpdateProgressValue(double progressValue)
        {
            scriptDialog?.Dispatcher.Invoke(DispatcherPriority.Normal, () => {
                scriptDialog?.ReportProgress(progressValue);
            });
        }

        public void UpdateProgressStatus(string status)
        {
            scriptDialog?.Dispatcher.Invoke(DispatcherPriority.Normal, () => {
                scriptDialog?.ReportProgress(status);
            });
        }

        public void HideProgressBar()
        {
            scriptDialog?.TryHide();
        }
        public void CloseProgressBar()
        {
            scriptDialog?.TryClose();
            scriptDialog = null;
        }

        public void AddProgress(int amount)
        {
            progressValue += amount;
        }
        public void IncrementProgress()
        {
            progressValue++;
        }
        public void AddProgressParallel(int amount) //P - Parallel (multithreaded)
        {
            Interlocked.Add(ref progressValue, amount); //thread-safe add operation (not the same as "lock ()")
        }
        public void IncrementProgressParallel()
        {
            Interlocked.Increment(ref progressValue); //thread-safe increment
        }
        public int GetProgress()
        {
            return progressValue;
        }
        public void SetProgress(int value)
        {
            progressValue = value;
        }

        public void EnableUI()
        {
            if (!this.IsEnabled)
                this.IsEnabled = true;
        }

        [Obsolete("SyncBinding() is deprecated and does not make data mutations thread-safe. Use MainThreadAction to mutate data on the main thread instead.")]
        public void SyncBinding(string resourceType, bool enable)
        {
            ScriptingUtil.WarnDeprecatedScriptAPI(nameof(SyncBinding),
                                                  "Use MainThreadAction to mutate data on the main thread instead.");

            if (resourceType.Contains(',')) // if several types are listed
            {
                string[] resTypes = resourceType.Replace(" ", "").Split(',');

                if (enable)
                {
                    foreach (string resType in resTypes)
                    {
                        if (Data[resType] is IEnumerable resListCollection)
                        {
                            BindingOperations.EnableCollectionSynchronization(resListCollection, bindingLock);

                            syncBindings.Add(resType);
                        }
                    }
                }
                else
                {
                    foreach (string resType in resTypes)
                    {
                        if (syncBindings.Contains(resType))
                        {
                            if (Data[resType] is IEnumerable resListCollection)
                            {
                                BindingOperations.DisableCollectionSynchronization(resListCollection);
                            }

                            syncBindings.Remove(resType);
                        }
                    }
                }
            }
            else
            {
                if (enable)
                {
                    if (Data[resourceType] is IEnumerable resListCollection)
                    {
                        BindingOperations.EnableCollectionSynchronization(resListCollection, bindingLock);

                        syncBindings.Add(resourceType);
                    }
                }
                else if (syncBindings.Contains(resourceType))
                {
                    if (Data[resourceType] is IEnumerable resListCollection)
                    {
                        BindingOperations.DisableCollectionSynchronization(resListCollection);
                    }

                    syncBindings.Remove(resourceType);
                }
            }
        }

        [Obsolete("DisableAllSyncBindings() is deprecated. Use MainThreadAction to mutate data on the main thread instead.")]
        public void DisableAllSyncBindings() // disable all sync. bindings
        {
            ScriptingUtil.WarnDeprecatedScriptAPI(nameof(DisableAllSyncBindings),
                                                  "Use MainThreadAction to mutate data on the main thread instead.");

            if (syncBindings.Count <= 0) return;

            foreach (string resType in syncBindings)
            {
                if (Data[resType] is IEnumerable resListCollection)
                {
                    BindingOperations.DisableCollectionSynchronization(resListCollection);
                }
            }

            syncBindings.Clear();
        }

        private void ProgressUpdater()
        {
            Stopwatch sw = new();
            Stopwatch swTimeout = null;
            int prevValue = 0;

            while (true)
            {
                sw.Restart();

                if (cToken.IsCancellationRequested)
                {
                    if (prevValue >= progressValue) // if reached maximum
                    {
                        sw.Stop();
                        swTimeout?.Stop();
                        return;
                    }
                    else
                    {
                        if (swTimeout is null)
                            swTimeout = Stopwatch.StartNew();          // begin measuring
                        else if (swTimeout.ElapsedMilliseconds >= 500) // timeout - 0.5 seconds
                        {
                            sw.Stop();
                            swTimeout.Stop();
                            return;
                        }
                    }
                }

                UpdateProgressValue(progressValue);

                prevValue = progressValue;

                Thread.Sleep((int)Math.Max(0, 33 - sw.ElapsedMilliseconds)); // ~30 times per second
            }
        }
        public void StartProgressBarUpdater()
        {
            if (cts is not null)
                ScriptWarning(LocalizationSource.GetString("Msg_ProgressBarUpdaterRunning"));

            cts = new CancellationTokenSource();
            cToken = cts.Token;

            updater = Task.Run(ProgressUpdater);
        }
        public async Task StopProgressBarUpdater() //async because "Wait()" blocks UI thread
        {
            if (cts is null) return;

            cts.Cancel();

            if (await Task.Run(() => !updater.Wait(2000))) //if ProgressUpdater isn't responding
                ScriptError(LocalizationSource.GetString("Msg_StopProgressBarFailed"),
                            LocalizationSource.GetString("Msg_ScriptError"), false);
            else
            {
                cts.Dispose();
                cts = null;
            }

            if (!updater.IsCompleted)
                ScriptError(LocalizationSource.GetString("Msg_StopProgressBarFailed"),
                            LocalizationSource.GetString("Msg_ScriptError"), false);
            else
                updater.Dispose();
        }

        public void OpenCodeEntry(string name, UndertaleCodeEditor.CodeEditorTab editorTab, bool inNewTab = false)
        {
            OpenCodeEntry(name, -1, editorTab, inNewTab);
        }

        public void OpenCodeEntry(int codeIndex, UndertaleCodeEditor.CodeEditorTab editorTab, bool inNewTab = false)
        {
            if (Data?.Code is null || codeIndex < 0 || codeIndex >= Data.Code.Count)
            {
                this.ShowError(string.Format(LocalizationSource.GetString("Msg_CantFindCodeEntry"), codeIndex));
                return;
            }

            UndertaleCode code = Data.Code[codeIndex];
            if (string.IsNullOrEmpty(code?.Name?.Content))
            {
                this.ShowError(string.Format(LocalizationSource.GetString("Msg_CantFindCodeEntry"), codeIndex));
                return;
            }

            OpenCodeEntry(code.Name.Content, editorTab, inNewTab);
        }
        public void OpenCodeEntry(string name, int lineNum, UndertaleCodeEditor.CodeEditorTab editorTab, bool inNewTab = false)
        {
            UndertaleCode code = Data.Code.ByName(name);

            if (code is not null)
            {
                Focus();

                if (Selected == code)
                {
                    var codeEditor = FindVisualChild<UndertaleCodeEditor>(DataEditor);
                    if (codeEditor is null)
                    {
                        Debug.WriteLine("Cannot select the code editor mode tab - the instance is not found.");
                    }
                    else
                    {
                        if (editorTab == UndertaleCodeEditor.CodeEditorTab.Decompiled
                            && !codeEditor.DecompiledTab.IsSelected)
                        {
                            codeEditor.CodeModeTabs.SelectedItem = codeEditor.DecompiledTab;
                        }
                        else if (editorTab == UndertaleCodeEditor.CodeEditorTab.Disassembly
                            && !codeEditor.DisassemblyTab.IsSelected)
                        {
                            codeEditor.CodeModeTabs.SelectedItem = codeEditor.DisassemblyTab;
                        }

                        var editor = editorTab == UndertaleCodeEditor.CodeEditorTab.Decompiled
                                     ? codeEditor.DecompiledEditor : codeEditor.DisassemblyEditor;
                        CurrentTab?.SaveTabContentState();
                        UndertaleCodeEditor.ChangeLineNumber(lineNum, editor);
                    }
                }
                else
                {
                    if (CurrentTab?.CurrentObject is UndertaleCode)
                        CurrentTab.SaveTabContentState();

                    UndertaleCodeEditor.EditorTab = editorTab;
                    UndertaleCodeEditor.ChangeLineNumber(lineNum, editorTab);
                }

                HighlightObject(code);
                ChangeSelection(code, inNewTab);
            }
            else
            {
                this.ShowError(string.Format(LocalizationSource.GetString("Msg_CantFindCodeEntry"), name));
            }
        }

        public void InitializeProgressDialog(string title, string msg)
        {
            scriptDialog ??= new LoaderDialog(title, msg)
            {
                Owner = this,
                PreventClose = true
            };
        }

        public async Task RunScript(string path)
        {
            ScriptExecutionSuccess = true;
            ScriptErrorMessage = "";
            ScriptErrorType = "";

            InitializeScriptDialog();
            this.IsEnabled = false;   // Prevent interaction while the script is running.

            await RunScriptNow(path); // Runs the script now.

            CloseProgressBar();       // Closes the progress bar entirely.
            this.IsEnabled = true;    // Allow interaction again.
        }

        private async Task RunScriptNow(string path)
        {
            string scriptText = $"#line 1 \"{path}\"\n" + File.ReadAllText(path, Encoding.UTF8);

            _ = Dispatcher.BeginInvoke(() => CommandBox.Text = string.Format(LocalizationSource.GetString("Main_RunningScript"), Path.GetFileName(path)) + " ...");
            try
            {
                if (!scriptSetupTask.IsCompleted)
                {
                    await scriptSetupTask;
                }

                ScriptPath = path;

                object result = await CSharpScript.EvaluateAsync(scriptText, scriptOptions.WithFilePath(path).WithFileEncoding(Encoding.UTF8), this, typeof(IScriptInterface));

                if (FinishedMessageEnabled)
                {
                    _ = Dispatcher.BeginInvoke(() => CommandBox.Text = result != null ? result.ToString() : string.Format(LocalizationSource.GetString("Main_ScriptFinished"), Path.GetFileName(path)));
                }
                else
                {
                    FinishedMessageEnabled = true;
                }
            }
            catch (CompilationErrorException exc)
            {
                Console.WriteLine(exc.ToString());
                _ = Dispatcher.BeginInvoke(() => CommandBox.Text = exc.Message);
                this.ShowError(exc.Message, LocalizationSource.GetString("Msg_ScriptCompileError"));
                ScriptExecutionSuccess = false;
                ScriptErrorMessage = exc.Message;
                ScriptErrorType = "CompilationErrorException";
            }
            catch (Exception exc)
            {
                await StopProgressBarUpdater();

                Console.WriteLine(exc.ToString());
                _ = Dispatcher.BeginInvoke(() => CommandBox.Text = exc.Message);
                this.ShowError(ScriptingUtil.PrettifyException(in exc), LocalizationSource.GetString("Msg_ScriptError"));
                ScriptExecutionSuccess = false;
                ScriptErrorMessage = exc.Message;
                ScriptErrorType = "Exception";
            }

            scriptText = null;
        }

        public string GetDecompiledText(string codeName, GlobalDecompileContext context = null, IDecompileSettings settings = null)
        {
            return GetDecompiledText(Data.Code.ByName(codeName), context, settings);
        }
        public string GetDecompiledText(UndertaleCode code, GlobalDecompileContext context = null, IDecompileSettings settings = null)
        {
            if (code.ParentEntry is not null)
                return $"// This code entry is a reference to an anonymous function within \"{code.ParentEntry.Name.Content}\", decompile that instead.";

            GlobalDecompileContext globalDecompileContext = context is null ? new(Data) : context;
            try
            {
                return code != null
                    ? new Underanalyzer.Decompiler.DecompileContext(globalDecompileContext, code, settings ?? Data.ToolInfo.DecompilerSettings).DecompileToString()
                    : "";
            }
            catch (Exception e)
            {
                return "/*\nDECOMPILER FAILED!\n\n" + e.ToString() + "\n*/";
            }
        }

        public string GetDisassemblyText(UndertaleCode code)
        {
            if (code.ParentEntry is not null)
                return $"; This code entry is a reference to an anonymous function within \"{code.ParentEntry.Name.Content}\", disassemble that instead.";

            try
            {
                return code != null ? code.Disassemble(Data.Variables, Data.CodeLocals?.For(code)) : "";
            }
            catch (Exception e)
            {
                return "/*\nDISASSEMBLY FAILED!\n\n" + e.ToString() + "\n*/"; // Please don't
            }
        }
        public string GetDisassemblyText(string codeName)
        {
            return GetDisassemblyText(Data.Code.ByName(codeName));
        }

        public string PromptLoadFile(string defaultExt, string filter)
        {
            OpenFileDialog dlg = new()
            {
                DefaultExt = defaultExt ?? "win",
                Filter = filter ?? DataFileFilter
            };
            return dlg.ShowDialog() == true ? dlg.FileName : null;
        }

        public string PromptSaveFile(string defaultExt, string filter)
        {
            SaveFileDialog dlg = new SaveFileDialog();
            dlg.DefaultExt = defaultExt ?? "win";
            dlg.Filter = filter ?? DataFileFilter;
            return dlg.ShowDialog() == true ? dlg.FileName : null;
        }

        public string PromptChooseDirectory()
        {
            VistaFolderBrowserDialog folderBrowser = new();
            // vista dialog doesn't suffix the folder name with "/", so we're fixing it here.
            return folderBrowser.ShowDialog() == true ? folderBrowser.SelectedPath + "/" : null;
        }

        public void PlayInformationSound()
        {
            if (Environment.OSVersion.Platform == PlatformID.Win32NT)
                System.Media.SystemSounds.Asterisk.Play();
        }

        public void ScriptMessage(string message)
        {
            this.ShowMessage(message, LocalizationSource.GetString("Msg_ScriptMessage"));
        }
        public bool ScriptQuestion(string message)
        {
            PlayInformationSound();
            return this.ShowQuestion(message, MessageBoxImage.Question, LocalizationSource.GetString("Msg_ScriptQuestion")) == MessageBoxResult.Yes;
        }
        public void ScriptWarning(string message)
        {
            this.ShowWarning(message, LocalizationSource.GetString("Msg_ScriptWarning"));
        }
        public void ScriptError(string error, string title = null, bool SetConsoleText = true)
        {
            this.ShowError(error, title ?? LocalizationSource.GetString("Common_Error"));
            if (SetConsoleText)
            {
                SetUMTConsoleText(error);
                SetFinishedMessage(false);
            }
        }

        public void SetUMTConsoleText(string message)
        {
            _ = this.Dispatcher.BeginInvoke(() =>
            {
                CommandBox.Text = message;
            });
        }
        public void SetFinishedMessage(bool isFinishedMessageEnabled)
        {
            _ = this.Dispatcher.BeginInvoke(() =>
            {
                FinishedMessageEnabled = isFinishedMessageEnabled;
            });
        }

        public string SimpleTextInput(string titleText, string labelText, string defaultInputBoxText, bool isMultiline, bool showDialog = true)
        {
            TextInput input = new TextInput(labelText, titleText, defaultInputBoxText, isMultiline);

            System.Windows.Forms.DialogResult result = System.Windows.Forms.DialogResult.None;
            if (showDialog)
            {
                result = input.ShowDialog();
                input.Dispose();

                if (result == System.Windows.Forms.DialogResult.OK)
                    return input.ReturnString.Replace('\v', '\n'); //values preserved after close; Shift+Enter -> '\v'
                else
                    return null;
            }
            else //if we don't need to wait for result
            {
                input.Show();
                return null;
                //no need to call input.Dispose(), because if form wasn't shown modally, Form.Close() (or closing it with "X") also calls Dispose()
            }
        }

        public void SimpleTextOutput(string titleText, string labelText, string message, bool isMultiline)
        {
            TextInput textOutput = new TextInput(labelText, titleText, message, isMultiline, true); //read-only mode
            textOutput.Show();
        }
        public async Task ClickableSearchOutput(string title, string query, int resultsCount, IOrderedEnumerable<KeyValuePair<string, List<(int lineNum, string codeLine)>>> resultsDict, bool showInDecompiledView, IOrderedEnumerable<string> failedList = null)
        {
            await Task.Delay(150); //wait until progress bar status is displayed

            ClickableTextOutput textOutput = new(title, query, resultsCount, resultsDict, showInDecompiledView, failedList);

            await textOutput.Dispatcher.InvokeAsync(textOutput.GenerateResults);
            _ = Task.Factory.StartNew(textOutput.FillingNotifier, TaskCreationOptions.LongRunning); //"LongRunning" = prefer creating a new thread

            textOutput.Show();

            PlayInformationSound();
        }
        public async Task ClickableSearchOutput(string title, string query, int resultsCount, IDictionary<string, List<(int lineNum, string codeLine)>> resultsDict, bool showInDecompiledView, IEnumerable<string> failedList = null)
        {
            await Task.Delay(150);

            ClickableTextOutput textOutput = new(title, query, resultsCount, resultsDict, showInDecompiledView, failedList);

            await textOutput.Dispatcher.InvokeAsync(textOutput.GenerateResults);
            _ = Task.Factory.StartNew(textOutput.FillingNotifier, TaskCreationOptions.LongRunning);

            textOutput.Show();

            PlayInformationSound();
        }

        public void ScriptOpenURL(string url)
        {
            OpenBrowser(url);
        }

        public string ScriptInputDialog(string title, string label, string defaultInput, string cancelText, string submitText, bool isMultiline, bool preventClose)
        {
            TextInputDialog dlg = new(title, label, defaultInput, cancelText, submitText, isMultiline, preventClose);
            dlg.Owner = this;

            bool? dlgResult = dlg.ShowDialog();
            if (!dlgResult.HasValue || dlgResult == false)
            {
                // returns null (not an empty!!!) string if the dialog has been closed, or an error has occurred.
                return null;
            }

            // otherwise just return the input (it may be empty aka .Length == 0).
            return dlg.InputText;
        }

        private void MenuItem_Contributors_Click(object sender, RoutedEventArgs e)
        {
            new ContributorsWindow { Owner = this }.ShowDialog();
        }

        private void MenuItem_GitHub_Click(object sender, RoutedEventArgs e)
        {
            OpenBrowser("https://github.com/genouka/UndertaleModTool");
        }

        private async void MenuItem_CheckForUpdates_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                UpdateCheckResult check;
                using (HttpClient client = UpdateChecker.CreateHttpClient())
                {
                    check = await UpdateChecker.CheckAsync(client, UpdateChecker.IsSingleFile, forcePackage: false,
                        localBuildTime: File.GetLastWriteTime(Environment.ProcessPath));
                }

                if (ReportUpdateCheckFailure(check, null))
                    return;

                if (check.Status != UpdateCheckStatus.UpdateAvailable || check.Package is null)
                {
                    this.ShowMessage(LocalizationSource.GetString("Msg_UpToDate"));
                    return;
                }

                // MirrorChyan cannot serve a package without a CDK, so explain why GitHub is used instead.
                if (check.CdkRequired
                    && this.ShowQuestion(LocalizationSource.GetString("Msg_MirrorChyanCdkRequired")) != MessageBoxResult.Yes)
                {
                    return;
                }

                if (ConfirmUpdate(check.Package, isNewer: true))
                    UpdateApp(null, skipUpdatePrompt: true);
            }
            catch (Exception ex)
            {
                this.ShowError(string.Format(LocalizationSource.GetString("Msg_FailedToFetchBuild"), ex.Message));
            }
        }

        private void MenuItem_About_Click(object sender, RoutedEventArgs e)
        {
            this.ShowMessage(LocalizationSource.GetString("Common_UndertaleModTool") + " by krzys_h and the Underminers team\nBy GenOuka\nVersion " + Version, LocalizationSource.GetString("Main_About"));
        }

        /// From https://github.com/AvaloniaUI/Avalonia/blob/master/src/Avalonia.Dialogs/AboutAvaloniaDialog.xaml.cs
        public static void OpenBrowser(string url)
        {
            try
            {
                if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
                {
                    using (var process = Process.Start(
                        new ProcessStartInfo
                        {
                            FileName = "/bin/sh",
                            Arguments = $"-c \"{$"xdg-open {url}".Replace("\"", "\\\"")}\"",
                            RedirectStandardOutput = true,
                            UseShellExecute = false,
                            CreateNoWindow = true,
                            WindowStyle = ProcessWindowStyle.Hidden
                        }
                    )) { }
                }
                else
                {
                    using (var process = Process.Start(new ProcessStartInfo
                    {
                        FileName = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? url : "open",
                        Arguments = RuntimeInformation.IsOSPlatform(OSPlatform.OSX) ? $"{url}" : "",
                        CreateNoWindow = true,
                        UseShellExecute = RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
                    })) { }
                }
            }
            catch (Exception e)
            {
                Application.Current.MainWindow.ShowError(string.Format(LocalizationSource.GetString("Msg_FailedToOpenBrowser"), e));
            }
        }

        public static void OpenFolder(string folder)
        {
            if (!folder.EndsWith(Path.DirectorySeparatorChar))
                folder += Path.DirectorySeparatorChar;

            try
            {
                Process.Start(new ProcessStartInfo()
                {
                    FileName = folder,
                    UseShellExecute = true,
                    Verb = "Open"
                });
            }
            catch (Exception e)
            {
                Application.Current.MainWindow.ShowError(string.Format(LocalizationSource.GetString("Msg_FailedToOpenFolder"), e));
            }
        }


        /// <summary>
        /// Resolves the update package selected by the update settings, downloads and prepares it for
        /// the updater, then restarts the application through the updater.
        /// </summary>
        /// <param name="window">Settings window whose update button is disabled while running.</param>
        /// <param name="skipUpdatePrompt">
        /// Whether the user already confirmed the update (used by the automatic check), so no
        /// confirmation prompts are shown again.
        /// </param>
        public async void UpdateApp(SettingsWindow window = null, bool skipUpdatePrompt = false)
        {
            window ??= new SettingsWindow
            {
                Owner = this,
                ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -20000,
                Top = -20000
            };

            window.UpdateButtonEnabled = false;

            double bytesToMB = 1024 * 1024;

            if (!Environment.Is64BitOperatingSystem)
            {
                this.ShowWarning(LocalizationSource.GetString("Msg_32BitOSWarning"));
                window.UpdateButtonEnabled = true;
                return;
            }

            string sysDriveLetter = Path.GetTempPath()[0].ToString();
            if ((new DriveInfo(sysDriveLetter).AvailableFreeSpace / bytesToMB) < 500)
            {
                this.ShowError(string.Format(LocalizationSource.GetString("Msg_NotEnoughSpace"), sysDriveLetter));
                window.UpdateButtonEnabled = true;
                return;
            }

            bool isSingleFile = string.IsNullOrEmpty(Assembly.GetEntryAssembly()?.Location);

            UpdateCheckResult check;
            using (HttpClient client = UpdateChecker.CreateHttpClient())
            {
                check = await UpdateChecker.CheckAsync(client, isSingleFile, forcePackage: true,
                    localBuildTime: File.GetLastWriteTime(Environment.ProcessPath));
            }

            if (ReportUpdateCheckFailure(check, window))
                return;

            UpdatePackage package = check.Package;
            if (package is null)
            {
                if (check.Status == UpdateCheckStatus.UpToDate)
                    this.ShowMessage(LocalizationSource.GetString("Msg_UpToDate"));

                window.UpdateButtonEnabled = true;
                return;
            }

            bool isNewer = check.Status == UpdateCheckStatus.UpdateAvailable;

            // MirrorChyan cannot serve a package without a CDK, so explain why GitHub is used instead.
            if (check.CdkRequired
                && this.ShowQuestion(LocalizationSource.GetString("Msg_MirrorChyanCdkRequired")) != MessageBoxResult.Yes)
            {
                window.UpdateButtonEnabled = true;
                return;
            }

            if (!skipUpdatePrompt && !ConfirmUpdate(package, isNewer))
            {
                window.UpdateButtonEnabled = true;
                return;
            }

            if (Environment.Is64BitOperatingSystem && !Environment.Is64BitProcess)
            {
                if (this.ShowQuestion(LocalizationSource.GetString("Msg_32BitProcessOn64BitOS")) != MessageBoxResult.Yes)
                {
                    window.UpdateButtonEnabled = true;
                    return;
                }
            }

            string tempFolder = Path.Join(Path.GetTempPath(), "UndertaleModTool");
            Directory.CreateDirectory(tempFolder); // We're about to download, so make sure the download dir actually exists

            string downloadOutput = Path.Join(tempFolder, "Update.zip.zip");

            // It's time to download; let's use a cool progress bar
            scriptDialog = new(LocalizationSource.GetString("Main_Downloading"), LocalizationSource.GetString("Main_DownloadingNewVersion"))
            {
                PreventClose = true,
                Owner = this,
                StatusText = LocalizationSource.GetString("Msg_DownloadedMB") + " 0.00"
            };
            SetProgressBar();

            try
            {
                await DownloadUpdatePackageAsync(package, downloadOutput, bytesToMB);
            }
            catch (Exception e)
            {
                HideProgressBar();
                this.ShowError(string.Format(LocalizationSource.GetString("Msg_FailedToDownload"), GetInnermostMessage(e)));
                window.UpdateButtonEnabled = true;
                return;
            }

            // Download complete, hide progress bar
            HideProgressBar();

            string updaterFolderTemp = Path.Join(tempFolder, "Updater");
            try
            {
                PrepareUpdateZip(downloadOutput, tempFolder);

                string updaterFolder = Path.Join(ExePath, "Updater");
                if (!File.Exists(Path.Join(updaterFolder, "UndertaleModToolUpdater.exe")))
                {
                    this.ShowError(string.Format(LocalizationSource.GetString("Msg_UpdaterNotFound"), updaterFolder));
                    window.UpdateButtonEnabled = true;
                    return;
                }

                try
                {
                    if (Directory.Exists(updaterFolderTemp))
                        Directory.Delete(updaterFolderTemp, true);

                    Directory.CreateDirectory(updaterFolderTemp);
                    foreach (string file in Directory.GetFiles(updaterFolder))
                    {
                        File.Copy(file, Path.Join(updaterFolderTemp, Path.GetFileName(file)));
                    }
                }
                catch (Exception ex)
                {
                    this.ShowError(string.Format(LocalizationSource.GetString("Msg_CantCopyUpdater"), ex));
                    window.UpdateButtonEnabled = true;
                    return;
                }
                File.WriteAllText(Path.Join(updaterFolderTemp, "actualAppFolder"), ExePath);
            }
            catch (Exception e)
            {
                this.ShowError(string.Format(LocalizationSource.GetString("Msg_FailedToDownload"), GetInnermostMessage(e)));
                window.UpdateButtonEnabled = true;
                return;
            }

            // Remember the installed stable release so later checks compare against it.
            if (package.Channel == UpdateChannel.Stable)
            {
                Settings.Instance.LastStableVersion = package.VersionLabel;
                Settings.Save();
            }

            this.ShowMessage(LocalizationSource.GetString("Msg_WillCloseToUpdate"));

            // Invoke updater
            Process.Start(new ProcessStartInfo(Path.Join(updaterFolderTemp, "UndertaleModToolUpdater.exe"))
            {
                WorkingDirectory = updaterFolderTemp
            });

            CloseOtherWindows();

            Closing -= DataWindow_Closing; // disable "on window closed" event handler
            Close();
        }

        /// <summary>
        /// Shows the error of a failed update check. Returns whether the check failed.
        /// </summary>
        private bool ReportUpdateCheckFailure(UpdateCheckResult result, SettingsWindow window = null)
        {
            bool nightly = (Settings.Instance?.UpdateChannel ?? UpdateChannel.Nightly) == UpdateChannel.Nightly;

            string message;
            switch (result.Status)
            {
                case UpdateCheckStatus.NotFound:
                    message = nightly
                        ? string.Format(LocalizationSource.GetString("Msg_FailedToFindBuild"), UpdateChecker.WorkflowName)
                        : LocalizationSource.GetString("Msg_UpdateNoAsset");
                    break;
                case UpdateCheckStatus.NoAsset:
                    message = nightly
                        ? LocalizationSource.GetString("Msg_FailedToFindArtifact")
                        : LocalizationSource.GetString("Msg_UpdateNoAsset");
                    break;
                case UpdateCheckStatus.Failed:
                    message = result.IsMirrorChyanError
                        ? result.ErrorMessage
                        : string.Format(LocalizationSource.GetString("Msg_FailedToFetchBuild"),
                            result.ErrorMessage ?? LocalizationSource.GetString("Msg_CheckInternetConnection"));
                    break;
                default:
                    return false;
            }

            this.ShowError(message);
            if (window is not null)
                window.UpdateButtonEnabled = true;
            return true;
        }

        /// <summary>
        /// Downloads the package, trying every URL in order until one succeeds.
        /// </summary>
        private async Task DownloadUpdatePackageAsync(UpdatePackage package, string outputPath, double bytesToMB)
        {
            Exception lastError = null;

            foreach (string url in package.DownloadUrls)
            {
                if (string.IsNullOrWhiteSpace(url))
                    continue;

                try
                {
                    await DownloadFileAsync(url, outputPath, bytesToMB);
                    return;
                }
                catch (Exception e)
                {
                    lastError = e;
                    try
                    {
                        if (File.Exists(outputPath))
                            File.Delete(outputPath);
                    }
                    catch
                    {
                        // Ignore: the next attempt overwrites the file anyway.
                    }
                }
            }

            throw lastError ?? new InvalidOperationException(LocalizationSource.GetString("Msg_CheckInternetConnection"));
        }

        private async Task DownloadFileAsync(string url, string outputPath, double bytesToMB)
        {
            using HttpClient client = new() { Timeout = TimeSpan.FromMinutes(5) };

            // Read HTTP response
            using HttpResponseMessage response = await client.GetAsync(new Uri(url), HttpCompletionOption.ResponseHeadersRead);

            // Read header
            response.EnsureSuccessStatusCode();
            long totalBytes = response.Content.Headers.ContentLength ?? throw new Exception("Missing content length");

            // Start reading content
            using Stream contentStream = await response.Content.ReadAsStreamAsync();
            const int downloadBufferSize = 8192;
            byte[] downloadBuffer = new byte[downloadBufferSize];

            // Download content and save to file
            using FileStream fs = new(outputPath, FileMode.Create, FileAccess.Write, FileShare.None, downloadBufferSize, true);
            int bytesRead = await contentStream.ReadAsync(downloadBuffer);
            long totalBytesDownloaded = 0;
            long bytesToUpdateProgress = totalBytes / 500;
            long bytesToProgressCounter = 0;
            while (bytesRead > 0)
            {
                // Write current data to file
                await fs.WriteAsync(downloadBuffer.AsMemory(0, bytesRead));

                // Update progress
                totalBytesDownloaded += bytesRead;
                bytesToProgressCounter += bytesRead;
                if (bytesToUpdateProgress > 0 && bytesToProgressCounter >= bytesToUpdateProgress)
                {
                    bytesToProgressCounter -= bytesToUpdateProgress;
                    UpdateProgressStatus(LocalizationSource.GetString("Msg_DownloadedMB") + " " + (totalBytesDownloaded / bytesToMB).ToString("F2", CultureInfo.InvariantCulture));
                }

                // Read next bytes
                bytesRead = await contentStream.ReadAsync(downloadBuffer);
            }
        }

        /// <summary>
        /// Turns the downloaded archive into <c>Update.zip</c> in the temporary folder. Nightly
        /// artifacts are a zip which wraps a single inner zip, while stable release archives already
        /// contain the application files.
        /// </summary>
        private void PrepareUpdateZip(string downloadedFile, string tempFolder)
        {
            if (!IsZipArchive(downloadedFile))
                throw new InvalidDataException("The downloaded file is not a ZIP archive.");

            string updateZip = Path.Join(tempFolder, "Update.zip");
            string innerZipName = FindSingleInnerZip(downloadedFile);

            if (innerZipName is null)
            {
                File.Move(downloadedFile, updateZip, true);
                return;
            }

            // Unzip double-zipped update
            ZipFile.ExtractToDirectory(downloadedFile, tempFolder, true);
            File.Move(Path.Join(tempFolder, innerZipName), updateZip, true);
            File.Delete(downloadedFile);
        }

        /// <summary>
        /// Returns the name of the single top-level zip entry of an archive, or null when the archive
        /// does not wrap exactly one inner zip.
        /// </summary>
        private static string FindSingleInnerZip(string archivePath)
        {
            using ZipArchive archive = ZipFile.OpenRead(archivePath);

            string found = null;
            foreach (ZipArchiveEntry entry in archive.Entries)
            {
                string name = entry.FullName;
                if (!name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
                    || name.Contains('/') || name.Contains('\\'))
                {
                    continue;
                }

                if (found is not null)
                    return null; // More than one inner archive: the download itself is the package.

                found = name;
            }

            return found;
        }

        private static bool IsZipArchive(string path)
        {
            try
            {
                using FileStream stream = File.OpenRead(path);
                Span<byte> signature = stackalloc byte[4];
                if (stream.Read(signature) < signature.Length)
                    return false;

                // "PK\x03\x04" for a zip with entries, "PK\x05\x06" for an empty one.
                return signature[0] == (byte)'P' && signature[1] == (byte)'K'
                    && signature[2] == 3 && (signature[3] == 4 || signature[3] == 6);
            }
            catch
            {
                return false;
            }
        }

        private static string GetInnermostMessage(Exception e)
        {
            if (e.InnerException?.InnerException is Exception innermost)
                return innermost.Message;
            if (e.InnerException is Exception inner)
                return inner.Message;
            return e.Message;
        }

        /// <summary>
        /// Automatically checks for new updates on startup (if enabled in settings),
        /// and prompts the user to update when one is available.
        /// </summary>
        public async Task CheckForUpdatesAutomatically()
        {
            if (!Settings.Instance.CheckForUpdates)
                return;

            try
            {
                bool isSingleFile = string.IsNullOrEmpty(Assembly.GetEntryAssembly()?.Location);

                UpdateCheckResult check;
                using (HttpClient client = UpdateChecker.CreateHttpClient())
                {
                    check = await UpdateChecker.CheckAsync(client, isSingleFile, forcePackage: false,
                        localBuildTime: File.GetLastWriteTime(Environment.ProcessPath));
                }

                if (check.Status != UpdateCheckStatus.UpdateAvailable || check.Package is null)
                    return;

                if (ConfirmUpdate(check.Package, isNewer: true))
                    UpdateApp(null, skipUpdatePrompt: true);
            }
            catch
            {
                // Silently ignore any errors - this is just a convenience check
            }
        }

        /// <summary>Shows the update dialog and returns whether the user chose to update.</summary>
        private bool ConfirmUpdate(UpdatePackage package, bool isNewer)
        {
            string currentVersion = package.Channel == UpdateChannel.Stable
                ? UpdateChecker.GetLocalVersion()
                : Version;

            UpdateWindow dialog = new(package, currentVersion, isNewer) { Owner = this };
            return dialog.ShowDialog() == true;
        }

        private async void Command_Run(object sender, ExecutedRoutedEventArgs e)
        {
            if (Data is null || FilePath is null)
            {
                ScriptError(LocalizationSource.GetString("Msg_NothingToRun"));
                return;
            }

            // Get expected game EXE name
            string gameExeName = Data?.GeneralInfo?.FileName?.Content;
            if (gameExeName is null)
            {
                ScriptError(LocalizationSource.GetString("Msg_NullGameExe"));
                return;
            }

            // Change behavior depending on whether a project is loaded currently
            string saveDataFilePath, gameExePath;
            bool saveSucceeded;
            if (Project is not null)
            {
                // Project is loaded - try to find game EXE in save directory
                saveDataFilePath = Project.SaveDataPath;
                gameExePath = Paths.TryJoinVerifyWithinDirectory(Path.GetDirectoryName(saveDataFilePath), $"{gameExeName}.exe");
                if (gameExePath is null)
                {
                    ScriptError(LocalizationSource.GetString("Msg_GameExePathEscaped"));
                    return;
                }
                if (!File.Exists(gameExePath))
                {
                    ScriptError(string.Format(LocalizationSource.GetString("Msg_CantFindGameExeAt"), gameExePath));
                    return;
                }

                // Save to the file that was designated for the project
                saveSucceeded = await SaveFile(saveDataFilePath, false);
            }
            else
            {
                // No project loaded - warn about temp run not permanently saving anything
                if (!WasWarnedAboutTempRun && SettingsWindow.TempRunMessageShow)
                {
                    ScriptMessage(LocalizationSource.GetString("Msg_TempRunWarning"));
                    WasWarnedAboutTempRun = true;
                }

                // Try to find game EXE
                gameExePath = Paths.TryJoinVerifyWithinDirectory(Path.GetDirectoryName(FilePath), $"{gameExeName}.exe");
                if (gameExePath is null)
                {
                    ScriptError(LocalizationSource.GetString("Msg_GameExePathEscaped"));
                    return;
                }
                if (!File.Exists(gameExePath))
                {
                    ScriptError(string.Format(LocalizationSource.GetString("Msg_CantFindGameExeAt"), gameExePath));
                    return;
                }

                // Disable debugger/Steam, and save to the folder where the game was loaded from
                bool oldDisableDebuggerState = Data.GeneralInfo.IsDebuggerDisabled;
                int oldSteamValue = Data.GeneralInfo.SteamAppID;
                Data.GeneralInfo.SteamAppID = 0;
                Data.GeneralInfo.IsDebuggerDisabled = true;
                saveDataFilePath = Path.Join(Path.GetDirectoryName(FilePath), "mod_temprun.temp");
                saveSucceeded = await SaveFile(saveDataFilePath, false);
                Data.GeneralInfo.SteamAppID = oldSteamValue;
                Data.GeneralInfo.IsDebuggerDisabled = oldDisableDebuggerState;
            }
            
            // Run the game using new data file
            if (saveSucceeded)
            {
                if (!File.Exists(saveDataFilePath))
                {
                    ScriptError(string.Format(LocalizationSource.GetString("Msg_CantFindGamePath"), saveDataFilePath));
                    return;
                }
                // TODO: possibly have a setting to add debug output via
                //          -debugoutput \"{Path.ChangeExtension(saveDataFilePath, ".gamelog.txt")}\"
                Process.Start(new ProcessStartInfo(gameExePath, ["-game", saveDataFilePath]));
            }
            else
            {
                this.ShowWarning(LocalizationSource.GetString("Msg_SaveFailedCannotRun"));
            }
        }
        private async void Command_RunSpecial(object sender, ExecutedRoutedEventArgs e)
        {
            if (Data == null)
                return;

            bool saveOk = true;
            if (!Data.GeneralInfo.IsDebuggerDisabled)
            {
                if (this.ShowQuestion(LocalizationSource.GetString("Msg_DisableDebuggerQuestion")) == MessageBoxResult.Yes)
                {
                    Data.GeneralInfo.IsDebuggerDisabled = true;
                    if (!await DoSaveDialog())
                    {
                        this.ShowError(LocalizationSource.GetString("Msg_MustSaveToRun"));
                        Data.GeneralInfo.IsDebuggerDisabled = false;
                        return;
                    }
                }
                else
                {
                    this.ShowError(LocalizationSource.GetString("Msg_UseDebuggerRunOption"));
                    return;
                }
            }
            else
            {
                Data.GeneralInfo.IsDebuggerDisabled = true;
                if (this.ShowQuestion(LocalizationSource.GetString("Msg_SaveChangesFirst")) == MessageBoxResult.Yes)
                    saveOk = await DoSaveDialog();
            }

            if (FilePath == null)
            {
                this.ShowWarning(LocalizationSource.GetString("Msg_FileMustBeSavedToRun"));
            }
            else if (saveOk)
            {
                RuntimePicker picker = new RuntimePicker();
                picker.Owner = this;
                var runtime = picker.Pick(FilePath, Data);
                if (runtime is not null)
                {
                    Process.Start(new ProcessStartInfo(runtime.Path, ["-game", FilePath, "-debugoutput", Path.ChangeExtension(FilePath, ".gamelog.txt")]));
                }
            }
        }

        private async void Command_RunDebug(object sender, ExecutedRoutedEventArgs e)
        {
            if (Data == null)
                return;

            var result = this.ShowQuestion(LocalizationSource.GetString("Msg_RunWithDebuggerQuestion"));
            if (result != MessageBoxResult.Yes)
                return;

            bool origDbg = Data.GeneralInfo.IsDebuggerDisabled;
            Data.GeneralInfo.IsDebuggerDisabled = false;

            bool saveOk = await DoSaveDialog(true);
            if (FilePath == null)
            {
                this.ShowWarning(LocalizationSource.GetString("Msg_FileMustBeSavedToRun"));
            }
            else if (saveOk)
            {
                RuntimePicker picker = new RuntimePicker();
                picker.Owner = this;
                var runtime = picker.Pick(FilePath, Data);
                if (runtime == null)
                    return;
                if (runtime.DebuggerPath == null)
                {
                    this.ShowError(LocalizationSource.GetString("Msg_RuntimeNoDebugging"), LocalizationSource.GetString("Msg_RunError"));
                    return;
                }


                string tempProject = Path.GetTempFileName().Replace(".tmp", ".gmx");
                File.WriteAllText(tempProject, @"<!-- Without this file the debugger crashes, but it doesn't actually need to contain anything! -->
<assets>
  <Configs name=""configs"">
    <Config>Configs\Default</Config>
  </Configs>
  <NewExtensions/>
  <sounds name=""sound""/>
  <sprites name=""sprites""/>
  <backgrounds name=""background""/>
  <paths name=""paths""/>
  <objects name=""objects""/>
  <rooms name=""rooms""/>
  <help/>
  <TutorialState>
    <IsTutorial>0</IsTutorial>
    <TutorialName></TutorialName>
    <TutorialPage>0</TutorialPage>
  </TutorialState>
</assets>");

                Process.Start(new ProcessStartInfo(runtime.Path, ["-game", FilePath, "-debugoutput", Path.ChangeExtension(FilePath, ".gamelog.txt")]));
                Process.Start(runtime.DebuggerPath, "-d=\"" + Path.ChangeExtension(FilePath, ".yydebug") + "\" -t=\"127.0.0.1\" -tp=" + Data.GeneralInfo.DebuggerPort + " -p=\"" + tempProject + "\"");
            }
            Data.GeneralInfo.IsDebuggerDisabled = origDbg;
        }

        private void Command_RunButterscotch(object sender, ExecutedRoutedEventArgs e) => StartButterscotchSession(false);

        private void Command_DebugButterscotch(object sender, ExecutedRoutedEventArgs e) => StartButterscotchSession(true);

        private async void StartButterscotchSession(bool stopOnEntry)
        {
            if (Data == null)
                return;

            bool saveOk = await DoSaveDialog(true);
            if (!saveOk)
                return;

            ButterscotchArchitecture architecture = Settings.Instance.ButterscotchArchitecture;
            string dataPath = Project?.SaveDataPath ?? FilePath;
            if (string.IsNullOrEmpty(dataPath) || !File.Exists(dataPath))
            {
                this.ShowError(LocalizationSource.GetString("Msg_ButterscotchSaveBeforeRun"));
                return;
            }

            // Windows desktop uses the isolated host for both Run and Debug.
            // Android / other platforms keep the embedded session.
            if (OperatingSystem.IsWindows() && architecture != ButterscotchArchitecture.InProcess)
            {
                ButterscotchArchitecture effective = ButterscotchHost.ResolveArchitecture(architecture, dataPath);
                if (!ButterscotchHost.TryResolveExecutable(effective, Settings.Instance.ButterscotchExecutablePath,
                                                           out string hostPath, out string error))
                {
                    this.ShowError(error);
                    return;
                }

                if (!DebugSession.StartRemote(dataPath, stopOnEntry, effective, hostPath))
                    return;

                DebugSession.Log($"Started out-of-process {ButterscotchHost.DescribeArchitecture(effective)} Butterscotch: " +
                                 $"{hostPath}");
                if (stopOnEntry)
                    UpdateDebugPanelState();
                return;
            }

            if (architecture == ButterscotchArchitecture.InProcess && !ExternalButterscotch.CanUseEmbeddedSession)
            {
                this.ShowError(LocalizationSource.GetString("Msg_ButterscotchEmbeddedUnsupported"));
                return;
            }

            if (!DebugSession.Start(stopOnEntry))
                return;

            UpdateDebugPanelState();
        }

        private DebugPanelWindow _debugPanel;

        private Process _externalButterscotchProcess;

        private void UpdateDebugPanelState()
        {
            // Breakpoint markers live in editor margins; nudge them to redraw.
            foreach (UndertaleCodeEditor editor in FindVisualChildren<UndertaleCodeEditor>(this))
                editor.RefreshBreakpointMargin();

            if (!DebugSession.IsActive)
                return;

            if (_debugPanel is not { IsLoaded: true })
            {
                _debugPanel = new DebugPanelWindow { Owner = this };
                _debugPanel.Show();
            }
            else
            {
                _debugPanel.Activate();
            }
        }

        private void Command_Settings(object sender, ExecutedRoutedEventArgs e)
        {
            SettingsWindow settings = new SettingsWindow();
            settings.Owner = this;
            settings.ShowDialog();
        }

        private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (String.IsNullOrEmpty(SearchBox.Text))
            {
                _searchRefreshTimer.Stop();
                UpdateTree();
            }
            else
            {
                _searchRefreshTimer.Stop();
                _searchRefreshTimer.Start();
            }
        }

        public void UpdateObjectLabel(object obj)
        {
            // Try to get index
            int foundIndex = obj is UndertaleResource res ? Data.IndexOf(res, false) : -1;

			// Determine ID
			string idString;
            if (foundIndex == -2)
			{	
                idString = LocalizationSource.GetString("Common_None");
            }
            else if (foundIndex == -1)
            {
                idString = LocalizationSource.GetString("Common_NA");
            }
            else
            {
                idString = foundIndex.ToString();
            }

            // Update main label
            ObjectLabel.Content = string.Format(LocalizationSource.GetString("Main_IDLabelFormat"), idString);

            // If this object is a project asset (and we're in an open project), then show/update marked for export status
            if (Project is not null && foundIndex >= 0 && obj is IProjectAsset { ProjectExportable: true } projectAsset)
            {
                IsSelectedProjectExportable = true;
                MarkedForExportGroup.Visibility = Visibility.Visible;
                MarkedForExportCheckBox.IsChecked = Project.IsAssetMarkedForExport(projectAsset);
            }
            else
            {
                IsSelectedProjectExportable = false;
                MarkedForExportGroup.Visibility = Visibility.Collapsed;
            }
        }

        private void MarkedForExport_CheckBoxChanged(object sender, RoutedEventArgs e)
        {
            // Ensure we actually have a bool value (could be null)
            if (MarkedForExportCheckBox.IsChecked is not bool isChecked)
            {
                return;
            }

            // Ensure we're actually in a project
            if (Project is null)
            {
                return;
            }

            // Ensure our current object is actually a project asset
            if (Selected is not IProjectAsset projectAsset)
            {
                return;
            }

            // Change state in the project
            if (isChecked)
            {
                Project.MarkAssetForExport(projectAsset);
            }
            else
            {
                Project.UnmarkAssetForExport(projectAsset);
            }
        }

        public void HighlightObject(object obj, bool silent = true)
        {
            UndertaleResource res = obj as UndertaleResource;
            if (res is null)
            {
                string msg = LocalizationSource.GetString("Msg_CantHighlightNull");
                if (silent)
                    Debug.WriteLine(msg);
                else
                    this.ShowWarning(msg);

                return;
            }

            string objName = null;
            if (obj is not UndertaleNamedResource)
            {
                if (obj is UndertaleVariable var)
                    objName = var.Name?.Content;
            }
            else
                objName = (res as UndertaleNamedResource).Name?.Content;

            ScrollViewer mainTreeViewer = FindVisualChild<ScrollViewer>(MainTree);
            Type objType = res.GetType();

            TreeViewItem resListView = (MainTree.Items[0] as TreeViewItem).Items.Cast<TreeViewItem>()
                                                                                .FirstOrDefault(x => (x.ItemTemplate?.DataType as Type) == objType);
            IList resList;
            try
            {
                resList = Data[res.GetType()];
            }
            catch (Exception ex)
            {
                string msg = string.Format(LocalizationSource.GetString("Msg_CantHighlightError"), objName, ex.Message);
                if (silent)
                    Debug.WriteLine(msg);
                else
                    this.ShowWarning(msg);

                return;
            }

            if (resListView is null)
            {
                string msg = string.Format(LocalizationSource.GetString("Msg_CantHighlightListNotFound"), objName);
                if (silent)
                    Debug.WriteLine(msg);
                else
                    this.ShowWarning(msg);

                return;
            }

            double initOffsetV = mainTreeViewer.VerticalOffset;
            double initOffsetH = mainTreeViewer.HorizontalOffset;
            bool initExpanded = resListView.IsExpanded;

            resListView.IsExpanded = true;
            resListView.BringIntoView();
            resListView.UpdateLayout();

            VirtualizingStackPanel resPanel = FindVisualChild<VirtualizingStackPanel>(resListView);
            if (resPanel.Children.Count > 0)
            {
                (resPanel.Children[0] as TreeViewItem).BringIntoView();
                mainTreeViewer.UpdateLayout();

                double firstElemOffset = mainTreeViewer.VerticalOffset + (resPanel.Children[0] as TreeViewItem).TransformToAncestor(mainTreeViewer).Transform(new Point(0, 0)).Y;
                mainTreeViewer.ScrollToVerticalOffset(firstElemOffset + ((resList.IndexOf(res) + 1) * 16) - (mainTreeViewer.ViewportHeight / 2));
            }
            mainTreeViewer.UpdateLayout();

            if (resListView.ItemContainerGenerator.ContainerFromItem(obj) is TreeViewItem resItem)
            {
                Highlighted = resItem.DataContext;
                resItem.IsSelected = true;

                mainTreeViewer.UpdateLayout();
                mainTreeViewer.ScrollToHorizontalOffset(0);
            }
            else
            {
                // revert visual changes
                resListView.IsExpanded = initExpanded;
                resListView.UpdateLayout();
                mainTreeViewer.ScrollToVerticalOffset(initOffsetV);
                mainTreeViewer.ScrollToHorizontalOffset(initOffsetH);
                resListView.UpdateLayout();
            }
        }

        private void GoBack()
        {
            if (CurrentTab.HistoryPosition == 0)
                return;

            CurrentTab.HistoryPosition--;
            CurrentTab.CurrentObject = CurrentTab.History[CurrentTab.HistoryPosition];

            UpdateObjectLabel(CurrentTab.CurrentObject);
        }
        private void GoForward()
        {
            if (CurrentTab.HistoryPosition == CurrentTab.History.Count - 1)
                return;

            CurrentTab.HistoryPosition++;
            CurrentTab.CurrentObject = CurrentTab.History[CurrentTab.HistoryPosition];

            UpdateObjectLabel(CurrentTab.CurrentObject);
        }
        private void BackButton_Click(object sender, RoutedEventArgs e)
        {
            GoBack();
        }
        private void ForwardButton_Click(object sender, RoutedEventArgs e)
        {
            GoForward();
        }

        public void EnsureDataLoaded()
        {
            if (Data is null)
            {
                throw new ScriptException(LocalizationSource.GetString("Msg_NoDataFileLoaded"));
            }
        }

        private void MenuItem_ImportFromFile_Click(object sender, RoutedEventArgs e)
        {
            if (Data is null)
            {
                this.ShowError(LocalizationSource.GetString("Msg_NoDataWinLoaded"));
                return;
            }

            ImportFromFileDialog dialog = null;
            try
            {
                dialog = new(new CrossFileImporter(Data, MainThreadAction),
                             LocalizationSource.GetString("ImportFile_FileFilter"));
                dialog.Owner = this;
                dialog.ShowDialog();
            }
            catch (Exception ex)
            {
                this.ShowError(string.Format(LocalizationSource.GetString("Msg_ImportFromFileError"), ex.Message));
            }
            finally
            {
                dialog?.Close();
            }
        }

        private void MenuItem_ImportFromYYMPS_Click(object sender, RoutedEventArgs e)
        {
            if (Data is null)
            {
                this.ShowError(LocalizationSource.GetString("Msg_NoDataWinLoaded"));
                return;
            }

            ImportFromFileDialog dialog = null;
            try
            {
                dialog = new(new YyPackageImporter(Data, MainThreadAction),
                             LocalizationSource.GetString("YYMPS_FileFilter"));
                dialog.Title = LocalizationSource.GetString("Dialog_ImportFromYYMPS");
                dialog.Owner = this;
                dialog.ShowDialog();
            }
            catch (Exception ex)
            {
                this.ShowError(string.Format(LocalizationSource.GetString("Msg_ImportFromYYMPSError"), ex.Message));
            }
            finally
            {
                dialog?.Close();
            }
        }

        private async void MenuItem_ImportGraphics_Click(object sender, RoutedEventArgs e)
        {
            if (Data is null)
            {
                this.ShowError(LocalizationSource.GetString("Msg_NoDataWinLoaded"));
                return;
            }

            ImportGraphicsDialog dialog = new(Data);
            dialog.Owner = this;
            if (dialog.ShowDialog() != true)
                return;

            var entries = dialog.SelectedEntries;
            if (entries == null || entries.Count == 0)
                return;

            int texturePageSize = dialog.SelectedTexturePageSize;

            LoaderDialog loader = new(LocalizationSource.GetString("ImportGraphics_WindowTitle"),
                                       LocalizationSource.GetString("ImportGraphics_Importing"));
            loader.Owner = this;
            loader.PreventClose = true;

            bool success = false;
            Exception error = null;

            var progress = new Progress<(int current, int total, string message)>(p =>
            {
                if (p.total > 0)
                {
                    loader.Maximum = p.total;
                    loader.ReportProgress(p.message, p.current);
                }
                else
                {
                    loader.ReportProgress(p.message);
                }
            });

            Task importTask = Task.Run(async () =>
            {
                try
                {
                    await GraphicsImporter.ImportFromEntriesAsync(Data, entries, texturePageSize, progress, Project);
                    success = true;
                }
                catch (Exception ex)
                {
                    error = ex;
                }
            });

            _ = importTask.ContinueWith(_ =>
            {
                Dispatcher.Invoke(() =>
                {
                    loader.PreventClose = false;
                    loader.TryClose();
                });
            });

            loader.ShowDialog();

            if (success)
            {
                this.ShowMessage(LocalizationSource.GetString("ImportGraphics_ImportComplete"));
            }
            else if (error != null)
            {
                this.ShowError(string.Format(LocalizationSource.GetString("ImportGraphics_ImportError"), error.Message));
            }
        }

        private async void MenuItem_OffsetMap_Click(object sender, RoutedEventArgs e)
        {
            OpenFileDialog dlg = new OpenFileDialog();

            dlg.DefaultExt = "win";
            dlg.Filter = MainDataFileFilter;

            if (dlg.ShowDialog() == true)
            {
                SaveFileDialog dlgout = new SaveFileDialog();

                dlgout.DefaultExt = "txt";
                dlgout.Filter = LocalizationSource.GetString("Filter_TextFiles") + "|*.txt|" + LocalizationSource.GetString("Filter_AllFiles") + "|*";
                dlgout.FileName = dlg.FileName + ".offsetmap.txt";

                if (dlgout.ShowDialog() == true)
                {
                    LoaderDialog dialog = new LoaderDialog(LocalizationSource.GetString("Main_Generating"), LocalizationSource.GetString("Main_LoadingPleaseWait"));
                    dialog.Owner = this;
                    Task t = Task.Run(() =>
                    {
                        try
                        {
                            using (var stream = new FileStream(dlg.FileName, FileMode.Open, FileAccess.Read))
                            {
                                var offsets = UndertaleIO.GenerateOffsetMap(stream);
                                using (var writer = File.CreateText(dlgout.FileName))
                                {
                                    foreach (var off in offsets.OrderBy((x) => x.Key))
                                    {
                                        writer.WriteLine(off.Key.ToString("X8") + " " + off.Value.ToString().Replace("\n", "\\\n"));
                                    }
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            this.ShowError(string.Format(LocalizationSource.GetString("Msg_LoadErrorDetail"), ex.Message), LocalizationSource.GetString("Msg_LoadError"));
                        }

                        _ = Dispatcher.BeginInvoke(() =>
                        {
                            dialog.TryClose();
                        });
                    });
                    dialog.ShowDialog();
                    await t;
                }
            }
        }

        public void OpenInTab(object obj, bool isNewTab = false, string tabTitle = null)
        {
            if (obj is null)
                return;

            if (obj is DescriptionView && CurrentTab is not null && !CurrentTab.AutoClose)
                return;

            // close auto-closing tab
            if (Tabs.Count > 0 && CurrentTabIndex >= 0 && CurrentTab.AutoClose)
                CloseTab(CurrentTab.TabIndex, false);

            if (isNewTab || Tabs.Count == 0)
            {
                int newIndex = Tabs.Count;
                Tab newTab = new(obj, newIndex, this, tabTitle);

                Tabs.Add(newTab);
                CurrentTabIndex = newIndex;

                newTab.History.Add(obj);

                if (!TabController.IsLoaded)
                    CurrentTab = newTab;
            }
            else if (obj != CurrentTab?.CurrentObject)
            {
                if (CurrentTab.HistoryPosition < CurrentTab.History.Count - 1)
                {
                    // Remove all objects after the current one (overwrite)
                    int count = CurrentTab.History.Count - CurrentTab.HistoryPosition - 1;
                    for (int i = 0; i < count; i++)
                        CurrentTab.History.RemoveAt(CurrentTab.History.Count - 1);
                }

                CurrentTab.CurrentObject = obj;
                UpdateObjectLabel(obj);

                CurrentTab.History.Add(obj);
                CurrentTab.HistoryPosition++;
            }

            if (DataEditor.IsLoaded)
                GetNearestParent<ScrollViewer>(DataEditor)?.ScrollToTop();
        }

        public void CloseTab(bool addDefaultTab = true) // close the current tab
        {
            CloseTab(CurrentTabIndex, addDefaultTab);
        }
        public void CloseTab(int tabIndex, bool addDefaultTab = true)
        {
            if (tabIndex >= 0 && tabIndex < Tabs.Count)
            {
                Tab closingTab = Tabs[tabIndex];

                TabController.SelectionChanged -= TabController_SelectionChanged;

                int currIndex = CurrentTabIndex;

                // Getting rid of the XAML binding error.
                // See https://stackoverflow.com/a/21001501/12136394
                var item = TabController.ItemContainerGenerator.ContainerFromIndex(tabIndex) as TabItem;
                if (item is not null)
                    item.Template = null;

                // "CurrentTabIndex" changes here (bound to "TabController.SelectedIndex")
                Tabs.RemoveAt(tabIndex);

                if (!closingTab.AutoClose)
                    ClosedTabsHistory.Add(closingTab);

                if (Tabs.Count == 0)
                {
                    if (!closingTab.AutoClose)
                        CurrentTab.SaveTabContentState();

                    CurrentTabIndex = -1;
                    CurrentTab = null;

                    if (addDefaultTab)
                    {
                        OpenInTab(new DescriptionView(LocalizationSource.GetString("Main_WelcomeHeading"),
                                                      LocalizationSource.GetString("Main_WelcomeDescription")));
                        CurrentTab = Tabs[CurrentTabIndex];

                        UpdateObjectLabel(CurrentTab.CurrentObject);
                    }

                    TabController.SelectionChanged += TabController_SelectionChanged;
                }
                else
                {
                    bool tabIsChanged = false;

                    for (int i = tabIndex; i < Tabs.Count; i++)
                        Tabs[i].TabIndex = i;

                    // if closing the currently open tab
                    if (currIndex == tabIndex)
                    {
                        // and if that tab is not the last
                        if (Tabs.Count > 1 && tabIndex < Tabs.Count - 1)
                        {
                            // switch to the last tab
                            currIndex = Tabs.Count - 1;
                        }
                        else
                        {
                            if (currIndex != 0)
                                currIndex -= 1;

                            tabIsChanged = true;
                            CurrentTab.SaveTabContentState();
                        }
                    }
                    else if (currIndex > tabIndex)
                    {
                        currIndex -= 1;
                    }

                    TabController.SelectionChanged += TabController_SelectionChanged;

                    CurrentTabIndex = currIndex;
                    Tab newTab = Tabs[CurrentTabIndex];

                    if (tabIsChanged)
                    {
                        if (closingTab.CurrentObject != newTab.CurrentObject)
                            newTab.PrepareCodeEditor();
                    }

                    CurrentTab = newTab;
                    UpdateObjectLabel(CurrentTab.CurrentObject);

                    if (tabIsChanged)
                        CurrentTab.RestoreTabContentState();
                }
            }
        }
        public bool CloseTab(object obj, bool addDefaultTab = true)
        {
            if (obj is not null)
            {
                int tabIndex = -1;
                if (obj is Tab tabObj)
                    tabIndex = Tabs.IndexOf(tabObj);
                if (tabIndex == -1)
                    tabIndex = Tabs.FirstOrDefault(x => x.CurrentObject == obj)?.TabIndex ?? -1;
                if (tabIndex != -1)
                {
                    CloseTab(tabIndex, addDefaultTab);
                    return true;
                }
            }
            else
                Debug.WriteLine("Can't close the tab - object is null.");

            return false;
        }

        public void ChangeSelection(object newsel, bool inNewTab = false)
        {
            OpenInTab(newsel, inNewTab);
        }

        private void TabController_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (TabController.SelectedIndex >= 0)
            {
                CurrentTab?.SaveTabContentState();

                Tab newTab = Tabs[CurrentTabIndex];

                if (CurrentTab?.CurrentObject != newTab.CurrentObject)
                    newTab.PrepareCodeEditor();

                CurrentTab = newTab;

                UpdateObjectLabel(CurrentTab.CurrentObject);

                CurrentTab.RestoreTabContentState();

                ScrollToTab(CurrentTabIndex);
            }
        }

        private void ScrollTabs(ScrollDirection dir)
        {
            double offset = TabScrollViewer.HorizontalOffset;
            double clearOffset = 0;
            TabPanel tabPanel = FindVisualChild<TabPanel>(TabController);

            if (Tabs.Count > 1
                && ((dir == ScrollDirection.Left && offset > 0)
                || (dir == ScrollDirection.Right && offset < TabController.ActualWidth)))
            {
                int count = VisualTreeHelper.GetChildrenCount(tabPanel);
                List<TabItem> tabItems = new(count);
                for (int i1 = 0; i1 < count; i1++)
                    tabItems.Add(VisualTreeHelper.GetChild(tabPanel, i1) as TabItem);

                // selected TabItem is in the end of child list somehow, so it should be fixed
                if (CurrentTabIndex != count - 1)
                {
                    tabItems.Insert(CurrentTabIndex, tabItems[^1]);
                    tabItems.RemoveAt(tabItems.Count - 1);
                }

                // get index of first visible tab
                int i = 0;
                foreach (TabItem item in tabItems)
                {
                    double actualWidth = item.ActualWidth;
                    if (i == CurrentTabIndex)
                        actualWidth -= 4; // selected tab is wider

                    clearOffset += actualWidth;

                    if (clearOffset > offset)
                    {
                        if (dir == ScrollDirection.Left)
                            clearOffset -= actualWidth;

                        break;
                    }

                    i++;
                }

                if (dir == ScrollDirection.Left && TabScrollViewer.ScrollableWidth != offset && i != 0)
                    TabScrollViewer.ScrollToHorizontalOffset(clearOffset - tabItems[i - 1].ActualWidth);
                else
                    TabScrollViewer.ScrollToHorizontalOffset(clearOffset);
            }
        }
        private void ScrollToTab(int tabIndex)
        {
            TabScrollViewer.UpdateLayout();

            if (tabIndex == 0)
                TabScrollViewer.ScrollToLeftEnd();
            else if (tabIndex == Tabs.Count - 1)
                TabScrollViewer.ScrollToRightEnd();
            else
            {
                TabPanel tabPanel = FindVisualChild<TabPanel>(TabController);

                int count = VisualTreeHelper.GetChildrenCount(tabPanel);
                List<TabItem> tabItems = new(count);
                for (int i1 = 0; i1 < count; i1++)
                    tabItems.Add(VisualTreeHelper.GetChild(tabPanel, i1) as TabItem);

                // selected TabItem is in the end of child list somehow, so it should be fixed
                if (CurrentTabIndex != count - 1)
                {
                    tabItems.Insert(CurrentTabIndex, tabItems[^1]);
                    tabItems.RemoveAt(tabItems.Count - 1);
                }

                double offset = 0;
                int i = 0;
                foreach (TabItem item in tabItems)
                {
                    if (i == tabIndex)
                        break;

                    offset += item.ActualWidth;
                    i++;
                }

                double endOffset = TabScrollViewer.HorizontalOffset + TabScrollViewer.ViewportWidth;
                if (offset < TabScrollViewer.HorizontalOffset || offset > endOffset)
                    TabScrollViewer.ScrollToHorizontalOffset(offset);
            }
        }
        private void TabScrollViewer_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            bool multiLine = e.Delta < 0;
            if (IsTabMultiLine != multiLine)
            {
                IsTabMultiLine = multiLine;
                UpdateTabLayout();
            }
            e.Handled = true;
        }
        private void TabScrollViewer_PreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            initTabContPos = e.GetPosition(TabScrollViewer);
        }
        private void TabsScrollLeftButton_Click(object sender, RoutedEventArgs e)
        {
            ScrollTabs(ScrollDirection.Left);
        }
        private void TabsScrollRightButton_Click(object sender, RoutedEventArgs e)
        {
            ScrollTabs(ScrollDirection.Right);
        }

        private void TabCloseButton_OnClick(object sender, RoutedEventArgs e)
        {
            Button button = (Button)sender;
            int tabIndex = (button.DataContext as Tab).TabIndex;

            CloseTab(tabIndex);
        }
        private void TabCloseButton_MouseEnter(object sender, MouseEventArgs e)
        {
            (sender as Button).Content = new Image() { Source = Tab.ClosedHoverIcon };
        }
        private void TabCloseButton_MouseLeave(object sender, MouseEventArgs e)
        {
            (sender as Button).Content = new Image() { Source = Tab.ClosedIcon };
        }

        private void TabItem_MouseUp(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == System.Windows.Input.MouseButton.Middle)
            {
                TabItem tabItem = sender as TabItem;
                Tab tab = tabItem?.DataContext as Tab;
                if (tab is null)
                    return;

                if (tab.TabTitle != "Welcome!")
                    CloseTab(tab.TabIndex);
            }
        }

        private Point initTabContPos;
        private bool _isTabMultiLine = false;
        public bool IsTabMultiLine
        {
            get => _isTabMultiLine;
            set
            {
                _isTabMultiLine = value;
                if (Settings.Instance is not null)
                    Settings.Instance.TabMultiLine = value;
            }
        }

        private void UpdateTabLayout()
        {
            TabController.IsTabMultiLine = IsTabMultiLine;

            TabPanel tabPanel = FindVisualChild<TabPanel>(TabController);
            if (tabPanel is not null)
            {
                var isMultiLineProp = tabPanel.GetType().GetProperty("IsMultiLine");
                if (isMultiLineProp is not null)
                {
                    isMultiLineProp.SetValue(tabPanel, IsTabMultiLine);
                    tabPanel.InvalidateMeasure();
                    tabPanel.InvalidateArrange();
                }
            }

            if (IsTabMultiLine)
            {
                TabScrollViewer.Height = Double.NaN;
                TabScrollViewer.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
                TabScrollViewer.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
                TabController.Height = Double.NaN;
                TabScrollButtonsPanel.Visibility = Visibility.Collapsed;
            }
            else
            {
                TabScrollViewer.Height = 24;
                TabScrollViewer.HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden;
                TabScrollViewer.VerticalScrollBarVisibility = ScrollBarVisibility.Hidden;
                TabController.Height = 20;
                UpdateTabScrollButtonsVisibility();
            }
        }

        private void UpdateTabScrollButtonsVisibility()
        {
            if (IsTabMultiLine)
            {
                TabScrollButtonsPanel.Visibility = Visibility.Collapsed;
                return;
            }

            TabScrollViewer.UpdateLayout();
            TabScrollButtonsPanel.Visibility = TabController.ActualWidth > TabsGrid.ActualWidth
                ? Visibility.Visible : Visibility.Collapsed;
        }

        private void TabListButton_Click(object sender, RoutedEventArgs e)
        {
            var menu = new ContextMenuDark();

            for (int i = 0; i < Tabs.Count; i++)
            {
                var tab = Tabs[i];
                var menuItem = new MenuItem
                {
                    Header = tab.TabTitle,
                    FontWeight = i == CurrentTabIndex ? FontWeights.Bold : FontWeights.Normal,
                    Tag = i
                };
                int capturedIndex = i;
                menuItem.Click += (s, args) =>
                {
                    CurrentTabIndex = capturedIndex;
                };
                menu.Items.Add(menuItem);
            }

            menu.PlacementTarget = sender as UIElement;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            menu.IsOpen = true;
        }
#pragma warning disable CS0414
        private bool _isDraggingTab;
#pragma warning restore CS0414
        private void TabItem_PreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (e.Source is not TabItemDark tabItem || e.OriginalSource is Button)
                return;

            if (Mouse.PrimaryDevice.LeftButton == MouseButtonState.Pressed)
            {
                Point currPos = e.GetPosition(TabScrollViewer);
                if (Math.Abs(Point.Subtract(currPos, initTabContPos).X) < 2)
                    return;

                CurrentTabIndex = tabItem.TabIndex;
                _isDraggingTab = true;
                try
                {
                    var tab = tabItem.DataContext as Tab;
                    if (tab is not null)
                    {
                        var data = new DataObject();
                        data.SetData(typeof(TabItemDark), tabItem);
                        data.SetData(typeof(Tab), tab);
                        DragDrop.DoDragDrop(tabItem, data, DragDropEffects.All);
                    }
                    else
                    {
                        DragDrop.DoDragDrop(tabItem, tabItem, DragDropEffects.All);
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Error on handling \"TabItem\" drag&drop:\n{ex}");
                }
                finally
                {
                    _isDraggingTab = false;
                }

                if (Tabs.Count > 0 && CurrentTabIndex >= 0 && CurrentTabIndex < Tabs.Count)
                {
                    var tabUnderMouse = Tabs[CurrentTabIndex];
                    if (tabUnderMouse is not null && tabUnderMouse == tabItem.DataContext as Tab
                        && tabUnderMouse.Host is MainWindow or null)
                    {
                        Point screenPos = PointToScreen(e.GetPosition(this));
                        var tabRect = new Rect(PointToScreen(new Point(0, 0)),
                                               new Size(ActualWidth, TabScrollViewer.ActualHeight + TabController.ActualHeight));
                        if (!tabRect.Contains(screenPos))
                        {
                            TearOutTab(tabUnderMouse, screenPos);
                        }
                    }
                }
            }
        }

        internal void ReceiveTabFromWindow(Tab tab)
        {
            tab.Host = this;

            TabController.SelectionChanged -= TabController_SelectionChanged;

            int newIndex = Tabs.Count;
            tab.TabIndex = newIndex;
            Tabs.Add(tab);
            CurrentTabIndex = newIndex;

            TabController.SelectionChanged += TabController_SelectionChanged;

            CurrentTab = tab;
            UpdateObjectLabel(tab.CurrentObject);
            tab.RestoreTabContentState();
        }

        private void TearOutTab(Tab tab, Point screenPos)
        {
            if (!Tabs.Contains(tab))
                return;

            if (Tabs.Count <= 1 && tab.AutoClose)
                return;

            tab.SaveTabContentState();

            TabController.SelectionChanged -= TabController_SelectionChanged;
            int removeIndex = Tabs.IndexOf(tab);
            Tabs.RemoveAt(removeIndex);
            for (int i = removeIndex; i < Tabs.Count; i++)
                Tabs[i].TabIndex = i;

            if (Tabs.Count == 0)
            {
                OpenInTab(new DescriptionView(LocalizationSource.GetString("Main_WelcomeHeading"),
                                              LocalizationSource.GetString("Main_WelcomeDescription")));
            }
            else
            {
                CurrentTabIndex = Math.Min(removeIndex, Tabs.Count - 1);
            }
            TabController.SelectionChanged += TabController_SelectionChanged;

            CurrentTab = Tabs.Count > 0 ? Tabs[CurrentTabIndex] : null;
            if (CurrentTab is not null)
            {
                UpdateObjectLabel(CurrentTab.CurrentObject);
                CurrentTab.RestoreTabContentState();
            }

            var tabWindow = new TabWindow(this, tab);
            tabWindow.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            tabWindow.Show();
        }
        private void TabItem_Drop(object sender, DragEventArgs e)
        {
            if (e.Source is not TabItemDark tabItemTarget)
                return;

            int targetIndex = tabItemTarget.TabIndex;
            var sourceTab = e.Data.GetData(typeof(Tab)) as Tab;

            if (sourceTab is not null && sourceTab.Host is TabWindow sourceWindow)
            {
                sourceWindow.RemoveTab(sourceTab);
                sourceTab.Host = this;

                TabController.SelectionChanged -= TabController_SelectionChanged;

                Tabs.Insert(targetIndex, sourceTab);
                for (int i = 0; i < Tabs.Count; i++)
                    Tabs[i].TabIndex = i;
                CurrentTabIndex = targetIndex;

                TabController.SelectionChanged += TabController_SelectionChanged;

                CurrentTab = sourceTab;
                UpdateObjectLabel(sourceTab.CurrentObject);
                sourceTab.RestoreTabContentState();
                e.Handled = true;
                return;
            }

            var sourceTabItem = e.Data.GetData(typeof(TabItemDark)) as TabItemDark;
            if (sourceTabItem is not null && !sourceTabItem.Equals(tabItemTarget))
            {
                int sourceIndex = sourceTabItem.TabIndex;
                Tab localSourceTab = sourceTabItem.DataContext as Tab;
                if (localSourceTab is null)
                    return;

                TabController.SelectionChanged -= TabController_SelectionChanged;

                Tabs.RemoveAt(sourceIndex);
                Tabs.Insert(targetIndex, localSourceTab);

                for (int i = 0; i < Tabs.Count; i++)
                    Tabs[i].TabIndex = i;

                CurrentTabIndex = targetIndex;

                TabController.SelectionChanged += TabController_SelectionChanged;
                e.Handled = true;
            }
        }

        private void TabController_DragOver(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(typeof(Tab)))
            {
                e.Effects = DragDropEffects.Move;
                e.Handled = true;
            }
        }

        private void TabController_Drop(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(typeof(Tab)))
            {
                var tab = e.Data.GetData(typeof(Tab)) as Tab;
                if (tab is null)
                    return;

                var sourceHost = tab.Host;
                if (sourceHost is TabWindow sourceWindow)
                {
                    sourceWindow.RemoveTab(tab);
                    ReceiveTabFromWindow(tab);
                    Activate();
                    e.Handled = true;
                }
            }
        }

        private void CloseTabMenuItem_Click(object sender, RoutedEventArgs e)
        {
            Tab tab = (sender as MenuItem).DataContext as Tab;
            if (tab is null)
                return;

            CloseTab(tab.TabIndex);
        }
        private void CloseOtherTabsMenuItem_Click(object sender, RoutedEventArgs e)
        {
            Tab tab = (sender as MenuItem).DataContext as Tab;
            if (tab is null)
                return;

            foreach (Tab t in Tabs.Reverse())
            {
                if (t == tab)
                    continue;

                ClosedTabsHistory.Add(t);
            }

            tab.TabIndex = 0;
            Tabs = new() { tab };
            CurrentTabIndex = 0;
        }

        private void DetachTabMenuItem_Click(object sender, RoutedEventArgs e)
        {
            Tab tab = (sender as MenuItem)?.DataContext as Tab;
            if (tab is null || tab.AutoClose)
                return;

            Point screenPos = PointToScreen(Mouse.GetPosition(this));
            TearOutTab(tab, screenPos);
        }

        private void TabTitleText_Initialized(object sender, EventArgs e)
        {
            Tab.SetTabTitleBinding(null, null, sender as TextBlock);
        }

        private void ScrollViewer_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            ScrollViewer viewer = sender as ScrollViewer;

            // Prevent receiving the mouse wheel event if there is nowhere to scroll.
            if (viewer.ComputedVerticalScrollBarVisibility != Visibility.Visible && e.Source == viewer)
                e.Handled = true;
        }

        public bool HasEditorForAsset(object asset)
        {
            if (asset is null)
                return false;

            Type objType = asset.GetType();
            foreach (var key in DataEditor.Resources.Keys)
            {
                if (key is DataTemplateKey templateKey && (templateKey.DataType as Type) == objType)
                    return true;
            }

            return false;
        }

        private void UnloadProject()
        {
            StopProjectAutoSaver();

            Project = null;
            _projectAssetsWindow?.Close();
            _projectAssetsWindow = null;
        }

        /// <summary>
        /// Starts periodic auto-saving for the currently assigned project, if the setting is
        /// enabled. Replaces any auto-saver that was previously running.
        /// </summary>
        private void StartProjectAutoSaver()
        {
            StopProjectAutoSaver();

            ProjectContext project = Project;
            if (project is null || !Settings.Instance.AutoSaveProjectEnabled)
            {
                return;
            }

            _projectAutoSaver = ProjectAutoSaver.ForProject(
                project,
                TimeSpan.FromSeconds(Settings.Instance.AutoSaveProjectIntervalSeconds),
                exception => SetUMTConsoleText(
                    string.Format(LocalizationSource.GetString("Msg_AutoSaveFailed"), exception.Message)),
                savedAt => SetUMTConsoleText(
                    string.Format(LocalizationSource.GetString("Msg_AutoSaved"), savedAt.ToString("HH:mm"))));
            _projectAutoSaver.Start();
        }

        /// <summary>
        /// Stops and releases the current auto-saver, if any. A save that is already running is
        /// allowed to finish; the project export lock keeps it from overlapping a manual save.
        /// </summary>
        private void StopProjectAutoSaver()
        {
            ProjectAutoSaver autoSaver = _projectAutoSaver;
            _projectAutoSaver = null;
            autoSaver?.Dispose();
        }

        private void AssignNewProject(ProjectContext project)
        {
            UnloadProject();

            Project = project;
            project.UnexportedAssetsChanged += (sender, args) =>
            {
                UpdateObjectLabel(Selected);
            };
            UpdateObjectLabel(Selected);
            StartProjectAutoSaver();
        }

        private string ChooseProjectSaveFile(string sourceFilePath)
        {
            // Choose data file to save project to (when loading or saving in general)
            SaveFileDialog saveDataDialog = new()
            {
                DefaultExt = "win",
                Filter = MainDataFileFilter,
                Title = LocalizationSource.GetString("Msg_ChooseDestinationDataFile")
            };
            if (saveDataDialog.ShowDialog(this) != true)
            {
                return null;
            }

            // Check if the directories are the same and warn if so (note: not a fully exhaustive check, but decent)
            string saveFilePath = saveDataDialog.FileName;
            if (Path.GetFullPath(Path.GetDirectoryName(saveFilePath)).Equals(
                    Path.GetFullPath(Path.GetDirectoryName(sourceFilePath)), StringComparison.OrdinalIgnoreCase))
            {
                if (this.ShowQuestionWithCancel(LocalizationSource.GetString("Msg_SameDirectoryWarning"), MessageBoxImage.Warning, LocalizationSource.GetString("Msg_SameDirectoryWarningTitle")) != MessageBoxResult.Yes)
                {
                    // Abort
                    return null;
                }
            }

            // Check if the save directory is empty, and warn if so
            try
            {
                if (!Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(saveFilePath)).Any())
                {
                    this.ShowWarning(LocalizationSource.GetString("Msg_EmptyDirectoryWarning"));
                }
            }
            catch (Exception)
            {
                // Ignore filesystem errors on the above check; we don't really care
            }

            return saveFilePath;
        }

        private async void Command_NewProject(object sender, ExecutedRoutedEventArgs e)
        {
            if (Project is not null && Project.HasUnexportedAssets)
            {
                if (this.ShowQuestionWithCancel(LocalizationSource.GetString("Msg_UnexportedAssetsNewProject"), MessageBoxImage.Warning, LocalizationSource.GetString("Msg_ProjectAlreadyOpen")) != MessageBoxResult.Yes)
                {
                    // Abort new project creation
                    return;
                }
            }

            // If necessary, ask for a source data file
            if (Data is null || FilePath is null)
            {
                OpenFileDialog sourceDialog = new()
                {
                    DefaultExt = "win",
                    Filter = DataFileFilter,
                    Title = LocalizationSource.GetString("Msg_ChooseSourceDataFile")
                };
                if (sourceDialog.ShowDialog(this) != true)
                {
                    return;
                }
                await LoadFile(sourceDialog.FileName, true);

                // Upon load failure, exit
                if (Data is null || FilePath is null)
                {
                    return;
                }
            }

            // Ask for name
            string projectName = SimpleTextInput(LocalizationSource.GetString("Msg_ChooseProjectName"), LocalizationSource.GetString("Msg_ChooseNewProjectName"), $"{Data.GeneralInfo?.DisplayName?.Content ?? "New"} Mod", false, true);
            if (projectName is null)
            {
                // Name prompt was canceled
                SetUMTConsoleText(LocalizationSource.GetString("Msg_CancelledNewProject"));
                return;
            }
            projectName = projectName.Trim();

            // Prompt location for project file
            string directory = PromptChooseDirectory();
            if (directory is null)
            {
                // Directory prompt was canceled
                SetUMTConsoleText(LocalizationSource.GetString("Msg_CancelledNewProject"));
                return;
            }

            // Ask for save file directory
            string saveFilePath = ChooseProjectSaveFile(FilePath);
            if (saveFilePath is null)
            {
                // Save file prompt failed or was cancelled
                return;
            }

            // Attempt making project at the specified location (will fail if the folder isn't empty, etc.)
            ProjectContext newProjectContext;
            try
            {
                newProjectContext = new(Data, FilePath, saveFilePath, Path.Join(directory, "project.json"), projectName, (f) => Dispatcher.Invoke(f));
            }
            catch (ProjectException ex)
            {
                this.ShowError(ex.Message, LocalizationSource.GetString("Msg_FailedToCreateProject"));
                SetUMTConsoleText(LocalizationSource.GetString("Msg_ProjectCreationFailed"));
                return;
            }
            catch (Exception ex)
            {
                this.ShowError(string.Format(LocalizationSource.GetString("Msg_ErrorCreatingProject"), ex));
                SetUMTConsoleText(LocalizationSource.GetString("Msg_ProjectCreationFailed"));
                return;
            }

            // Start using new project context
            AssignNewProject(newProjectContext);
            SetUMTConsoleText(string.Format(LocalizationSource.GetString("Msg_ProjectCreated"), projectName));
        }

        private async void Command_OpenProject(object sender, ExecutedRoutedEventArgs e)
        {
            if (Project is not null && Project.HasUnexportedAssets)
            {
                if (this.ShowQuestionWithCancel(LocalizationSource.GetString("Msg_UnexportedAssetsOpenProject"), MessageBoxImage.Warning, LocalizationSource.GetString("Msg_ProjectAlreadyOpen")) != MessageBoxResult.Yes)
                {
                    // Abort opening project
                    return;
                }
            }

            // Choose project file to open
            OpenFileDialog openProjectDialog = new()
            {
                DefaultExt = "json",
                Filter = LocalizationSource.GetString("Filter_ProjectFiles") + "|*.json|" + LocalizationSource.GetString("Filter_AllFiles") + "|*",
                Title = LocalizationSource.GetString("Msg_OpenProjectFile")
            };
            if (openProjectDialog.ShowDialog(this) != true)
            {
                return;
            }

            // Set up project
            string mainFilePath = openProjectDialog.FileName;

            ProjectContext newProjectContext = null;
            try
            {
                newProjectContext = ProjectContext.CreateWithLocalOptions(mainFilePath);
            }
            catch (ProjectException ex)
            {
                this.ShowError(ex.Message, LocalizationSource.GetString("Msg_FailedToLoadProject"));
                return;
            }

            string loadFilePath = newProjectContext.LoadDataPath;
            string saveFilePath = newProjectContext.SaveDataPath;

            string dataFilePathToLoad = loadFilePath;

            // If there's no source data file defined
            if (loadFilePath is null)
            {
                if (Data is not null && FilePath is not null)
                {
                    // Use currently loaded data file as source data file
                    loadFilePath = FilePath;
                }
                else
                {
                    // If there's no loaded data file, ask for a source data file
                    OpenFileDialog sourceDialog = new()
                    {
                        DefaultExt = "win",
                        Filter = DataFileFilter,
                        Title = LocalizationSource.GetString("Msg_ChooseSourceDataFile")
                    };
                    if (sourceDialog.ShowDialog(this) != true)
                    {
                        return;
                    }
                    dataFilePathToLoad = sourceDialog.FileName;
                }
            }

            // If there's no destination data file defined
            if (saveFilePath is null)
            {
                saveFilePath = ChooseProjectSaveFile(dataFilePathToLoad ?? FilePath);
                if (saveFilePath is null)
                {
                    // Save file prompt failed or was cancelled
                    return;
                }
            }

            // Load data file if needed
            if (dataFilePathToLoad is not null)
            {
                await LoadFile(dataFilePathToLoad, true);

                // Upon load failure, exit
                if (Data is null || FilePath is null)
                {
                    return;
                }

                loadFilePath = FilePath;
            }

            // Change main file path to the save data file path
            FilePath = saveFilePath;

            // Set project data file paths
            newProjectContext.SetDataFilePaths(loadFilePath, saveFilePath);

            // Attempt loading project from the specific JSON
            IsEnabled = false;
            await Task.Run(() =>
            {
                try
                {
                    newProjectContext.Import(Data, null, (f) => Dispatcher.Invoke(f));
                }
                catch (ProjectException ex)
                {
                    newProjectContext = null;
                    this.ShowError(ex.Message, LocalizationSource.GetString("Msg_FailedToLoadProject"));
                }
                catch (Exception ex)
                {
                    newProjectContext = null;
                    this.ShowError(string.Format(LocalizationSource.GetString("Msg_ErrorLoadingProject"), ex));
                }
            });
            IsEnabled = true;

            // Don't assign new project context if load failed
            if (newProjectContext is null)
            {
                SetUMTConsoleText(LocalizationSource.GetString("Msg_ProjectFailedToOpen"));
                return;
            }

            // Start using new project context
            AssignNewProject(newProjectContext);
            SetUMTConsoleText(string.Format(LocalizationSource.GetString("Msg_OpenedProject"), newProjectContext.Name));
        }
        private async void Command_SaveProject(object sender, ExecutedRoutedEventArgs e)
        {
            if (Data is null || FilePath is null)
            {
                // No data set; this should be impossible, but abort if this does occur
                return;
            }
            if (Project is null)
            {
                // No project set; this should also be impossible
                return;
            }

            // Attempt saving project
            IsEnabled = false;
            bool success = false;
            await Task.Run(() =>
            {
                try
                {
                    Project.Export(true);
                    success = true;
                }
                catch (ProjectException ex)
                {
                    this.ShowError(ex.Message, LocalizationSource.GetString("Msg_FailedToSaveProject"));
                }
                catch (Exception ex)
                {
                    this.ShowError(string.Format(LocalizationSource.GetString("Msg_ErrorSavingProject"), ex));
                }
            });
            IsEnabled = true;
            SetUMTConsoleText(success ? LocalizationSource.GetString("Msg_SavedProjectSuccessfully") : LocalizationSource.GetString("Msg_ProjectFailedToSave"));
        }

        private void Command_ViewProjectAssets(object sender, ExecutedRoutedEventArgs e)
        {
            if (Data is null || FilePath is null)
            {
                // No data set; this should be impossible, but abort if this does occur
                return;
            }
            if (Project is null)
            {
                // No project set; this should also be impossible
                return;
            }

            // Focus existing window if already there...
            if (_projectAssetsWindow is not null)
            {
                _projectAssetsWindow.Focus();
                return;
            }

            // Open project save window to handle the rest
            _projectAssetsWindow = new()
            {
                Owner = this
            };
            _projectAssetsWindow.Closed += (sender, args) =>
            {
                _projectAssetsWindow = null;
            };
            _projectAssetsWindow.Show();
        }

        private void Command_CompareDataFiles(object sender, ExecutedRoutedEventArgs e)
        {
            if (Data is null)
            {
                this.ShowError(LocalizationSource.GetString("Compare_OpenDataFirst"));
                return;
            }

            OpenFileDialog dialog = new()
            {
                Title = LocalizationSource.GetString("Compare_SelectFile"),
                Filter = DataFileFilter
            };
            if (dialog.ShowDialog(this) != true)
            {
                return;
            }

            DataFileCompareWindow compareWindow = new(this, dialog.FileName)
            {
                Owner = this
            };
            compareWindow.Show();
        }

        private async void Command_InstallQmSupport(object sender, ExecutedRoutedEventArgs e)
        {
            if (Data is null)
            {
                this.ShowError(LocalizationSource.GetString("Msg_QmInstallNoData"));
                return;
            }

            int wrapperCount = UndertaleModLib.QmSupport.QmSupportInstaller.GetGmlResources().Count;
            MessageBoxResult answer = MessageBox.Show(this,
                string.Format(LocalizationSource.GetString("Msg_QmInstallConfirm"), wrapperCount),
                LocalizationSource.GetString("Menu_Tools_InstallQmSupport"),
                MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer != MessageBoxResult.Yes)
                return;

            try
            {
                string targetDirectory = string.IsNullOrEmpty(FilePath) ? null : Path.GetDirectoryName(FilePath);
                bool is64Bit = UndertaleModLib.QmSupport.QmSupportInstaller.DetectExecutableIs64Bit(
                    targetDirectory, Data.GeneralInfo?.FileName?.Content) ?? true;
                UndertaleModLib.QmSupport.QmInstallOptions options = new()
                {
                    IncludeQmData = true,
                    IncludeQmLua = true,
                    DeployWindowsDlls = !string.IsNullOrWhiteSpace(targetDirectory),
                    TargetDirectory = targetDirectory,
                    Is64Bit = is64Bit,
                };

                UndertaleModLib.QmSupport.QmInstallResult result = await Task.Run(() =>
                    UndertaleModLib.QmSupport.QmSupportInstaller.Install(
                        Data, options, action => Dispatcher.Invoke(action)));

                Data.ToolInfo.Qmd.RefreshQmInfo(Data, Settings.Instance?.EnableQmSugar ?? true);
                string details = result.Summary;
                if (result.Messages.Count > 0)
                    details += "\n" + string.Join("\n", result.Messages);
                MessageBox.Show(this,
                    string.Format(LocalizationSource.GetString("Msg_QmInstallDone"), details),
                    LocalizationSource.GetString("Menu_Tools_InstallQmSupport"),
                    MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                this.ShowError(string.Format(LocalizationSource.GetString("Msg_QmInstallFailed"), ex.Message));
            }
        }

        private async void Command_ApplyDataFilePatch(object sender, ExecutedRoutedEventArgs e)
        {
            OpenFileDialog patchDialog = new()
            {
                Title = LocalizationSource.GetString("Patch_SelectFiles"),
                Multiselect = true,
                Filter = LocalizationSource.GetString("Filter_PatchFiles") + "|*." + UndertaleModLib.Diff.DataFilePatch.FileExtension + "|" +
                         LocalizationSource.GetString("Filter_AllFiles") + "|*"
            };
            if (patchDialog.ShowDialog(this) != true || patchDialog.FileNames.Length == 0)
            {
                return;
            }

            // Default order: MD5 chain (result of one diff feeding the base of the next),
            // then alphabetical for diffs that cannot be chained. The user can adjust it.
            List<string> orderedPatchPaths;
            try
            {
                List<UndertaleModLib.Diff.PatchChainEntry> entries =
                    UndertaleModLib.Diff.DataFilePatchChain.ReadManifests(patchDialog.FileNames);
                entries = UndertaleModLib.Diff.DataFilePatchChain.SortByChain(entries);
                if (entries.Count > 1)
                {
                    PatchOrderWindow orderWindow = new(entries) { Owner = this };
                    if (orderWindow.ShowDialog() != true || orderWindow.OrderedPaths is null)
                    {
                        return;
                    }
                    orderedPatchPaths = [.. orderWindow.OrderedPaths];
                }
                else
                {
                    orderedPatchPaths = [entries[0].Path];
                }
            }
            catch (Exception ex)
            {
                this.ShowError(string.Format(LocalizationSource.GetString("Patch_ApplyFailed"), ex.Message),
                    LocalizationSource.GetString("Patch_Title"));
                return;
            }

            OpenFileDialog baseDialog = new()
            {
                Title = LocalizationSource.GetString("Patch_SelectBaseFile"),
                Filter = DataFileFilter
            };
            if (baseDialog.ShowDialog(this) != true)
            {
                return;
            }

            SaveFileDialog outputDialog = new()
            {
                Title = LocalizationSource.GetString("Patch_SelectOutputFile"),
                DefaultExt = "win",
                Filter = DataFileFilter,
                FileName = Path.GetFileName(baseDialog.FileName)
            };
            if (outputDialog.ShowDialog(this) != true)
            {
                return;
            }

            bool deleteRemoved = this.ShowQuestion(LocalizationSource.GetString("Patch_DeleteRemovedQuestion"),
                MessageBoxImage.Question, LocalizationSource.GetString("Patch_Title")) == MessageBoxResult.Yes;

            string basePath = baseDialog.FileName;
            string outputPath = outputDialog.FileName;

            LoaderDialog loader = new(LocalizationSource.GetString("Patch_Title"),
                LocalizationSource.GetString("Patch_Loading"))
            {
                Owner = this,
                PreventClose = true
            };
            IProgress<string> progress = new Progress<string>(loader.ReportProgress);

            UndertaleModLib.Diff.DataFilePatchApplyResult applyResult = null;
            List<string> warnings = [];
            Exception error = null;

            Task task = Task.Run(() =>
            {
                UndertaleData baseData = null;
                try
                {
                    using (FileStream stream = new(basePath, FileMode.Open, FileAccess.Read))
                    {
                        baseData = UndertaleIO.Read(stream, (warning, isImportant) =>
                        {
                            lock (warnings)
                                warnings.Add(warning);
                        }, _ => { });
                    }

                    try
                    {
                        progress.Report(LocalizationSource.GetString("Patch_Applying"));
                        applyResult = UndertaleModLib.Diff.DataFilePatchChain.ApplyMany(baseData,
                            orderedPatchPaths,
                            new UndertaleModLib.Diff.DataFilePatchApplyOptions
                            {
                                DeleteRemoved = deleteRemoved,
                                BaseDataDirectory = Path.GetDirectoryName(basePath),
                                BaseFilePath = basePath,
                                OutputDirectory = Path.GetDirectoryName(outputPath),
                                MainThreadAction = MainThreadAction,
                            },
                            progress);

                        progress.Report(LocalizationSource.GetString("Patch_SavingOutput"));
                        using FileStream outputStream = new(outputPath, FileMode.Create, FileAccess.Write);
                        UndertaleIO.Write(outputStream, baseData);
                    }
                    finally
                    {
                        baseData.Dispose();
                    }
                }
                catch (Exception ex)
                {
                    error = ex;
                }
            });

            loader.ShowDialog();
            await task;

            if (error is not null)
            {
                this.ShowError(string.Format(LocalizationSource.GetString("Patch_ApplyFailed"), error.Message),
                    LocalizationSource.GetString("Patch_Title"));
                return;
            }

            string summary = string.Format(LocalizationSource.GetString("Patch_ApplyDone"),
                applyResult.ImportedCount, applyResult.OverwrittenCount, applyResult.DeletedCount,
                applyResult.VerifiedCount, applyResult.MismatchedCount, applyResult.UnsupportedCount);

            List<string> details = [];
            details.AddRange(applyResult.StepSummaries);
            details.AddRange(applyResult.Unsupported);
            details.AddRange(applyResult.BaseDriftWarnings);
            details.AddRange(applyResult.Warnings);
            details.AddRange(applyResult.Errors);
            lock (warnings)
                details.AddRange(warnings);
            foreach (string file in applyResult.ExtraOutputFiles)
            {
                details.Add(file);
            }

            if (File.Exists(outputPath))
            {
                using FileStream outputStream = new(outputPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                string outputMd5 = Convert.ToHexString(System.Security.Cryptography.MD5.HashData(outputStream)).ToLowerInvariant();
                details.Add(applyResult.ExpectedResultMd5 is null
                    ? string.Format(LocalizationSource.GetString("Patch_OutputMd5"), outputMd5)
                    : string.Format(LocalizationSource.GetString("Patch_OutputMd5Expected"), outputMd5, applyResult.ExpectedResultMd5));
            }
            if (details.Count > 0)
            {
                const int maxDetails = 20;
                summary += Environment.NewLine + Environment.NewLine +
                           string.Join(Environment.NewLine, details.Take(maxDetails));
                if (details.Count > maxDetails)
                {
                    summary += Environment.NewLine + "...";
                }
            }

            this.ShowMessage(summary, LocalizationSource.GetString("Patch_Title"));
        }

        private void Command_CloseProject(object sender, ExecutedRoutedEventArgs e)
        {
            if (Data is null || FilePath is null)
            {
                // No data set; this should be impossible, but abort if this does occur
                return;
            }
            if (Project is null)
            {
                // No project set; this should also be impossible
                return;
            }

            // Ensure user really wants to do this
            if (Project is not null && Project.HasUnexportedAssets)
            {
                MessageBoxResult result = this.ShowQuestionWithCancel(LocalizationSource.GetString("Msg_UnexportedAssetsCloseProject"));

                if (result != MessageBoxResult.Yes)
                {
                    return;
                }
            }

            UnloadProject();
            UpdateObjectLabel(Selected);
            SetUMTConsoleText(LocalizationSource.GetString("Msg_ProjectClosed"));
        }
    }

    public class GeneralInfoEditor
    {
        public UndertaleGeneralInfo GeneralInfo { get; private set; }
        public UndertaleOptions Options { get; private set; }
        public UndertaleLanguage Language { get; private set; }

        public GeneralInfoEditor(UndertaleGeneralInfo generalInfo, UndertaleOptions options, UndertaleLanguage language)
        {
            this.GeneralInfo = generalInfo;
            this.Options = options;
            this.Language = language;
        }
    }

    public class GlobalInitEditor
    {
        public IList<UndertaleGlobalInit> GlobalInits { get; private set; }

        public GlobalInitEditor(IList<UndertaleGlobalInit> globalInits)
        {
            this.GlobalInits = globalInits;
        }
    }

    public class GameEndEditor
    {
        public IList<UndertaleGlobalInit> GameEnds { get; private set; }

        public GameEndEditor(IList<UndertaleGlobalInit> GameEnds)
        {
            this.GameEnds = GameEnds;
        }
    }

    public class DescriptionView
    {
        public string Heading { get; private set; }
        public string Description { get; private set; }

        public DescriptionView(string heading, string description)
        {
            Heading = heading;
            Description = description;
        }
    }
}

#pragma warning restore CA1416 // Validate platform compatibility
