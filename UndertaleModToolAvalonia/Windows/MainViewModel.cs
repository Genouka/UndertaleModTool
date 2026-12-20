using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UndertaleModLib;
using UndertaleModLib.Diff;
using UndertaleModLib.Models;
using UndertaleModLib.Project;
using UndertaleModLib.Util;
using UndertaleModRunner;
using UndertaleModTool.Localization;

namespace UndertaleModToolAvalonia;

public partial class MainViewModel : ObservableObject
{
    // Set this when testing.
    public IView? View;

    // Services
    public readonly IServiceProvider ServiceProvider;

    /// <summary>Error messages to be displayed after the view has been loaded.</summary>
    public List<string> LazyErrorMessages = [];

    // Settings
    [ObservableProperty]
    public partial SettingsFile Settings { get; set; } = new();

    // Scripting
    public Scripting Scripting = null!;

    // Window
    public string Title => $"UndertaleModToolAvalonia by luizzeroxis by Genouka - v" +
        (App.VersionString) +
        $"{(Project?.Name is not null ? " - " + Project.Name : "")}" +
        $"{(Data?.GeneralInfo is not null ? " - " + Data.GeneralInfo.ToString() : "")}" +
        $"{(DataPath is not null ? " [" + DataPath + "]" : "")}";

    [ObservableProperty]
    public partial WindowState WindowState { get; set; } = WindowState.Maximized;

    [ObservableProperty]
    public partial bool IsEnabled { get; set; } = true;

    /// <summary>
    /// True while the asynchronous startup work (settings, custom styles, localization, welcome
    /// tab) is running. The main view overlays a progress indicator while this is set.
    /// </summary>
    [ObservableProperty]
    public partial bool IsLoading { get; set; } = true;

    // Data
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title))]
    [NotifyPropertyChangedFor(nameof(ProjectActive))]
    public partial UndertaleData? Data { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title))]
    [NotifyPropertyChangedFor(nameof(ProjectActive))]
    public partial string? DataPath { get; set; }

    [ObservableProperty]
    public partial (uint Major, uint Minor, uint Release, uint Build) DataVersion { get; set; }

    Dictionary<int, UndertaleData> audioGroupDataList = [];

    IStorageFolder? lastDataLocation;

    // Project
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title))]
    [NotifyPropertyChangedFor(nameof(ProjectActive))]
    public partial ProjectContext? Project { get; set; }

    /// <summary>Whether a project is currently usable (a data file is loaded and a project is set),
    /// used to enable/disable project menu items like the WPF version does.</summary>
    public bool ProjectActive => Project is not null && Data is not null && DataPath is not null;

    // Periodic auto-save of the open project's pending assets; null when no project is open or
    // auto-save is disabled (and temporarily during a whole-data-file save).
    ProjectAutoSaver? _projectAutoSaver;

    // Left panel
    public DataExplorerViewModel DataExplorer { get; set; }

    [ObservableProperty]
    public partial string FilterText { get; set; } = "";

    [ObservableProperty]
    public partial bool IsSorted { get; set; } = false;

    // Tabs
    public TabsViewModel Tabs { get; set; }

    [ObservableProperty]
    public partial bool TabIsMarkedForExport { get; set; } = false;

    [ObservableProperty]
    public partial bool TabCanMarkedForExport { get; set; } = false;

    [ObservableProperty]
    public partial string TabSelectedResourceIdString { get; set; } = "None";

    /// <summary>Owns the embedded Butterscotch session and its debug tool windows.</summary>
    public ButterscotchDebugService Butterscotch { get; }

    /// <summary>Whether the "Run/Debug with Butterscotch" menu entries are shown.</summary>
    [ObservableProperty]
    public partial bool ShowButterscotchMenu { get; set; }

    // Command text box
    [ObservableProperty]
    public partial string CommandTextBoxText { get; set; } = "";

    // Image cache
    public ImageCache ImageCache = new();

    // Internal clipboard
    public object? InternalClipboard = null;

    public MainViewModel(IServiceProvider serviceProvider)
    {
        ServiceProvider = serviceProvider;

        Scripting = new(this);

        AudioPlayer.Init(
            f => Dispatcher.UIThread.Post(f),
            // Audio failures (SDL init, decode, playback) are reported as a message dialog
            // instead of escaping the async void play handlers and crashing the app.
            // Fire-and-forget: this callback already runs on the UI thread (posted by
            // AudioPlayer.ReportError), and blocking it here would need nested message loops,
            // which the Android dispatcher does not support.
            message => _ = View?.MessageDialog(
                $"{LocalizationSource.GetString("Msg_FailedPlayAudio")}\n{message}",
                title: LocalizationSource.GetString("Msg_AudioFailure")));

        DataExplorer = new(this);
        Tabs = new(this);
        Butterscotch = new(this);
    }

    Task? initializationTask;

    /// <summary>
    /// Runs the startup work that does not need to block window creation: settings and custom
    /// styles are read off the UI thread, then applied here; the scripting engine is already
    /// available from the constructor so API clients can run scripts while the UI is loading.
    /// Idempotent; the main view and <see cref="OnLoadedAsync"/> both await this.
    /// </summary>
    public Task InitializeAsync()
        => initializationTask ??= InitializeCoreAsync();

    async Task InitializeCoreAsync()
    {
        IsLoading = true;
        IsEnabled = false;

        try
        {
            (SettingsFile settings, Exception? settingsEx) = await SettingsFile.LoadAsync();
            Settings = settings;
            ShowButterscotchMenu = settings.ShowButterscotchDebug;

            if (settingsEx is not null)
            {
                LazyErrorMessages.Add($"{LocalizationSource.GetString("Msg_ErrorSettingsLoading")}\n{settingsEx.Message}\n{LocalizationSource.GetString("Msg_DefaultSettingsLoaded")}");
            }

            Settings.ApplyTheme();
            WindowState = Settings.StartMaximized ? WindowState.Maximized : WindowState.Normal;

            Exception? stylesEx = await SettingsFile.LoadStylesAsync();
            if (stylesEx is not null)
            {
                LazyErrorMessages.Add($"{LocalizationSource.GetString("Msg_ErrorStylesLoading")}\n{stylesEx.Message}");
            }

            if (!string.IsNullOrEmpty(Settings.Language))
                LocalizationSource.Instance.CurrentCulture = new System.Globalization.CultureInfo(Settings.Language);

            // Localized script names depend on the culture, so rebuild the Scripts menu
            // (a no-op when the menu bar has not attached yet; it catches up via ScriptsVersion).
            BuiltInScripts.NotifyScriptsChanged();

            await TabOpen(new DescriptionViewModel(
                LocalizationSource.GetString("Main_WelcomeHeading"),
                LocalizationSource.GetString("Main_WelcomeDescription")));
        }
        catch (Exception ex)
        {
            LazyErrorMessages.Add(string.Format(LocalizationSource.GetString("Msg_LoadError"), ex.Message));
        }
        finally
        {
            IsEnabled = true;
            IsLoading = false;
        }
    }

    /// <summary>
    /// Guards the one-time startup work in <see cref="OnLoadedAsync"/>. Single-window platforms
    /// (Android) move the main view in and out of the visual tree every time a modal dialog opens
    /// or closes, which re-fires Avalonia's <c>Loaded</c> event and would otherwise re-run the
    /// startup checks (e.g. the automatic update check) on every dialog dismissal.
    /// </summary>
    bool onLoadedRan = false;

    public async Task OnLoadedAsync()
    {
        if (onLoadedRan)
            return;
        onLoadedRan = true;

        try
        {
            // Settings/styles/localization are loaded asynchronously so the window can be shown
            // (with IsLoading=true) before touching the filesystem or parsing Styles.xaml.
            await InitializeAsync();

            foreach (string message in LazyErrorMessages)
            {
                await View!.MessageDialog(message);
            }
            LazyErrorMessages.Clear();

            // Storage access first: on Android 10 the answer decides whether the user has to be walked
            // through the preinstall APK flow, and asking before the update check keeps the two dialogs
            // from stacking on top of each other.
            await CheckStorageAccessAsync();

            CheckForUpdatesAutomatically();

            if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                if (desktop.Args?.Length >= 1)
                {
                    try
                    {
                        using FileStream stream = File.OpenRead(desktop.Args[0]);
                        string dataPath = stream.Name;
                        if (await LoadData(stream, dataPath))
                        {
                            DataPath = dataPath;
                        }
                    }
                    catch (SystemException e)
                    {
                        await View!.MessageDialog(string.Format(LocalizationSource.GetString("Msg_ErrorOpeningDataFileArgument"), e.Message));
                    }
                }
            }

            // Android "open with"/share intents: the path may have been resolved before the UI was
            // ready (cold start), in which case it waits in the platform bridge and is delivered as
            // soon as this subscription is installed. Warm starts arrive through the same handler.
            AttachPlatformIncomingFiles();
        }
        catch (Exception e)
        {
            // This runs from a Loaded event handler; an escaping exception would crash the app.
            if (View is { } view)
            {
                await view.MessageDialog(string.Format(LocalizationSource.GetString("Msg_LoadError"), e.Message));
            }
            else
            {
                Debug.WriteLine(e);
            }
        }
    }

    /// <summary>
    /// Opens a data file the operating system handed to the app (Android "open with"/share sheet).
    /// The path has already been resolved into a readable local file by the platform code; this is
    /// the same flow as <see cref="OpenDroppedFiles"/> so an already open data file is not thrown
    /// away without asking. Load failures keep their existing dialog treatment and never escape.
    /// </summary>
    async Task OpenIncomingFileAsync(string path)
    {
        // Only one incoming file may be opened at a time: two intents delivered in quick
        // succession would otherwise interleave the save prompt and CloseData/LoadData.
        await incomingFileGate.WaitAsync();
        try
        {
            if (!await AskFileSave(LocalizationSource.GetString("Msg_SaveDataFileBeforeOpeningNew")))
                return;

            CloseData();

            using FileStream stream = File.OpenRead(path);
            if (await LoadData(stream, path))
                DataPath = path;
        }
        catch (Exception e)
        {
            if (View is { } view)
            {
                await view.MessageDialog(string.Format(LocalizationSource.GetString("Msg_ErrorOpeningDataFile"), e.Message));
            }
            else
            {
                Debug.WriteLine(e);
            }
        }
        finally
        {
            incomingFileGate.Release();
        }
    }

    /// <summary>Serializes incoming file opens; see <see cref="OpenIncomingFileAsync"/>.</summary>
    readonly SemaphoreSlim incomingFileGate = new(1, 1);

    bool platformIncomingFileAttached;

    /// <summary>
    /// Subscribes to files the platform hands to the app. Idempotent; the platform bridge also
    /// delivers whatever arrived before this call (cold start from an intent).
    /// </summary>
    public void AttachPlatformIncomingFiles()
    {
        if (platformIncomingFileAttached)
            return;
        platformIncomingFileAttached = true;
        PlatformIncomingFile.Attach(OnPlatformIncomingFile, OnPlatformIncomingFileError);
    }

    /// <summary>Drops the platform subscription when the app shuts down.</summary>
    public void DetachPlatformIncomingFiles()
    {
        if (!platformIncomingFileAttached)
            return;
        platformIncomingFileAttached = false;
        PlatformIncomingFile.Detach();
    }

    /// <summary>
    /// Platform bridge callback: called from the platform's worker thread (the file copy runs off
    /// the UI thread), so the UI-bound load is marshalled to the dispatcher.
    /// </summary>
    void OnPlatformIncomingFile(string path)
    {
        Dispatcher.UIThread.Post(() => _ = OpenIncomingFileAsync(path));
    }

    void OnPlatformIncomingFileError(string message)
    {
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                if (View is { } view)
                    await view.MessageDialog(string.Format(LocalizationSource.GetString("Msg_ErrorOpeningDataFile"), message));
            }
            catch (Exception e)
            {
                Debug.WriteLine(e);
            }
        });
    }

    [RelayCommand]
    public async Task OpenDroppedFiles(IEnumerable<IStorageItem>? files)
    {
        if (files is null)
            return;

        var list = files.ToList();
        if (list.Count != 1)
            return;

        if (list[0] is not IStorageFile file)
            return;

        if (!await AskFileSave(LocalizationSource.GetString("Msg_SaveDataFileBeforeOpeningNew")))
            return;

        CloseData();

        using Stream stream = await file.OpenReadAsync();

        string? droppedPath = file.TryGetLocalPath();
        if (await LoadData(stream, droppedPath))
        {
            DataPath = droppedPath;
            lastDataLocation = await file.GetParentAsync();
        }
    }

    partial void OnDataChanged(UndertaleData? value)
    {
        if (Data is not null)
        {
            if (Data.GeneralInfo is not null)
                Data.GeneralInfo.PropertyChanged += DataGeneralInfoChangedHandler;

            Data.ToolInfo.InstanceIdPrefix = () => Settings.InstanceIdPrefix;
            Data.ToolInfo.DecompilerSettings = Settings.DecompileSettings;
        }

        UpdateVersion();

        DataExplorer.UpdateFromData();

        if (Data is not null)
        {
            DataExplorer.OnExpandItemOnTree?.Invoke(DataExplorer.TreeDataGridData[0]);
        }
    }

    partial void OnFilterTextChanged(string value)
    {
        DataExplorer.SetFilter();
    }

    partial void OnIsSortedChanged(bool value)
    {
        DataExplorer.SetSort();
    }

    /// <summary>Ask if user wants to save the current file before continuing.
    /// Returns true if either it saved successfully, or if the user didn't want to save, or if there is no file loaded.</summary>
    public async Task<bool> AskFileSave(string message)
    {
        if (Data is null)
            return true;

        var result = await View!.MessageDialog(message, buttons: MessageWindow.Buttons.YesNoCancel);
        if (result == MessageWindow.Result.Yes)
        {
            if (await FileSaveTask())
            {
                return true;
            }
        }
        else if (result == MessageWindow.Result.No)
        {
            return true;
        }

        return false;
    }

    /// <summary>Ask if user wants to save the current project before continuing.
    /// Returns true if either it saved successfully, or if the user didn't want to save, or if there is no project loaded, or if the project has no unexported assets.</summary>
    public async Task<bool> AskProjectSave(string message)
    {
        if (Project is null || !Project.HasUnexportedAssets)
            return true;

        var result = await View!.MessageDialog(message, buttons: MessageWindow.Buttons.YesNoCancel);
        if (result == MessageWindow.Result.Yes)
        {
            if (await ProjectSaveTask())
            {
                return true;
            }
        }
        else if (result == MessageWindow.Result.No)
        {
            return true;
        }

        return false;
    }

    public void NewData()
    {
        CloseData();

        Data = UndertaleData.CreateNew();
        DataPath = null;
    }

    public async Task<bool> LoadData(Stream stream, string? dataPath = null)
    {
        IsEnabled = false;

        ILoaderWindow w = View!.LoaderOpen();
        w.SetText(LocalizationSource.GetString("Msg_OpeningDataFile"));

        try
        {
            List<string> warnings = [];
            bool hadImportantWarnings = false;

            UndertaleData data = await Task.Run(() => UndertaleIO.Read(stream,
                (string warning, bool isImportant) =>
                {
                    warnings.Add(warning);
                    if (isImportant)
                    {
                        hadImportantWarnings = true;
                    }
                },
                (string message) =>
                {
                    Dispatcher.UIThread.Post(() => w.SetText(LocalizationSource.GetString("Msg_OpeningDataFile") + " " + message));
                })
            );

            if (warnings.Count > 0)
            {
                w.EnsureShown();
await View!.MessageDialog(LocalizationSource.GetString("Msg_WarningsOccurred") + "\n\n" +
            $"{(hadImportantWarnings ? LocalizationSource.GetString("Msg_DataLossLikely") + "\n" : "")}" +
                    $"{String.Join("\n", warnings)}");
            }

            // TODO: Add other checks for possible stuff.

            string? qmdError = null;
            if (!string.IsNullOrWhiteSpace(dataPath))
                UndertaleModLib.Qmd.QmdSidecar.TryLoad(data, dataPath, out qmdError);

            Data = data;

            if (qmdError is not null)
            {
                w.EnsureShown();
                await View!.MessageDialog("Failed to load QMD sidecar.\n\n" + qmdError);
            }

            return true;
        }
        catch (Exception e)
        {
            w.EnsureShown();
            await View!.MessageDialog(string.Format(LocalizationSource.GetString("Msg_ErrorOpeningDataFile"), e.Message));

            return false;
        }
        finally
        {
            IsEnabled = true;
            w.Close();
        }
    }

    public UndertaleData? GetAudioGroupData(int audioGroupId)
    {
        if (audioGroupDataList.TryGetValue(audioGroupId, out UndertaleData? value))
        {
            return value;
        }

        return LoadAudioGroupData(audioGroupId);
    }

    public UndertaleData? LoadAudioGroupData(int audioGroupId)
    {
        if (Data is null)
            return null;

        if (audioGroupId >= Data.AudioGroups.Count)
            return null;

        UndertaleAudioGroup audioGroup = Data.AudioGroups[audioGroupId];

        string relativePath = audioGroup.Path?.Content ?? $"audiogroup{audioGroupId}.dat";

        string path = Paths.JoinVerifyWithinDirectory(Path.GetDirectoryName(DataPath), relativePath);

        if (File.Exists(path))
        {
            try
            {
                using FileStream stream = File.OpenRead(path);

                UndertaleData audioGroupData = UndertaleIO.Read(stream,
                    (string warning, bool isImportant) =>
                    {
                        //warnings.Add(warning);
                        if (isImportant)
                        {
                            //hadImportantWarnings = true;
                        }
                    },
                    (string message) =>
                    {
                        //Dispatcher.UIThread.Post(() => w.SetText($"Opening data file... {message}"));
                    }
                );

                audioGroupDataList[audioGroupId] = audioGroupData;
                return audioGroupData;
            }
            catch (Exception)
            {
                return null;
            }
        }

        return null;
    }

    public void UnloadAudioGroupData(int audioGroupId)
    {
        audioGroupDataList.Remove(audioGroupId);
    }

    public async Task<bool> SaveData(Stream stream)
    {
        IsEnabled = false;

        ILoaderWindow w = View!.LoaderOpen();
        w.SetText(LocalizationSource.GetString("Msg_SavingDataFile"));

        // Pause the periodic project auto-save while the data file itself is being written (which
        // may also recompile all code sources); it is restarted on the way out.
        StopProjectAutoSaver();

        try
        {
            // Recompile all code sources before saving, if requested and a project is open (mirrors the WPF version)
            if (Settings.RecompileAllCodeSourcesOnProjectSave && Project is not null)
            {
                try
                {
                    await Task.Run(() => Project.RecompileAllCodeSources(Settings.EnableQmSugar));
                }
                catch (ProjectException e)
                {
                    w.EnsureShown();
                    await View!.MessageDialog(e.Message, title: LocalizationSource.GetString("Msg_RecompileError"));
                    return false;
                }
                catch (Exception e)
                {
                    w.EnsureShown();
                    await View!.MessageDialog(string.Format(LocalizationSource.GetString("Msg_RecompileErrorDetail"), e.Message),
                        title: LocalizationSource.GetString("Msg_RecompileError"));
                    return false;
                }
            }

            await Task.Run(() => UndertaleIO.Write(stream, Data, message =>
            {
                Dispatcher.UIThread.Post(() => w.SetText(LocalizationSource.GetString("Msg_SavingDataFile") + " " + message));
            }));

            return true;
        }
        catch (ProjectException e)
        {
            w.EnsureShown();
            await View!.MessageDialog(string.Format(LocalizationSource.GetString("Msg_RecompileError"), e.Message));
        }
        catch (Exception e)
        {
            w.EnsureShown();
            await View!.MessageDialog(LocalizationSource.GetString("Msg_ErrorSavingDataFile") + "\n" + e.Message);
        }
        finally
        {
            IsEnabled = true;
            w.Close();
            StartProjectAutoSaver();
        }

        return false;
    }

    public void CloseData()
    {
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            foreach (var window in desktop.Windows.ToList())
            {
                if (window is SearchInCodeWindow or FindReferencesWindow or ProjectAssetsWindow or DataFileCompareWindow)
                {
                    window.Close();
                }
            }
        }

        // The session runs the data file being closed; the game view (if any) goes away with
        // its tab below, so stop before the tab content is detached.
        Butterscotch.Stop();

        Tabs.TabCloseAllWithoutSaving();

        UndertaleCodeViewModel.ResetLocalizationData();

        ClearProject();

        Data = null;
        DataPath = null;

        audioGroupDataList.Clear();
    }

    public void UpdateVersion()
    {
        DataVersion = Data is not null && Data.GeneralInfo is not null ? (Data.GeneralInfo.Major, Data.GeneralInfo.Minor, Data.GeneralInfo.Release, Data.GeneralInfo.Build) : default;
    }

    void DataGeneralInfoChangedHandler(object? sender, PropertyChangedEventArgs e)
    {
        if (Data is not null && e.PropertyName is
            nameof(UndertaleGeneralInfo.Major) or nameof(UndertaleGeneralInfo.Minor) or
            nameof(UndertaleGeneralInfo.Release) or nameof(UndertaleGeneralInfo.Build))
        {
            UpdateVersion();
        }
    }

    // Menus
    public async void FileNew()
    {
        if (await AskProjectSave(LocalizationSource.GetString("Msg_SaveProjectBeforeClosing"))
            && await AskFileSave(LocalizationSource.GetString("Msg_SaveBeforeCreatingNew")))
        {
            NewData();
        }
    }

    public async void FileOpen()
    {
        if (!await AskProjectSave(LocalizationSource.GetString("Msg_SaveProjectBeforeClosing")))
            return;
        if (!await AskFileSave(LocalizationSource.GetString("Msg_SaveDataFileBeforeOpeningNew")))
            return;

        var files = await View!.OpenFileDialog(new FilePickerOpenOptions()
        {
            Title = LocalizationSource.GetString("Msg_OpenDataFile"),
            FileTypeFilter = FilePickerFileTypes.Data,
            SuggestedStartLocation = lastDataLocation,
        });

        if (files.Count != 1)
            return;

        CloseData();

        using Stream stream = await files[0].OpenReadAsync();

        string? openPath = files[0].TryGetLocalPath();
        if (await LoadData(stream, openPath))
        {
            DataPath = openPath;
            lastDataLocation = await files[0].GetParentAsync();
        }
    }

    public async void FileSave()
    {
        await FileSaveTask();
    }

    public async Task<bool> FileSaveTask()
    {
        if (Data is null)
            return false;

        if (!await Tabs.TabSaveAll())
            return false;

        if (Project is not null)
        {
            bool saveInProjectDestination = true;

            if (!Settings.AlwaysSaveDataInProjectDestination)
            {
                var result = await View!.MessageDialog(LocalizationSource.GetString("Msg_SaveToProjectDataFileQuestion"), buttons: MessageWindow.Buttons.YesNoCancel);
                if (result == MessageWindow.Result.Yes)
                {
                    saveInProjectDestination = true;
                }
                else if (result == MessageWindow.Result.No)
                {
                    // If pressed No, continue saving as if there's no project.
                    saveInProjectDestination = false;
                }
                else
                {
                    return false;
                }
            }

            if (saveInProjectDestination)
            {
                if (!await SaveDataToFilePath(Project.SaveDataPath, useTempFile: false))
                {
                    return false;
                }
                DataPath = Project.SaveDataPath;
                return true;
            }
        }

        IStorageFile? file = await View!.SaveFileDialog(new FilePickerSaveOptions()
        {
            Title = LocalizationSource.GetString("Msg_SaveDataFileTitle"),
            FileTypeChoices = FilePickerFileTypes.Data,
            SuggestedFileName = Path.GetFileName(DataPath),
            SuggestedStartLocation = lastDataLocation,
        });

        if (file is null)
            return false;

        string? path = file.TryGetLocalPath();

        try
        {
            if (path is null)
            {
                // Android SAF ��������ܲ�֧���������(���� Seek),�� UndertaleWriter ����
                // Position/Seek���Ȱ�����д�뻺�������ʱ�ļ�(�� Seek),��˳�򿽱�����ѡ�ļ���
                string tempFilePath = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".tmp");
                try
                {
                    using (FileStream tempStream = File.Open(tempFilePath, FileMode.CreateNew, FileAccess.ReadWrite))
                    {
                        if (!await SaveData(tempStream))
                        {
                            return false;
                        }
                        tempStream.Flush(flushToDisk: true);
                        tempStream.Position = 0;

                        using Stream destStream = await file.OpenWriteAsync();
                        await tempStream.CopyToAsync(destStream);
                        await destStream.FlushAsync();
                    }

                    lastDataLocation = await file.GetParentAsync();
                    return true;
                }
                finally
                {
                    File.Delete(tempFilePath);
                }
            }

            if (await SaveDataToFilePath(path, useTempFile: true))
            {
                DataPath = path;
                lastDataLocation = await file.GetParentAsync();
                return true;
            }
        }
        catch (IOException ex)
        {
            await View!.MessageDialog(LocalizationSource.GetString("Msg_ErrorSavingDataFile") + "\n" + ex.Message);
        }

        return false;
    }

    async Task<bool> SaveDataToFilePath(string filePath, bool useTempFile = true)
    {
        bool writeFileCreated = false;

        string tempPath = filePath + "temp";
        string writeFilePath = useTempFile ? tempPath : filePath;
        var writeFileMode = useTempFile ? FileMode.CreateNew : FileMode.Create;

        try
        {
            using (FileStream stream = File.Open(writeFilePath, writeFileMode, FileAccess.Write))
            {
                writeFileCreated = true;
                await SaveData(stream);

                if (useTempFile)
                {
                    stream.Flush(flushToDisk: true);
                }
            }

            if (useTempFile)
            {
                File.Move(tempPath, filePath, overwrite: true);
            }
        }
        catch (IOException ex)
        {
            // Delete file only if it was created right now, not if it was pre-existing.
            if (writeFileCreated)
            {
                File.Delete(tempPath);
            }
            await View!.MessageDialog(LocalizationSource.GetString("Msg_ErrorSavingDataFile") + "\n" + ex.Message);
            return false;
        }

        try
        {
            if (Data is not null)
                UndertaleModLib.Qmd.QmdSidecar.Save(Data, filePath, Settings?.EnableQmSugar);
        }
        catch (Exception ex)
        {
            await View!.MessageDialog("Failed to save QMD sidecar.\n\n" + ex.Message);
        }

        return true;
    }

    public async void FileClose()
    {
        if (!await AskProjectSave(LocalizationSource.GetString("Msg_SaveProjectBeforeClosing")))
            return;
        if (!await AskFileSave(LocalizationSource.GetString("Msg_SaveDataFileBeforeClosing")))
            return;

        CloseData();
    }

    public async void FileTempRun()
    {
        // TODO: Ideally, if the project system is being used, this would actually not use a temp file, but instead just save it to the destination file.
        if (Data is null)
            return;

        string? runnerName = Data.GeneralInfo?.FileName?.Content;
        if (runnerName is null)
        {
            await View!.MessageDialog(LocalizationSource.GetString("Msg_FileNameNotSet"));
            return;
        }

        if (DataPath is null)
            return;

        // Save to temp

        string localAppData = Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "UndertaleModToolAvalonia");
        Directory.CreateDirectory(localAppData);

        string tempFileName = Path.Join(localAppData, "TempRun");

        if (!await SaveDataToFilePath(tempFileName, useTempFile: false))
        {
            return;
        }

        string? runnerPath;

        if (Project is not null)
        {
            runnerPath = Paths.TryJoinVerifyWithinDirectory(Project.SaveDirectory, $"{runnerName}.exe");
        }
        else
        {
            runnerPath = Paths.TryJoinVerifyWithinDirectory(Path.GetDirectoryName(DataPath), $"{runnerName}.exe");
        }

        if (runnerPath is null || !File.Exists(runnerPath))
        {
            await View!.MessageDialog($"{LocalizationSource.GetString("Msg_InvalidRunner")} ({runnerPath})");
            return;
        }

        StartRunnerProcess(runnerPath, dataPath: tempFileName, workingDirectory: Path.GetDirectoryName(DataPath));
    }

    public async void FileRun()
    {
        if (Data is null)
            return;

        string? runnerName = Data.GeneralInfo?.FileName?.Content;
        if (runnerName is null)
        {
            await View!.MessageDialog(LocalizationSource.GetString("Msg_FileNameNotSet"));
            return;
        }

        string question = $"{LocalizationSource.GetString("Msg_SaveBeforeRun")} {(DataPath is null
            ? LocalizationSource.GetString("Msg_ItMustBeSavedBeforeRunning")
            : string.Format(LocalizationSource.GetString("Msg_DataFileAtLastLocation"), DataPath))}";

        if (!await AskFileSave(question))
            return;

        if (DataPath is null)
            return;

        string? runnerPath;

        if (Project is not null)
        {
            runnerPath = Paths.TryJoinVerifyWithinDirectory(Project.SaveDirectory, $"{runnerName}.exe");
        }
        else
        {
            runnerPath = Paths.TryJoinVerifyWithinDirectory(Path.GetDirectoryName(DataPath), $"{runnerName}.exe");
        }

        if (runnerPath is null || !File.Exists(runnerPath))
        {
            await View!.MessageDialog($"{LocalizationSource.GetString("Msg_InvalidRunner")} ({runnerPath})");
            return;
        }

        StartRunnerProcess(runnerPath);
    }

    public async void FileRunWithOther()
    {
        if (Data is null)
            return;

        string question = $"{LocalizationSource.GetString("Msg_SaveBeforeRun")} {(DataPath is null
            ? LocalizationSource.GetString("Msg_ItMustBeSavedBeforeRunning")
            : string.Format(LocalizationSource.GetString("Msg_DataFileAtLastLocation"), DataPath))}";

        if (!await AskFileSave(question))
            return;

        if (DataPath is null)
            return;

        var files = await View!.OpenFileDialog(new FilePickerOpenOptions()
        {
            Title = LocalizationSource.GetString("Msg_OpenRunner"),
            FileTypeFilter = FilePickerFileTypes.All,
        });

        if (files.Count != 1)
            return;

        string runnerPath = files[0].TryGetLocalPath() ?? string.Empty;
        if (runnerPath == string.Empty)
            return;

        if (!File.Exists(DataPath))
            return;

        StartRunnerProcess(runnerPath);
    }

    void StartRunnerProcess(string runnerPath, string? dataPath = null, string? workingDirectory = null)
    {
        dataPath ??= DataPath;
        workingDirectory ??= Path.GetDirectoryName(dataPath);

        // "launcher" allows game_change data files to still access files above the data path.
        Process.Start(new ProcessStartInfo(runnerPath, $"-game \"{dataPath}\" launcher") { WorkingDirectory = workingDirectory });
    }

    Process? externalButterscotchProcess;

    /// <summary>Opens the Butterscotch log window (File menu; the in-tab debug bar has its own button).</summary>
    public void ShowButterscotchLog()
    {
        if (View is Control view)
            Butterscotch.ShowLogWindow(view);
    }

    /// <summary>
    /// "Run/Debug with Butterscotch": saves the data file, then either starts the embedded
    /// bsdbg session (debugging) or launches a standalone runner of the configured architecture.
    /// </summary>
    public async void StartButterscotchSession(bool stopOnEntry)
    {
        if (Data is null)
            return;

        string question = $"{LocalizationSource.GetString("Msg_SaveBeforeRun")} {(DataPath is null
            ? LocalizationSource.GetString("Msg_ItMustBeSavedBeforeRunning")
            : string.Format(LocalizationSource.GetString("Msg_DataFileAtLastLocation"), DataPath))}";

        if (!await AskFileSave(question))
            return;

        ButterscotchArchitecture architecture = Settings.ButterscotchArchitecture;
        if (architecture == ButterscotchArchitecture.Auto && !OperatingSystem.IsWindows())
            architecture = ButterscotchArchitecture.InProcess;
        string? dataPath = Project?.SaveDataPath ?? DataPath;
        if (string.IsNullOrEmpty(dataPath) || !File.Exists(dataPath))
        {
            await View!.MessageDialog(LocalizationSource.GetString("Msg_ButterscotchSaveBeforeRun"));
            return;
        }

        // Windows desktop runs the game and debugger in a separate host. This is
        // also what lets a 64-bit app debug 32-bit games.
        if (OperatingSystem.IsWindows() && architecture != ButterscotchArchitecture.InProcess &&
            ButterscotchSurfaceHost.Factory is null)
        {
            ButterscotchArchitecture effective = ButterscotchHost.ResolveArchitecture(architecture, dataPath);
            if (!ButterscotchHost.TryResolveExecutable(effective, Settings.ButterscotchExecutablePath,
                                                       out string hostPath, out string hostError))
            {
                await View!.MessageDialog(hostError);
                return;
            }

            if (Butterscotch.StartRemote(dataPath, stopOnEntry, effective, hostPath))
            {
                Butterscotch.Log($"Started out-of-process {ButterscotchHost.DescribeArchitecture(effective)} " +
                                 $"Butterscotch: {hostPath}");
            }
            return;
        }

        if (!OperatingSystem.IsAndroid() && architecture != ButterscotchArchitecture.InProcess &&
            ButterscotchHost.TryResolvePosixExecutable(architecture,
                                                       Settings.ButterscotchExecutablePath,
                                                       out string posixHostPath, out _))
        {
            ButterscotchArchitecture effective = ButterscotchHost.ResolveArchitecture(architecture, dataPath);
            if (Butterscotch.StartRemoteUnix(dataPath, stopOnEntry, effective, posixHostPath))
            {
                Butterscotch.Log($"Started out-of-process {ButterscotchHost.DescribeArchitecture(effective)} " +
                                 $"Butterscotch: {posixHostPath}");
            }
            return;
        }

        if (architecture != ButterscotchArchitecture.InProcess)
        {
            if (stopOnEntry)
            {
                await View!.MessageDialog(LocalizationSource.GetString("Msg_ButterscotchExternalDebugUnsupported"));
                return;
            }

            if (externalButterscotchProcess is { HasExited: false })
            {
                await View!.MessageDialog(LocalizationSource.GetString("Msg_ButterscotchExternalAlreadyRunning"));
                return;
            }
            externalButterscotchProcess?.Dispose();
            externalButterscotchProcess = null;

            if (!ExternalButterscotch.TryStart(architecture, Settings.ButterscotchExecutablePath,
                                               dataPath, out Process process, out string error))
            {
                await View!.MessageDialog(error);
                return;
            }

            externalButterscotchProcess = process;
            Butterscotch.Log($"Started external {ExternalButterscotch.DescribeArchitecture(architecture)} Butterscotch: " +
                             $"{process.StartInfo.FileName} (pid {process.Id})");
            return;
        }

        if (!ExternalButterscotch.CanUseEmbeddedSession)
        {
            await View!.MessageDialog(LocalizationSource.GetString("Msg_ButterscotchEmbeddedUnsupported"));
            return;
        }

        // Single-window platforms have no separate game window: host the runner in a native
        // view inside the app and hand its surface to the engine.
        if (ButterscotchSurfaceHost.Factory is { } surfaceFactory)
        {
            await StartEmbeddedButterscotchInView(surfaceFactory, stopOnEntry);
            return;
        }

        Butterscotch.Start(stopOnEntry);
    }

    async Task StartEmbeddedButterscotchInView(Func<IButterscotchGameSurface?> factory, bool stopOnEntry)
    {
        IButterscotchGameSurface? surface = factory();
        if (surface is null)
        {
            await View!.MessageDialog(LocalizationSource.GetString("Msg_ButterscotchEmbeddedUnsupported"));
            return;
        }

        if (await Tabs.TabOpen(new ButterscotchGameViewModel(surface, stopOnEntry), inNewTab: true) is null)
        {
            await View!.MessageDialog("Could not open the Butterscotch game tab, so the session was not started.");
            return;
        }

        // The native view reports its surface once the platform created it; wait for it instead
        // of failing on the first frame.
        TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnReady() => ready.TrySetResult();
        surface.Ready += OnReady;
        try
        {
            if (!surface.IsReady)
                await Task.WhenAny(ready.Task, Task.Delay(TimeSpan.FromSeconds(5)));

            if (!surface.IsReady)
            {
                await View!.MessageDialog("The Butterscotch game view did not become ready, so the session was not started.");
                return;
            }

            if (ButterscotchSurfaceHost.UseRemoteHost && ButterscotchSurfaceHost.StartRemote is not null)
            {
                string? dataPath = Butterscotch.CurrentDataPath;
                if (dataPath is null || !File.Exists(dataPath))
                {
                    await View!.MessageDialog(LocalizationSource.GetString("Msg_ButterscotchSaveBeforeRun"));
                    return;
                }
                ButterscotchSurfaceHost.StartRemote(dataPath, stopOnEntry,
                                                    surface.NativeWindowHandle, surface.Kind);
            }
            else
            {
                Butterscotch.Start(Butterscotch.CurrentDataPath, stopOnEntry,
                                   surface.NativeWindowHandle, surface.Kind);
            }
        }
        finally
        {
            surface.Ready -= OnReady;
        }
    }

    public void FileClearAudioGroupCache()
    {
        audioGroupDataList.Clear();
        GC.Collect();
    }

    public async void FileSettings()
    {
        if (View is MainView mainView)
            await mainView.OpenSettingsDialog(ServiceProvider);

        // The dialog writes Settings directly (and saves on close); pick up a changed
        // Butterscotch menu visibility right away.
        ShowButterscotchMenu = Settings.ShowButterscotchDebug;
    }

    public void FileExit()
    {
        Butterscotch.Stop();

        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.Shutdown();
        }
    }

    public void ToolsSearchInCode()
    {
        if (View is MainView mainView)
            mainView.OpenSearchInCode(ServiceProvider);
    }

    public void ToolsFindReferences()
    {
        OpenFindReferences();
    }

    public async void ToolsCompareDataFiles()
    {
        if (Data is null)
        {
            await View!.MessageDialog(LocalizationSource.GetString("Compare_OpenDataFirst"));
            return;
        }

        var files = await View!.OpenFileDialog(new FilePickerOpenOptions
        {
            Title = LocalizationSource.GetString("Compare_SelectFile"),
            FileTypeFilter = FilePickerFileTypes.Data,
        });
        if (files.Count != 1)
            return;

        if (View is MainView mainView)
            mainView.OpenDataFileCompare(ServiceProvider, files[0]);
    }

    public async void ToolsInstallQmSupport()
    {
        if (Data is null)
        {
            await View!.MessageDialog(LocalizationSource.GetString("Msg_QmInstallNoData"));
            return;
        }

        int wrapperCount = UndertaleModLib.QmSupport.QmSupportInstaller.GetGmlResources().Count;
        string confirm = string.Format(LocalizationSource.GetString("Msg_QmInstallConfirm"), wrapperCount);
        if (await View!.MessageDialog(confirm,
                title: LocalizationSource.GetString("Menu_Tools_InstallQmSupport"),
                buttons: MessageWindow.Buttons.YesNo) != MessageWindow.Result.Yes)
            return;

        try
        {
            string? targetDirectory = string.IsNullOrEmpty(DataPath) ? null : Path.GetDirectoryName(DataPath);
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
                    Data, options, action => Dispatcher.UIThread.Invoke(action)));

            Data.ToolInfo.Qmd.RefreshQmInfo(Data, Settings?.EnableQmSugar);
            DataExplorer.UpdateFromData();
            string details = result.Summary;
            if (result.Messages.Count > 0)
                details += "\n" + string.Join("\n", result.Messages);
            await View!.MessageDialog(
                string.Format(LocalizationSource.GetString("Msg_QmInstallDone"), details),
                title: LocalizationSource.GetString("Menu_Tools_InstallQmSupport"));
        }
        catch (Exception ex)
        {
            await View!.MessageDialog(
                string.Format(LocalizationSource.GetString("Msg_QmInstallFailed"), ex.Message),
                title: LocalizationSource.GetString("Common_Error"));
        }
    }

    public async void ToolsApplyDataFilePatch()
    {
        var patchFiles = await View!.OpenFileDialog(new FilePickerOpenOptions
        {
            Title = LocalizationSource.GetString("Patch_SelectFiles"),
            AllowMultiple = true,
            FileTypeFilter = [FilePickerFileTypes.Patch],
        });
        if (patchFiles.Count == 0)
            return;

        List<string> orderedPatchPaths;
        try
        {
            List<string> selectedPaths = [.. patchFiles
                .Select(file => file.TryGetLocalPath())
                .Where(path => path is not null)
                .Select(path => path!)];
            if (selectedPaths.Count == 0)
                return;

            List<PatchChainEntry> entries = DataFilePatchChain.SortByChain(
                DataFilePatchChain.ReadManifests(selectedPaths));
            if (entries.Count > 1)
            {
                Window? owner = View is Control control ? WindowHost.ResolveOwner(control) : null;
                if (owner is null)
                {
                    // No interactive window (headless host): keep the default order.
                    orderedPatchPaths = [.. entries.Select(entry => entry.Path)];
                }
                else
                {
                    List<string>? ordered = await WindowHost.ShowDialog<List<string>?>(
                        owner, new PatchOrderWindow(entries));
                    if (ordered is null || ordered.Count == 0)
                        return;
                    orderedPatchPaths = ordered;
                }
            }
            else
            {
                orderedPatchPaths = [entries[0].Path];
            }
        }
        catch (Exception e)
        {
            await View!.MessageDialog(string.Format(LocalizationSource.GetString("Patch_ApplyFailed"), e.Message),
                title: LocalizationSource.GetString("Patch_Title"));
            return;
        }

        var baseFiles = await View!.OpenFileDialog(new FilePickerOpenOptions
        {
            Title = LocalizationSource.GetString("Patch_SelectBaseFile"),
            FileTypeFilter = FilePickerFileTypes.Data,
        });
        if (baseFiles.Count != 1)
            return;
        string? basePath = baseFiles[0].TryGetLocalPath();
        if (basePath is null)
            return;

        IStorageFile? output = await View!.SaveFileDialog(new FilePickerSaveOptions
        {
            Title = LocalizationSource.GetString("Patch_SelectOutputFile"),
            SuggestedFileName = baseFiles[0].Name,
            FileTypeChoices = FilePickerFileTypes.Data,
            DefaultExtension = "win",
        });
        if (output is null)
            return;
        string? outputPath = output.TryGetLocalPath();
        if (outputPath is null)
            return;

        MessageWindow.Result deleteRemovedResult = await View!.MessageDialog(
            LocalizationSource.GetString("Patch_DeleteRemovedQuestion"),
            title: LocalizationSource.GetString("Patch_Title"),
            buttons: MessageWindow.Buttons.YesNo);
        bool deleteRemoved = deleteRemovedResult == MessageWindow.Result.Yes;

        ILoaderWindow loader = View!.LoaderOpen();
        loader.SetText(LocalizationSource.GetString("Patch_Loading"));
        try
        {
            List<string> warnings = [];
            DataFilePatchApplyResult applyResult = await Task.Run(() =>
            {
                UndertaleData baseData;
                using (FileStream stream = new(basePath, FileMode.Open, FileAccess.Read))
                {
                    baseData = UndertaleIO.Read(stream, (string warning, bool _) =>
                    {
                        lock (warnings)
                            warnings.Add(warning);
                    }, _ => { });
                }

                try
                {
                    Dispatcher.UIThread.Post(() => loader.SetText(LocalizationSource.GetString("Patch_Applying")));
                    DataFilePatchApplyResult result = DataFilePatchChain.ApplyMany(baseData, orderedPatchPaths,
                        new DataFilePatchApplyOptions
                        {
                            DeleteRemoved = deleteRemoved,
                            BaseDataDirectory = Path.GetDirectoryName(basePath),
                            BaseFilePath = basePath,
                            OutputDirectory = Path.GetDirectoryName(outputPath),
                            MainThreadAction = action => Dispatcher.UIThread.Invoke(action),
                        },
                        new Progress<string>(message => Dispatcher.UIThread.Post(() =>
                            loader.SetText(LocalizationSource.GetString("Patch_Applying") + " " + message))));

                    Dispatcher.UIThread.Post(() => loader.SetText(LocalizationSource.GetString("Patch_SavingOutput")));
                    using FileStream outputStream = new(outputPath, FileMode.Create, FileAccess.Write);
                    UndertaleIO.Write(outputStream, baseData);
                    return result;
                }
                finally
                {
                    baseData.Dispose();
                }
            });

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
            details.AddRange(applyResult.ExtraOutputFiles);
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
                summary += "\n\n" + string.Join("\n", details.Take(maxDetails));
                if (details.Count > maxDetails)
                    summary += "\n...";
            }

            loader.Close();
            await View!.MessageDialog(summary, title: LocalizationSource.GetString("Patch_Title"));
        }
        catch (Exception e)
        {
            loader.Close();
            await View!.MessageDialog(string.Format(LocalizationSource.GetString("Patch_ApplyFailed"), e.Message),
                title: LocalizationSource.GetString("Patch_Title"));
        }
    }

    /// <summary>
    /// Returns the project asset wrapped by a resource tab, or <see langword="null"/> if the tab
    /// does not represent a project-exportable asset.
    /// </summary>
    private static IProjectAsset? GetTabProjectAsset(ITabContent? content) => content switch
    {
        UndertaleCodeViewModel vm => vm.Code,
        UndertaleSpriteViewModel vm => vm.Sprite,
        UndertaleRoomViewModel vm => vm.Room,
        UndertaleGameObjectViewModel vm => vm.GameObject,
        UndertaleSoundViewModel vm => vm.Sound,
        UndertaleBackgroundViewModel vm => vm.Background,
        UndertaleFontViewModel vm => vm.Font,
        UndertaleShaderViewModel vm => vm.Shader,
        UndertalePathViewModel vm => vm.Path,
        UndertaleScriptViewModel vm => vm.Script,
        UndertaleAnimationCurveViewModel vm => vm.AnimationCurve,
        _ => null,
    };

    /// <summary>
    /// Writes the given code's current GML to a temporary file, for external editing in sessions
    /// that have no project (and thus no project file for it). The file is left on disk.
    /// </summary>
    private static string WriteTemporaryCodeFile(UndertaleCodeViewModel codeVm, string source)
    {
        string directory = Path.Join(Path.GetTempPath(), "utmt-external-editor");
        Directory.CreateDirectory(directory);

        string name = codeVm.Code.Name?.Content ?? "code";
        foreach (char invalid in Path.GetInvalidFileNameChars())
            name = name.Replace(invalid, '_');
        if (string.IsNullOrWhiteSpace(name))
            name = "code";

        string path = Path.Join(directory, $"{name}.gml");
        string temporaryPath = path + ".tmp";
        File.WriteAllText(temporaryPath, source);
        File.Move(temporaryPath, path, overwrite: true);
        return path;
    }

    /// <summary>
    /// Opens the selected asset in the user's external editor, via the OS default handler for the
    /// project file that backs it. Requires a project, except for code entries, which can fall
    /// back to a temporary <c>.gml</c> file containing their decompiled source.
    /// </summary>
    [RelayCommand]
    public async Task ToolsOpenInExternalEditor()
    {
        // There is no external-editor concept on Android (no shell handlers for these files).
        if (OperatingSystem.IsAndroid())
            return;

        if (Tabs.TabSelected is not { } tab
            || GetTabProjectAsset(tab.Content) is not { ProjectExportable: true } asset)
        {
            await View!.MessageDialog(LocalizationSource.GetString("Msg_ExternalEditorNotSaved"));
            return;
        }

        // Save the tab first, so the file the editor opens contains the current edits.
        if (!await tab.Save())
            return;

        string path;
        try
        {
            if (Project is not null)
            {
                Project.MarkAssetForExport(asset);
                await Task.Run(() => Project.Export(false));

                if (!Project.TryGetAssetFilePath(asset, out path))
                {
                    await View!.MessageDialog(LocalizationSource.GetString("Msg_ExternalEditorNotSaved"));
                    return;
                }
            }
            else
            {
                // Without a project only code has a standalone editable form.
                if (tab.Content is not UndertaleCodeViewModel codeVm
                    || codeVm.GMLTextDocument is not { } document)
                {
                    await View!.MessageDialog(LocalizationSource.GetString("Msg_ExternalEditorNotSaved"));
                    return;
                }

                path = WriteTemporaryCodeFile(codeVm, document.Text);
            }

            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception e)
        {
            // No handler for the file type, IO failure, or the export itself failing.
            await View!.MessageDialog(string.Format(LocalizationSource.GetString("Msg_ExternalEditorFailed"), e.Message));
        }
    }

    public async void ScriptsRunOtherScript()
    {
        var files = await View!.OpenFileDialog(new FilePickerOpenOptions()
        {
            Title = LocalizationSource.GetString("Msg_RunScriptTitle"),
            FileTypeFilter = FilePickerFileTypes.CS,
        });

        if (files.Count != 1)
            return;

        string? filePath = files[0].TryGetLocalPath();
        if (!await ConfirmRunScriptAsync(Path.GetFileName(filePath) ?? files[0].Name, filePath))
            return;

        string text;
        using (Stream stream = await files[0].OpenReadAsync())
        {
            using StreamReader streamReader = new(stream);
            text = streamReader.ReadToEnd();
        }

        await Scripting.RunScript(WithLineDirective(text, filePath), filePath);
    }

    public async void ScriptsRunScript(string filePath)
    {
        if (!await ConfirmRunScriptAsync(Path.GetFileName(filePath), filePath))
            return;

        string text = File.ReadAllText(filePath);

        await Scripting.RunScript(WithLineDirective(text, filePath), filePath);
    }

    /// <summary>
    /// Runs a built-in script from the shared <c>Scripts</c> folder, mirroring the WPF tool's
    /// <c>MenuItem_RunBuiltinScript_Item_Click</c>.
    /// </summary>
    public async void ScriptsRunBuiltinScript(string path)
    {
        if (!File.Exists(path))
            path = Paths.TryJoinVerifyWithinDirectory(BuiltInScripts.GetRootDirectory(), path) ?? "";

        if (!File.Exists(path))
        {
            await View!.MessageDialog(LocalizationSource.GetString("Msg_ScriptFileNotExist"),
                title: LocalizationSource.GetString("Common_Error"));
            return;
        }

        if (!await ConfirmRunScriptAsync(Path.GetFileName(path), path))
            return;

        string text;
        using (StreamReader streamReader = new(path))
        {
            text = streamReader.ReadToEnd();
        }

        await Scripting.RunScript(WithLineDirective(text, path), path);

        CommandTextBoxText = string.Format(LocalizationSource.GetString("Msg_ScriptFinished"), Path.GetFileName(path));
    }

    /// <summary>
    /// Guards script execution with a confirmation dialog. Scripts can modify the loaded data and
    /// run arbitrary code, so a menu entry must not execute on the first accidental tap.
    /// </summary>
    async Task<bool> ConfirmRunScriptAsync(string scriptName, string? filePath)
    {
        if (!Settings.ConfirmBeforeRunningScripts)
            return true;

        string target = string.IsNullOrEmpty(filePath) ? scriptName : filePath;
        string message = string.Format(LocalizationSource.GetString("Msg_RunScriptQuestion"), target);
        return await View!.MessageDialog(message,
            title: LocalizationSource.GetString("Msg_RunScriptTitle"),
            buttons: MessageWindow.Buttons.YesNo) == MessageWindow.Result.Yes;
    }

    /// <summary>
    /// Prefixes a #line directive like the WPF version does ("#line 1 &lt;path&gt;"), so compiler
    /// diagnostics carry the real file path and line numbers instead of pointing at the synthetic
    /// script submission.
    /// </summary>
    static string WithLineDirective(string text, string? filePath)
        => filePath is not null ? $"#line 1 \"{filePath}\"\n" + text : text;

    void ClearProject()
    {
        StopProjectAutoSaver();

        Project = null;

        if (View is MainView mainView)
            mainView.CloseProjectAssets();
    }

    /// <summary>Assigns a new project context, replacing (and unloading) any currently open project, mirroring the WPF version's AssignNewProject.</summary>
    void SetProject(ProjectContext projectContext)
    {
        ClearProject();

        Project = projectContext;
        Project.UnexportedAssetsChanged += (s, e) =>
        {
            UpdateSelectedTabProperties();
        };

        UpdateSelectedTabProperties();
        StartProjectAutoSaver();
    }

    /// <summary>
    /// Starts periodic auto-saving for the current project, if the setting is enabled. Replaces any
    /// auto-saver that was previously running.
    /// </summary>
    void StartProjectAutoSaver()
    {
        StopProjectAutoSaver();

        ProjectContext? project = Project;
        if (project is null || !Settings.AutoSaveProjectEnabled)
            return;

        _projectAutoSaver = ProjectAutoSaver.ForProject(
            project,
            TimeSpan.FromSeconds(Settings.AutoSaveProjectIntervalSeconds),
            exception => Dispatcher.UIThread.Post(() => CommandTextBoxText =
                string.Format(LocalizationSource.GetString("Msg_AutoSaveFailed"), exception.Message)),
            savedAt => Dispatcher.UIThread.Post(() => CommandTextBoxText =
                string.Format(LocalizationSource.GetString("Msg_AutoSaved"), savedAt.ToString("HH:mm"))));
        _projectAutoSaver.Start();
    }

    /// <summary>
    /// Stops and releases the current auto-saver, if any. A save that is already running is allowed
    /// to finish; the project export lock keeps it from overlapping a manual save.
    /// </summary>
    void StopProjectAutoSaver()
    {
        ProjectAutoSaver? autoSaver = _projectAutoSaver;
        _projectAutoSaver = null;
        autoSaver?.Dispose();
    }

    /// <summary>Asks the user to choose the destination data file for a project, checking that it's not in the same
    /// directory as the source data file and warning about empty directories. Returns null if cancelled.</summary>
    async Task<string?> AskProjectDestinationDataFile(string sourceDataPath)
    {
        // Destination data file
        IStorageFile? destinationDataFile = await View!.SaveFileDialog(new()
        {
            Title = LocalizationSource.GetString("Msg_ChooseDestinationDataFile"),
            FileTypeChoices = FilePickerFileTypes.Data,
        });
        string? destinationDataPath = destinationDataFile?.TryGetLocalPath();

        if (destinationDataPath is null)
            return null;

        // Check if the directories are the same and warn if so (note: not a fully exhaustive check, but decent)
        try
        {
            if (sourceDataPath is not null && Path.GetDirectoryName(sourceDataPath) is string sourceDirectory
                && Path.GetDirectoryName(destinationDataPath) is string destinationDirectory
                && Path.GetFullPath(destinationDirectory).Equals(Path.GetFullPath(sourceDirectory), StringComparison.OrdinalIgnoreCase))
            {
                MessageWindow.Result result = await View!.MessageDialog(LocalizationSource.GetString("Msg_SameDirectoryWarning"),
                    title: LocalizationSource.GetString("Msg_SameDirectoryWarningTitle"),
                    buttons: MessageWindow.Buttons.YesNoCancel);
                if (result != MessageWindow.Result.Yes)
                {
                    // Abort
                    return null;
                }
            }
        }
        catch (Exception)
        {
            // Ignore filesystem errors on the above check; we don't really care
        }

        // Check if the save directory is empty, and warn if so
        try
        {
            if (Path.GetDirectoryName(destinationDataPath) is { } destinationDirectory &&
                !Directory.EnumerateFileSystemEntries(destinationDirectory).Any())
            {
                await View!.MessageDialog(LocalizationSource.GetString("Msg_EmptyDirectoryWarning"));
            }
        }
        catch (Exception)
        {
            // Ignore filesystem errors on the above check; we don't really care
        }

        return destinationDataPath;
    }

    public async void ProjectNew()
    {
        if (!await AskProjectSave(LocalizationSource.GetString("Msg_SaveProjectBeforeCreating")))
            return;

        // If necessary, ask for a source data file
        if (Data is null || DataPath is null)
        {
            IReadOnlyList<IStorageFile> sourceFiles = await View!.OpenFileDialog(new FilePickerOpenOptions()
            {
                Title = LocalizationSource.GetString("Msg_ChooseSourceDataFile"),
                FileTypeFilter = FilePickerFileTypes.Data,
            });
            if (sourceFiles.Count != 1)
            {
                CommandTextBoxText = LocalizationSource.GetString("Msg_CancelledNewProject");
                return;
            }

            using Stream stream = await sourceFiles[0].OpenReadAsync();
            string? sourcePath = sourceFiles[0].TryGetLocalPath();
            if (!await LoadData(stream, sourcePath))
            {
                CommandTextBoxText = LocalizationSource.GetString("Msg_CancelledNewProject");
                return;
            }
            DataPath = sourcePath;
            lastDataLocation = await sourceFiles[0].GetParentAsync();

            // Upon load failure, exit
            if (Data is null || DataPath is null)
            {
                CommandTextBoxText = LocalizationSource.GetString("Msg_CancelledNewProject");
                return;
            }
        }

        // Project name
        string? projectName = await View!.TextBoxDialog(
            LocalizationSource.GetString("Msg_ChooseProjectName"),
            $"{Data.GeneralInfo?.DisplayName?.Content ?? LocalizationSource.GetString("Msg_NewMod")} Mod",
            title: LocalizationSource.GetString("Msg_ChooseNewProjectName"));
        if (projectName is null)
        {
            CommandTextBoxText = LocalizationSource.GetString("Msg_CancelledNewProject");
            return;
        }
        projectName = projectName.Trim();

        // Project folder
        IReadOnlyList<IStorageFolder> projectFolderList = await View!.OpenFolderDialog(new() { Title = LocalizationSource.GetString("Msg_SelectProjectFolder") });
        string? pickedFolderPath = projectFolderList.ElementAtOrDefault(0)?.TryGetLocalPath();
        if (pickedFolderPath is null)
        {
            CommandTextBoxText = LocalizationSource.GetString("Msg_CancelledNewProject");
            return;
        }

        // The project itself needs an empty folder, but some folder pickers (notably Android's
        // SAF picker) cannot create new folders, so whatever the user can pick often already
        // contains files. Offer a project-named subfolder in that case instead of failing.
        string? projectFolderPath = await ResolveProjectFolder(pickedFolderPath, projectName);
        if (projectFolderPath is null)
        {
            CommandTextBoxText = LocalizationSource.GetString("Msg_CancelledNewProject");
            return;
        }

        string projectFilePath = Path.Join(projectFolderPath, "project.json");

        // Destination data file
        string? destinationDataPath = await AskProjectDestinationDataFile(DataPath!);
        if (destinationDataPath is null)
        {
            CommandTextBoxText = LocalizationSource.GetString("Msg_CancelledNewProject");
            return;
        }

        // Attempt creating project at the specified location (will fail if the folder isn't empty, etc.)
        ProjectContext projectContext;
        try
        {
            projectContext = new(Data, DataPath, destinationDataPath, projectFilePath, projectName, Dispatcher.UIThread.Invoke);
        }
        catch (ProjectException e)
        {
            await View!.MessageDialog(e.Message, title: LocalizationSource.GetString("Msg_FailedCreateProject"));
            CommandTextBoxText = LocalizationSource.GetString("Msg_ProjectCreationFailed");
            return;
        }
        catch (Exception e)
        {
            await View!.MessageDialog(LocalizationSource.GetString("Msg_ErrorCreateProject") + "\n" + e);
            CommandTextBoxText = LocalizationSource.GetString("Msg_ProjectCreationFailed");
            return;
        }

        // Start using new project context
        DataPath = destinationDataPath;
        SetProject(projectContext);
        CommandTextBoxText = string.Format(LocalizationSource.GetString("Msg_ProjectCreated"), projectName);
    }

    /// <summary>
    /// Resolves the folder to create a project in. The project needs an empty folder; when the
    /// picked one isn't (some pickers, notably Android's SAF folder picker, cannot even create
    /// new folders), offers a project-named subfolder instead. Returns <see langword="null"/> if
    /// the user declined.
    /// </summary>
    async Task<string?> ResolveProjectFolder(string pickedFolderPath, string projectName)
    {
        try
        {
            if (!Directory.EnumerateFileSystemEntries(pickedFolderPath).Any())
                return pickedFolderPath;
        }
        catch (Exception)
        {
            // Can't inspect the folder; let creating the project report the real error.
            return pickedFolderPath;
        }

        string subfolderPath = Path.Join(pickedFolderPath, GetSafeProjectFolderName(projectName));
        MessageWindow.Result result = await View!.MessageDialog(
            string.Format(LocalizationSource.GetString("Msg_ProjectFolderNotEmptyUseSubfolder"), subfolderPath),
            buttons: MessageWindow.Buttons.YesNo);
        return result == MessageWindow.Result.Yes ? subfolderPath : null;
    }

    /// <summary>
    /// Turns a project name into a folder name that is valid on every platform the app runs on,
    /// including FAT-formatted SD cards, where characters such as ':' are not allowed.
    /// </summary>
    static string GetSafeProjectFolderName(string projectName)
    {
        StringBuilder builder = new(projectName.Length);
        foreach (char c in projectName)
        {
            builder.Append(c < 32 || "<>:\"/\\|?*".Contains(c) ? '_' : c);
        }

        string name = builder.ToString().Trim().TrimEnd('.');
        return name.Length == 0 ? $"{LocalizationSource.GetString("Msg_NewMod")} Mod" : name;
    }

    public async void ProjectOpen()
    {
        if (!await AskProjectSave(LocalizationSource.GetString("Msg_SaveProjectBeforeOpening")))
            return;

        // Choose project file to open
        IReadOnlyList<IStorageFile> projectFileList = await View!.OpenFileDialog(new()
        {
            Title = LocalizationSource.GetString("Msg_OpenProjectFile"),
            FileTypeFilter = FilePickerFileTypes.JSON,
        });
        string? projectFilePath = projectFileList.ElementAtOrDefault(0)?.TryGetLocalPath();
        if (projectFilePath is null)
            return;

        // If necessary, ask for a source data file
        IStorageFile? sourceDataFile = null;
        if (Data is null || DataPath is null)
        {
            IReadOnlyList<IStorageFile> sourceFileList = await View!.OpenFileDialog(new FilePickerOpenOptions()
            {
                Title = LocalizationSource.GetString("Msg_ChooseSourceDataFile"),
                FileTypeFilter = FilePickerFileTypes.Data,
            });
            if (sourceFileList.Count != 1)
                return;
            sourceDataFile = sourceFileList[0];
        }

        // Destination data file
        string? destinationDataPath = await AskProjectDestinationDataFile(sourceDataFile?.TryGetLocalPath() ?? DataPath!);
        if (destinationDataPath is null)
            return;

        // Load data file if needed
        if (sourceDataFile is not null)
        {
            using Stream stream = await sourceDataFile.OpenReadAsync();
            string? sourceDataPath = sourceDataFile.TryGetLocalPath();
            if (!await LoadData(stream, sourceDataPath))
                return;
            DataPath = sourceDataPath;
            lastDataLocation = await sourceDataFile.GetParentAsync();

            // Upon load failure, exit
            if (Data is null || DataPath is null)
                return;
        }

        // Change main data file path to the save data file path (the project's destination data file)
        string loadDataPath = DataPath!;
        DataPath = destinationDataPath;

        // Attempt loading project from the specific JSON, running the potentially long import on a background thread
        ProjectContext projectContext;
        IsEnabled = false;
        try
        {
            projectContext = await Task.Run(() =>
            {
                ProjectContext created = ProjectContext.CreateWithDataFilePaths(loadDataPath, destinationDataPath, projectFilePath);
                created.Import(Data, Settings.EnableProjectBackup ? null : new GameFileNoOpBackup(), Dispatcher.UIThread.Invoke);
                return created;
            });
        }
        catch (ProjectException e)
        {
            await View!.MessageDialog(e.Message, title: LocalizationSource.GetString("Msg_FailedLoadProject"));
            CommandTextBoxText = LocalizationSource.GetString("Msg_ProjectFailedToOpen");
            return;
        }
        catch (Exception e)
        {
            await View!.MessageDialog(LocalizationSource.GetString("Msg_ErrorLoadProject") + "\n" + e);
            CommandTextBoxText = LocalizationSource.GetString("Msg_ProjectFailedToOpen");
            return;
        }
        finally
        {
            IsEnabled = true;
        }

        // Start using new project context
        SetProject(projectContext);
        CommandTextBoxText = string.Format(LocalizationSource.GetString("Msg_OpenedProject"), projectContext.Name);
    }

    public async void ProjectSave()
    {
        await ProjectSaveTask();
    }

    public async Task<bool> ProjectSaveTask()
    {
        if (Project is null || Data is null || DataPath is null)
            return false;

        // Attempt saving project on a background thread
        IsEnabled = false;
        bool success = false;
        try
        {
            await Task.Run(() => Project.Export(true));
            success = true;
        }
        catch (ProjectException e)
        {
            await View!.MessageDialog(e.Message, title: LocalizationSource.GetString("Msg_FailedSaveProject"));
        }
        catch (Exception e)
        {
            await View!.MessageDialog(LocalizationSource.GetString("Msg_ErrorSaveProject") + "\n" + e);
        }
        finally
        {
            IsEnabled = true;
        }

        CommandTextBoxText = success ? LocalizationSource.GetString("Msg_SavedProjectSuccessfully") : LocalizationSource.GetString("Msg_ProjectFailedToSave");
        return success;
    }

    public async void ProjectReload()
    {
        if (Project is null)
            return;

        if (Project.LoadDataPath is null || Project.SaveDataPath is null || Project.MainFilePath is null)
            return;

        string sourceDataPath = Project.LoadDataPath;
        string destinationDataPath = Project.SaveDataPath;
        string projectFilePath = Project.MainFilePath;

        if (!await AskProjectSave(LocalizationSource.GetString("Msg_SaveProjectBeforeReloading")))
            return;

        // Attempt loading project from the specific JSON, running the potentially long import on a background thread
        ProjectContext projectContext;
        IsEnabled = false;
        try
        {
            projectContext = await Task.Run(() =>
            {
                ProjectContext created = ProjectContext.CreateWithDataFilePaths(sourceDataPath, destinationDataPath, projectFilePath);
                created.Import(Data, Settings.EnableProjectBackup ? null : new GameFileNoOpBackup(), Dispatcher.UIThread.Invoke);
                return created;
            });
        }
        catch (ProjectException e)
        {
            await View!.MessageDialog(e.Message, title: LocalizationSource.GetString("Msg_FailedLoadProject"));
            return;
        }
        catch (Exception e)
        {
            await View!.MessageDialog(LocalizationSource.GetString("Msg_ErrorLoadProject") + "\n" + e);
            return;
        }
        finally
        {
            IsEnabled = true;
        }

        DataPath = destinationDataPath;
        SetProject(projectContext);
    }

    public async void ProjectViewUnexportedAssets()
    {
        if (Project is null || Data is null || DataPath is null)
            return;

        if (View is MainView mainView)
            mainView.OpenProjectAssets(ServiceProvider);
    }

    public async void ProjectClose()
    {
        if (!await AskProjectSave(LocalizationSource.GetString("Msg_SaveProjectBeforeClosing")))
            return;

        ClearProject();
        CommandTextBoxText = LocalizationSource.GetString("Msg_ProjectClosed");
    }

    public void HelpContributors()
    {
        if (View is Control view)
            WindowHost.Show(WindowHost.ResolveOwner(view), new ContributorsWindow());
    }

    public async void HelpGitHub()
    {
        await View!.LaunchUriAsync(new Uri("https://github.com/Genouka/UndertaleModTool"));
    }

    public async void HelpAbout()
    {
        // About Window
        await View!.MessageDialog(string.Format(LocalizationSource.GetString("Msg_AboutUndertaleModTool"), App.VersionString) +
            LocalizationSource.GetString("Msg_AboutBody1") +
            "\nhttps://github.com/Genouka/UndertaleModTool" +
            "\n" + LocalizationSource.GetString("Msg_AboutBody2") +
            "\n" +
            "\n" + string.Format(LocalizationSource.GetString("Msg_AboutBody3"), App.InformationalVersionString)
            ,
            title: LocalizationSource.GetString("Msg_AboutTitle"));
    }

    // Update checking (mirrors the update check of the WPF version of UndertaleModTool)
    bool updateInProgress = false;

    /// <summary>
    /// Makes sure the app can read and write shared external storage by path - the whole app is
    /// path-based, so a denial is not a cosmetic problem - and explains the Android 10 case where
    /// the runtime permission alone cannot fix it.
    /// <para>
    /// Android 10 is special: this app targets a much newer API level than 29, so Android 10 runs it
    /// under scoped storage, where <c>WRITE_EXTERNAL_STORAGE</c> no longer grants the path-based
    /// access everything here relies on. The documented way out is the legacy storage model, which
    /// Android 10 only carries over to an app that is <i>updated</i> from a build that already had
    /// it - the tiny targetSdk 29 "storage setup" (preinstall) APK published next to every release.
    /// So instead of a permission dialog that can never help, the user gets the download link and
    /// the exact order of installs.
    /// </para>
    /// </summary>
    public async Task CheckStorageAccessAsync()
    {
        if (PlatformStorageAccess.EnsureAccessAsync is not { } ensureAccess)
            return; // Desktop, or any other platform where this is not a thing.

        StorageAccessResult result;
        try
        {
            result = await ensureAccess();
        }
        catch
        {
            // Same reasoning as the update check below: a failure here must never break startup.
            return;
        }

        if (result != StorageAccessResult.NeedsPreinstallSetup)
            return;

        string url = PlatformStorageAccess.GetPreinstallSetupUrl?.Invoke() ?? UpdateChecker.ReleasesPageUrl;
        if (await View!.MessageDialog(
                string.Format(LocalizationSource.GetString("Msg_Android10StorageSetup"), url),
                title: LocalizationSource.GetString("Msg_Android10StorageSetupTitle"),
                buttons: MessageWindow.Buttons.YesNo) == MessageWindow.Result.Yes)
        {
            await View!.LaunchUriAsync(new Uri(url));
        }
    }

    /// <summary>Set right before the app closes to install an update; checked by <see cref="MainWindow.OnClosing"/>.</summary>
    public bool IsUpdating { get; private set; } = false;

    /// <summary>
    /// Automatically checks for a new build on startup (if enabled in settings) and prompts the
    /// user to update when one is available.
    /// </summary>
    public async void CheckForUpdatesAutomatically()
    {
        if (Settings?.CheckForUpdates != true)
            return;
        if (!UpdateChecker.IsSupportedPlatform)
            return;

        try
        {
            using HttpClient client = UpdateChecker.CreateHttpClient();
            UpdateCheckResult result = await UpdateChecker.CheckForUpdateAsync(client, Settings);
            if (result.Status != UpdateCheckStatus.UpdateAvailable || result.Update is null)
                return;

            if (!await ConfirmMirrorChyanFallbackAsync(result))
                return;

            if (await View!.UpdateDialog(result.Update!, GetUpdateDialogCurrentVersion(result.Update!), isNewer: true))
                await UpdateAppAsync(result.Update!);
        }
        catch
        {
            // Silently ignore any errors - this is just a convenience check
        }
    }

    /// <summary>Manual "Check for updates" command from the Help menu.</summary>
    public async void HelpCheckForUpdates()
    {
        if (!UpdateChecker.IsSupportedPlatform)
        {
            await View!.MessageDialog(LocalizationSource.GetString("Msg_UpdateNotSupported"));
            return;
        }

        try
        {
            using HttpClient client = UpdateChecker.CreateHttpClient();
            UpdateCheckResult result = await UpdateChecker.CheckForUpdateAsync(client, Settings);

            if (result.Status == UpdateCheckStatus.Failed)
            {
                await View!.MessageDialog(GetUpdateCheckFailureMessage(result));
                return;
            }
            if (result.Status is UpdateCheckStatus.NotFound or UpdateCheckStatus.NoAsset)
            {
                await View!.MessageDialog(GetUpdateCheckNotFoundMessage(result));
                return;
            }
            if (result.Status != UpdateCheckStatus.UpdateAvailable || result.Update is null)
            {
                await View!.MessageDialog(LocalizationSource.GetString("Msg_UpToDate"));
                return;
            }

            if (!await ConfirmMirrorChyanFallbackAsync(result))
                return;

            if (await View!.UpdateDialog(result.Update!, GetUpdateDialogCurrentVersion(result.Update!), isNewer: true))
                await UpdateAppAsync(result.Update!);
        }
        catch (Exception e)
        {
            await View!.MessageDialog(string.Format(LocalizationSource.GetString("Msg_FailedToFetchBuild"), e.Message));
        }
    }

    /// <summary>"Update app" command from the settings window: always downloads the latest build,
    /// asking for confirmation first when the app is already up to date.</summary>
    public async void HelpUpdateApp()
    {
        if (!UpdateChecker.IsSupportedPlatform)
            return;

        try
        {
            using HttpClient client = UpdateChecker.CreateHttpClient();
            UpdateCheckResult result = await UpdateChecker.CheckForUpdateAsync(client, Settings, forcePackage: true);

            if (result.Status == UpdateCheckStatus.Failed)
            {
                await View!.MessageDialog(GetUpdateCheckFailureMessage(result));
                return;
            }
            if (result.Status is UpdateCheckStatus.NotFound or UpdateCheckStatus.NoAsset)
            {
                await View!.MessageDialog(GetUpdateCheckNotFoundMessage(result));
                return;
            }

            // Stable + MirrorChyan only offers a package when a newer build exists, so there may be
            // nothing to download even after the user asked to reinstall.
            if (result.Update is null)
                return;

            if (!await ConfirmMirrorChyanFallbackAsync(result))
                return;

            bool isNewer = result.Status == UpdateCheckStatus.UpdateAvailable;
            if (await View!.UpdateDialog(result.Update!, GetUpdateDialogCurrentVersion(result.Update!), isNewer))
                await UpdateAppAsync(result.Update!);
        }
        catch (Exception e)
        {
            await View!.MessageDialog(string.Format(LocalizationSource.GetString("Msg_FailedToFetchBuild"), e.Message));
        }
    }

    /// <summary>
    /// Installed version shown in the update dialog. Nightly builds use the assembly version,
    /// because the recorded stable tag belongs to another channel.
    /// </summary>
    string GetUpdateDialogCurrentVersion(UpdateInfo info)
        => info.Channel == UpdateChannel.Stable
            ? UpdateChecker.GetLocalVersion(Settings)
            : App.VersionString;

    string GetUpdateCheckFailureMessage(UpdateCheckResult result)
    {
        if (result.IsMirrorChyanError && !string.IsNullOrWhiteSpace(result.ErrorMessage))
            return result.ErrorMessage!;

        return string.Format(LocalizationSource.GetString("Msg_FailedToFetchBuild"),
            result.ErrorMessage ?? LocalizationSource.GetString("Msg_CheckInternetConnection"));
    }

    string GetUpdateCheckNotFoundMessage(UpdateCheckResult result)
    {
        if (result.Status == UpdateCheckStatus.NoAsset)
            return LocalizationSource.GetString("Msg_UpdateNoAsset");
        if (Settings.UpdateChannel == UpdateChannel.Nightly)
            return string.Format(LocalizationSource.GetString("Msg_FailedToFindBuild"), UpdateChecker.WorkflowName);
        return LocalizationSource.GetString("Msg_UpdateNoAsset");
    }

    /// <summary>
    /// Asks for confirmation when MirrorChyan was selected without a CDK, since the update is then
    /// downloaded from GitHub instead.
    /// </summary>
    async Task<bool> ConfirmMirrorChyanFallbackAsync(UpdateCheckResult result)
    {
        if (!result.CdkRequired)
            return true;

        return await View!.MessageDialog(LocalizationSource.GetString("Msg_MirrorChyanCdkRequired"),
            buttons: MessageWindow.Buttons.YesNo) == MessageWindow.Result.Yes;
    }

    /// <summary>Downloads and installs the given update package, then restarts the app.</summary>
    async Task UpdateAppAsync(UpdateInfo info)
    {
        if (updateInProgress)
            return;
        updateInProgress = true;
        ILoaderWindow? loader = null;
        try
        {
            // Android builds can't replace their own files - they hand the update APK
            // to the system package installer instead of running a self-updater.
            if (OperatingSystem.IsAndroid())
            {
                await UpdateAppAndroidAsync(info);
                return;
            }

            // Prepare the temp folder the updater will work from.
            string tempFolder = Path.Join(Path.GetTempPath(), "UndertaleModToolAvalonia");
            Directory.CreateDirectory(tempFolder);

            // Check that there is enough free space on the system drive.
            string sysDriveLetter = Path.GetPathRoot(Path.GetTempPath()) ?? "C:";
            try
            {
                if ((new DriveInfo(sysDriveLetter).AvailableFreeSpace / (1024.0 * 1024.0)) < 500)
                {
                    await View!.MessageDialog(string.Format(LocalizationSource.GetString("Msg_NotEnoughSpace"), sysDriveLetter));
                    return;
                }
            }
            catch
            {
                // DriveInfo can fail on some platforms; don't block the update over it.
            }

            // Download the update, showing progress in a loader window.
            loader = View!.LoaderOpen();
            loader.SetMessage(LocalizationSource.GetString("Main_Downloading"));
            loader.SetMaximum(1000);

            string downloadOutput = GetUpdateDownloadPath(tempFolder, info);

            // Reuse a download of this exact build that is already cached (for example from an
            // earlier attempt whose install never completed) instead of downloading it again.
            if (!HasCachedUpdateDownload(tempFolder, info))
            {
                // Drop the stale marker first: the file is about to be rewritten, and a partial
                // download must never be mistaken for a complete one on a later check.
                ClearCachedUpdateMarker(tempFolder);
                using (HttpClient client = new() { Timeout = TimeSpan.FromMinutes(5) })
                {
                    bool downloaded = await DownloadUpdateAsync(client, info.DownloadUrls, downloadOutput, loader);
                    if (!downloaded)
                    {
                        await View!.MessageDialog(string.Format(LocalizationSource.GetString("Msg_FailedToDownload"),
                            LocalizationSource.GetString("Msg_CheckInternetConnection")));
                        return;
                    }
                }

                // Remember which build the cached file belongs to.
                MarkCachedUpdateComplete(tempFolder, info);
            }

            // Extract the update (the downloaded file can be single or double zipped).
            loader.SetStatus(LocalizationSource.GetString("Msg_ExtractingUpdate"));
            string updateFolder = Path.Join(tempFolder, "Update");
            if (Directory.Exists(updateFolder))
                Directory.Delete(updateFolder, true);
            await Task.Run(() => ExtractUpdateZip(downloadOutput, updateFolder));

            // Copy the running executable to the temp folder - it will act as the updater
            // (it can replace the app files once this instance has exited).
            if (Environment.ProcessPath is null)
                throw new InvalidOperationException("Can't determine the app executable path.");
            string appPath = Path.GetDirectoryName(Environment.ProcessPath)!;
            string updaterFolderTemp = Path.Join(tempFolder, "Updater");
            if (Directory.Exists(updaterFolderTemp))
                Directory.Delete(updaterFolderTemp, true);
            Directory.CreateDirectory(updaterFolderTemp);
            string updaterName = OperatingSystem.IsWindows() ? "UndertaleModToolAvaloniaUpdater.exe" : "UndertaleModToolAvaloniaUpdater";
            string updaterExe = Path.Join(updaterFolderTemp, updaterName);
            File.Copy(Environment.ProcessPath, updaterExe);
            File.WriteAllText(Path.Join(updaterFolderTemp, "actualAppFolder"), appPath);

            // Close the loader, inform the user, launch the updater and exit.
            loader.Close();
            loader = null;

            await View!.MessageDialog(LocalizationSource.GetString("Msg_WillCloseToUpdate"));

            // A stable install is about to be applied; remember its version for the next check.
            RecordInstalledStableVersion(info);

            Process.Start(new ProcessStartInfo(updaterExe)
            {
                WorkingDirectory = updaterFolderTemp,
                Arguments = $"--update-install {Environment.ProcessId}",
            });

            IsUpdating = true;

            if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
                desktop.Shutdown();
            else
                Environment.Exit(0);
        }
        catch (Exception e)
        {
            loader?.Close();
            string errMsg = e.InnerException?.Message ?? e.Message;
            await View!.MessageDialog(string.Format(LocalizationSource.GetString("Msg_FailedToDownload"), errMsg));
        }
        finally
        {
            updateInProgress = false;
        }
    }

    /// <summary>
    /// Android update flow: the app can't replace its own installed files, so the update package
    /// (an APK or a zip containing one) is handed to the system package installer (which replaces
    /// the app once the user confirms). This app instance keeps running in case the user cancels.
    /// </summary>
    async Task UpdateAppAndroidAsync(UpdateInfo info)
    {
        if (PlatformUpdateInstaller.InstallPackageAsync is null)
            return;

        ILoaderWindow? loader = View!.LoaderOpen();
        try
        {
            loader.SetMessage(LocalizationSource.GetString("Main_Downloading"));
            loader.SetMaximum(1000);

            // The app deliberately keeps running when the user cancels the system package
            // installer, so a build that was already downloaded stays in the app cache. Reuse it
            // instead of downloading the same build again.
            string tempFolder = Path.Join(Path.GetTempPath(), "UndertaleModToolAvalonia");
            Directory.CreateDirectory(tempFolder);
            string downloadOutput = GetUpdateDownloadPath(tempFolder, info);

            if (!HasCachedUpdateDownload(tempFolder, info))
            {
                // Drop the stale marker first: the file is about to be rewritten, and a partial
                // download must never be mistaken for a complete one on a later check.
                ClearCachedUpdateMarker(tempFolder);

                using (HttpClient client = new() { Timeout = TimeSpan.FromMinutes(5) })
                {
                    if (!await DownloadUpdateAsync(client, info.DownloadUrls, downloadOutput, loader))
                    {
                        await View!.MessageDialog(string.Format(LocalizationSource.GetString("Msg_FailedToDownload"),
                            LocalizationSource.GetString("Msg_CheckInternetConnection")));
                        return;
                    }
                }

                // Remember which build the cached file belongs to.
                MarkCachedUpdateComplete(tempFolder, info);
            }

            // Stable Android packages are already an APK; nightly packages are a zip with the APK
            // inside (single or double zipped).
            string apkPath;
            if (info.IsApk)
            {
                apkPath = downloadOutput;
            }
            else
            {
                loader.SetStatus(LocalizationSource.GetString("Msg_ExtractingUpdate"));
                string updateFolder = Path.Join(tempFolder, "Update");
                if (Directory.Exists(updateFolder))
                    Directory.Delete(updateFolder, true);
                await Task.Run(() => ExtractUpdateZip(downloadOutput, updateFolder));

                // Prefer the signed APK: the Android build also emits an unsigned one next to it,
                // and the system package installer rejects unsigned packages.
                string? extractedApkPath = Directory.EnumerateFiles(updateFolder, "*-Signed.apk", SearchOption.AllDirectories).FirstOrDefault()
                    ?? Directory.EnumerateFiles(updateFolder, "*.apk", SearchOption.AllDirectories).FirstOrDefault();
                if (extractedApkPath is null)
                {
                    // Older releases shipped without an APK inside the zip - fall back to the releases page.
                    await View!.MessageDialog(LocalizationSource.GetString("Msg_UpdatePackageMissing"));
                    await View!.LaunchUriAsync(new Uri(info.ReleasePageUrl));
                    return;
                }
                apkPath = extractedApkPath;
            }

            loader.Close();
            loader = null;

            if (!await PlatformUpdateInstaller.InstallPackageAsync(apkPath))
            {
                // The platform side has opened the system settings to grant the permission first.
                await View!.MessageDialog(LocalizationSource.GetString("Msg_AndroidInstallPermission"));
                return;
            }

            // The system installer accepted the package: remember its version for the next check.
            RecordInstalledStableVersion(info);
        }
        finally
        {
            loader?.Close();
        }
    }

    /// <summary>File recording which package the cached download in the temp folder belongs to.</summary>
    const string UpdateCacheMarkerName = "Update.cachekey";

    /// <summary>
    /// Whether a previously completed download of the given package is cached in the update temp
    /// folder and can be reused. A cached file is only trusted when its marker records the same
    /// package cache key and the file is non-empty with a zip header, so an interrupted download
    /// or a download of a different build is always fetched again.
    /// </summary>
    static bool HasCachedUpdateDownload(string tempFolder, UpdateInfo info)
    {
        string downloadOutput = GetUpdateDownloadPath(tempFolder, info);
        string markerFile = Path.Join(tempFolder, UpdateCacheMarkerName);

        if (!File.Exists(downloadOutput) || !File.Exists(markerFile))
            return false;

        try
        {
            if (File.ReadAllText(markerFile).Trim() != info.CacheKey)
                return false;

            using FileStream fs = new(downloadOutput, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (fs.Length <= 0)
                return false;

            // Quick sanity check that the cached file looks like a zip archive (APKs are zip
            // archives too) before reusing it.
            Span<byte> header = stackalloc byte[2];
            if (fs.Read(header) != 2 || header[0] != (byte)'P' || header[1] != (byte)'K')
                return false;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }

        return true;
    }

    /// <summary>Returns the file the update package is downloaded to.</summary>
    static string GetUpdateDownloadPath(string tempFolder, UpdateInfo info)
        => Path.Join(tempFolder, info.IsApk ? "Update.apk" : "Update.zip.zip");

    /// <summary>Removes the marker recording which build the cached download belongs to. Best effort.</summary>
    static void ClearCachedUpdateMarker(string tempFolder)
    {
        TryDelete(Path.Join(tempFolder, UpdateCacheMarkerName));
        TryDelete(Path.Join(tempFolder, "Update.zip.zip"));
        TryDelete(Path.Join(tempFolder, "Update.apk"));

        static void TryDelete(string path)
        {
            try
            {
                File.Delete(path);
            }
            catch (IOException)
            {
                // Best effort: at worst the next check downloads the build again.
            }
            catch (UnauthorizedAccessException)
            {
                // Best effort: at worst the next check downloads the build again.
            }
        }
    }

    /// <summary>Records that the cached download belongs to the given package. Best effort.</summary>
    static void MarkCachedUpdateComplete(string tempFolder, UpdateInfo info)
    {
        try
        {
            File.WriteAllText(Path.Join(tempFolder, UpdateCacheMarkerName), info.CacheKey);
        }
        catch (IOException)
        {
            // Best effort: without the marker the cached file is downloaded again next time, which
            // must not fail the update that was just downloaded successfully.
        }
        catch (UnauthorizedAccessException)
        {
            // Same as above.
        }
    }

    /// <summary>Records the version of an installed stable build so the next check compares against it.</summary>
    void RecordInstalledStableVersion(UpdateInfo info)
    {
        if (info.Channel != UpdateChannel.Stable)
            return;

        Settings.LastStableVersion = info.Version;
        Settings.Save();
    }

    /// <summary>Downloads the update, trying the package's download URLs in order.</summary>
    static async Task<bool> DownloadUpdateAsync(HttpClient client, IReadOnlyList<string> urls, string downloadOutput, ILoaderWindow loader)
    {
        double bytesToMB = 1024 * 1024;

        foreach (string url in urls)
        {
            if (string.IsNullOrWhiteSpace(url))
                continue;

            try
            {
                using HttpResponseMessage response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
                if (!response.IsSuccessStatusCode)
                    continue;

                long totalBytes = response.Content.Headers.ContentLength ?? 0;
                long bytesToUpdateProgress = Math.Max(1, totalBytes / 500);
                long bytesToProgressCounter = 0;

                using Stream contentStream = await response.Content.ReadAsStreamAsync();
                using FileStream fs = new(downloadOutput, FileMode.Create, FileAccess.Write, FileShare.None, 8192, true);
                byte[] buffer = new byte[8192];
                long totalBytesDownloaded = 0;
                int bytesRead = await contentStream.ReadAsync(buffer);
                while (bytesRead > 0)
                {
                    await fs.WriteAsync(buffer.AsMemory(0, bytesRead));
                    totalBytesDownloaded += bytesRead;
                    bytesToProgressCounter += bytesRead;
                    if (bytesToProgressCounter >= bytesToUpdateProgress)
                    {
                        bytesToProgressCounter -= bytesToUpdateProgress;
                        long downloaded = totalBytesDownloaded;
                        string status = string.Format(LocalizationSource.GetString("Msg_DownloadedMB"),
                            (totalBytesDownloaded / bytesToMB).ToString("F2", System.Globalization.CultureInfo.InvariantCulture));
                        Dispatcher.UIThread.Post(() =>
                        {
                            loader.SetValue((int)Math.Min(1000, downloaded * 1000 / Math.Max(1, totalBytes)));
                            loader.SetStatus(status);
                        });
                    }
                    bytesRead = await contentStream.ReadAsync(buffer);
                }

                Dispatcher.UIThread.Post(() => loader.SetValue(1000));
                return true;
            }
            catch (Exception)
            {
                // Try the next download source.
            }
        }

        return false;
    }

    /// <summary>
    /// Extracts the downloaded zip into <paramref name="targetFolder"/>. GitHub Actions artifacts
    /// are re-zipped by upload-artifact (double zip), while release assets are already the inner zip.
    /// </summary>
    static void ExtractUpdateZip(string zipPath, string targetFolder)
    {
        string? innerZip = null;
        using (ZipArchive archive = ZipFile.OpenRead(zipPath))
        {
            List<string> topLevelZips = archive.Entries
                .Where(e => e.FullName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && !e.FullName.Contains('/'))
                .Select(e => e.FullName)
                .ToList();
            if (topLevelZips.Count == 1)
                innerZip = topLevelZips[0];
        }

        if (innerZip is not null)
        {
            string artifactFolder = Path.Join(Path.GetDirectoryName(zipPath)!, "Artifact");
            if (Directory.Exists(artifactFolder))
                Directory.Delete(artifactFolder, true);
            ZipFile.ExtractToDirectory(zipPath, artifactFolder, true);
            ZipFile.ExtractToDirectory(Path.Join(artifactFolder, innerZip), targetFolder, true);
        }
        else
        {
            ZipFile.ExtractToDirectory(zipPath, targetFolder, true);
        }
    }

    public async void DataItemAdd(IList list)
    {
        if (Data is null || list is null)
            return;

        UndertaleResource res = UndertaleModLibCompatibility.CreateResource(list);

        string? name = UndertaleModLibCompatibility.GetDefaultResourceName(list);
        if (name is not null)
        {
            name = await View!.TextBoxDialog(LocalizationSource.GetString("Msg_NewAssetName"), name);
            if (name is null)
                return;

            static bool IsValidAssetIdentifier(string name)
            {
                if (string.IsNullOrEmpty(name))
                    return false;

                char firstChar = name[0];
                if (!char.IsAsciiLetter(firstChar) && firstChar != '_')
                    return false;

                foreach (char c in name.Skip(1))
                    if (!char.IsAsciiLetterOrDigit(c) && c != '_')
                        return false;

                return true;
            }

            if (!IsValidAssetIdentifier(name))
            {
                await View!.MessageDialog(string.Format(LocalizationSource.GetString("Msg_InvalidAssetName"), name));
                return;
            }
        }

        var newResources = Data.InitializeResource(res, list, name);

        if (res is UndertaleRoom room)
        {
            if (await View!.MessageDialog(LocalizationSource.GetString("Msg_AddRoomToEnd"), buttons: MessageWindow.Buttons.YesNo) == MessageWindow.Result.Yes)
                Data.GeneralInfo?.RoomOrder.Add(new(room));
        }

        list.Add(res);

        if (Project is not null && res is IProjectAsset { ProjectExportable: true } projectAsset)
        {
            Project.MarkAssetForExport(projectAsset);

            foreach (UndertaleResource newResource in newResources)
            {
                if (newResource is IProjectAsset { ProjectExportable: true } newProjectAsset)
                {
                    Project.MarkAssetForExport(newProjectAsset);
                }
            }
        }

        if (Settings.OpenNewResourceAfterCreatingIt)
        {
            _ = TabOpen(res, inNewTab: true);
        }
    }

    public async void DataItemRemove(UndertaleResource resource)
    {
        if (Data is null)
            return;

        if (await View!.MessageDialog(string.Format(LocalizationSource.GetString("Msg_DeleteResource"), resource) + "\n" + LocalizationSource.GetString("Msg_DeleteResourceNote"),
                    buttons: MessageWindow.Buttons.YesNo) == MessageWindow.Result.Yes)
        {
            // TODO: Maybe do something about all references to this.
            Data[resource.GetType()].Remove(resource);

            if (Project is not null && resource is IProjectAsset projectAsset)
            {
                Project.UnmarkAssetForExport(projectAsset);
            }

            // TODO: Close tabs, remove histories
        }
    }

    public void OpenFindReferences(UndertaleResource? resource = null)
    {
        if (View is MainView mainView)
            mainView.OpenFindReferences(ServiceProvider, resource);
    }

    // Tabs
    public Task<TabItemViewModel?> TabOpen(object? item, bool inNewTab = false) => Tabs.TabOpen(item, inNewTab);

    // Bottom bar
    public void UpdateSelectedTabProperties()
    {
        if (Data is not null && Tabs.TabSelected?.Content is IUndertaleResourceViewModel vm)
        {
            TabSelectedResourceIdString = Data.IndexOf(vm.Resource).ToString();

            if (Project is not null)
            {
                if (vm.Resource is IProjectAsset projectAsset)
                {
                    TabIsMarkedForExport = Project.IsAssetMarkedForExport(projectAsset);
                    TabCanMarkedForExport = true;
                    return;
                }
            }
        }
        else
        {
            TabSelectedResourceIdString = "None";
        }

        TabIsMarkedForExport = false;
        TabCanMarkedForExport = false;
    }

    partial void OnTabIsMarkedForExportChanged(bool value)
    {
        if (Project is not null
            && Tabs.TabSelected?.Content is IUndertaleResourceViewModel vm
            && vm.Resource is IProjectAsset { ProjectExportable: true } projectAsset)
        {
            if (TabIsMarkedForExport)
            {
                Project.MarkAssetForExport(projectAsset);
            }
            else
            {
                Project.UnmarkAssetForExport(projectAsset);
            }
        }
    }
}
