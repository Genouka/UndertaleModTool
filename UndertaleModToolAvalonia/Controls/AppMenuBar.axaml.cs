using System;
using System.Collections.Generic;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using UndertaleModTool.Localization;

namespace UndertaleModToolAvalonia;

/// <summary>
/// The application menu bar and the single source of truth for the application menu: builds the
/// whole menu (including the "Scripts" built-in scripts tree) in code and attaches it to the
/// top-level, then hosts a <see cref="NativeMenuBar"/> which displays it as the OS-native menu
/// bar (macOS) or as an in-window menu (Windows/Linux/Android, where no native menu bar is
/// exported).
/// <para>
/// The menu is declared only here - it used to be defined twice (in <c>MainWindow.axaml</c> for
/// desktop and again in code for the single-window fallback), and the copies had already drifted
/// apart. Items carrying both a command and a gesture also register a matching key binding on
/// the top-level, so the displayed shortcuts cannot drift from the ones that actually work: the
/// in-window menu does not process its items' gestures as application shortcuts, and on macOS
/// the exported native menu consumes the key event before window bindings are reached.
/// </para>
/// </summary>
public partial class AppMenuBar : UserControl
{
    private bool _menuInstalled;
    private int _menuVersion = -1;
    private List<KeyBinding>? _menuKeyBindings;

    public AppMenuBar()
    {
        InitializeComponent();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        BuiltInScripts.ScriptsChanged -= OnScriptsChanged;
        BuiltInScripts.ScriptsChanged += OnScriptsChanged;
        InstallMenuIfNeeded();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        BuiltInScripts.ScriptsChanged -= OnScriptsChanged;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnScriptsChanged()
    {
        // Android extracts the built-in scripts on a worker thread; menu objects are UI-bound.
        Dispatcher.UIThread.Post(RebuildMenu);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        InstallMenuIfNeeded();
    }

    private void InstallMenuIfNeeded()
    {
        if (_menuInstalled)
        {
            // An extraction may have finished while this view was detached; catch up.
            if (_menuVersion != BuiltInScripts.ScriptsVersion)
                RebuildMenu();
            return;
        }

        if (TopLevel.GetTopLevel(this) is null)
            return;

        if (DataContext is not MainViewModel)
            return;

        RebuildMenu();
    }

    private void RebuildMenu()
    {
        if (TopLevel.GetTopLevel(this) is not { } topLevel)
            return;

        if (DataContext is not MainViewModel vm)
            return;

        if (_menuKeyBindings is not null)
        {
            foreach (KeyBinding binding in _menuKeyBindings)
                topLevel.KeyBindings.Remove(binding);
        }

        NativeMenu menu = BuildMenu(vm);
        NativeMenu.SetMenu(topLevel, menu);
        _menuKeyBindings = CollectKeyBindings(menu);
        topLevel.KeyBindings.AddRange(_menuKeyBindings);
        _menuVersion = BuiltInScripts.ScriptsVersion;
        _menuInstalled = true;
    }

    private static Binding Loc(string key) =>
        new($"[{key}]") { Source = LocalizationSource.Instance, Mode = BindingMode.OneWay };

    private static Binding ActiveBinding(MainViewModel vm) =>
        new(nameof(MainViewModel.ProjectActive)) { Source = vm, Mode = BindingMode.OneWay };

    /// <summary>Visibility for the Butterscotch menu entries (settings-controlled).</summary>
    private static Binding ShowButterscotchBinding(MainViewModel vm) =>
        new(nameof(MainViewModel.ShowButterscotchMenu)) { Source = vm, Mode = BindingMode.OneWay };

    /// <summary>Adds a menu item with a localized header.</summary>
    private static NativeMenuItem Item(NativeMenu parent, string locKey,
        ICommand? command = null, KeyGesture? gesture = null, NativeMenu? submenu = null,
        BindingBase? isEnabled = null, BindingBase? isVisible = null)
    {
        NativeMenuItem item = new()
        {
            Command = command,
            Gesture = gesture,
            Menu = submenu,
        };
        item.Bind(NativeMenuItem.HeaderProperty, Loc(locKey));
        if (isEnabled is not null)
            item.Bind(NativeMenuItem.IsEnabledProperty, isEnabled);
        if (isVisible is not null)
            item.Bind(NativeMenuItem.IsVisibleProperty, isVisible);
        parent.Items.Add(item);
        return item;
    }

    /// <summary>Adds a menu item with a literal header (no localization key exists yet).</summary>
    private static NativeMenuItem LiteralItem(NativeMenu parent, string header,
        ICommand? command = null, KeyGesture? gesture = null)
    {
        NativeMenuItem item = new()
        {
            Header = header,
            Command = command,
            Gesture = gesture,
        };
        parent.Items.Add(item);
        return item;
    }

    /// <summary>
    /// The application menu: File / Tools / Scripts / Project / Help. Keep in sync with the WPF
    /// tool's menu in <c>UndertaleModTool/MainWindow.xaml</c>.
    /// </summary>
    private static NativeMenu BuildMenu(MainViewModel vm)
    {
        KeyModifiers modifier = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;

        NativeMenu file = new();
        Item(file, "Menu_File_New", command: new RelayCommand(vm.FileNew), gesture: new KeyGesture(Key.N, modifier));
        Item(file, "Menu_File_Open", command: new RelayCommand(vm.FileOpen), gesture: new KeyGesture(Key.O, modifier));
        Item(file, "Menu_File_Save", command: new RelayCommand(vm.FileSave), gesture: new KeyGesture(Key.S, modifier));
        Item(file, "Menu_File_Close", command: new RelayCommand(vm.FileClose));
        // Single-window (mobile) hosts cannot launch an external runner at all, so those entries
        // are left out there. The separator before them then depends on the Butterscotch group,
        // which can still be enabled in Settings on mobile.
        bool isMobile = OperatingSystem.IsAndroid();
        NativeMenuItemSeparator runnerSeparator = new();
        if (isMobile)
            runnerSeparator.Bind(NativeMenuItem.IsVisibleProperty, ShowButterscotchBinding(vm));
        file.Items.Add(runnerSeparator);

        if (!isMobile)
        {
            Item(file, "Menu_File_TempRun", command: new RelayCommand(vm.FileTempRun), gesture: new KeyGesture(Key.F5));
            Item(file, "Menu_File_RunWithDataProjectRunner", command: new RelayCommand(vm.FileRun), gesture: new KeyGesture(Key.F5, KeyModifiers.Alt));
            Item(file, "Menu_File_RunOtherRunner", command: new RelayCommand(vm.FileRunWithOther));
            file.Items.Add(new NativeMenuItemSeparator());
        }

        Item(file, "Menu_File_RunButterscotch", command: new RelayCommand(() => vm.StartButterscotchSession(false)),
            gesture: new KeyGesture(Key.F6), isVisible: ShowButterscotchBinding(vm));
        Item(file, "Menu_File_DebugButterscotch", command: new RelayCommand(() => vm.StartButterscotchSession(true)),
            gesture: new KeyGesture(Key.F6, KeyModifiers.Shift), isVisible: ShowButterscotchBinding(vm));
        Item(file, "Menu_File_ShowDebugLog", command: new RelayCommand(vm.ShowButterscotchLog),
            isVisible: ShowButterscotchBinding(vm));
        file.Items.Add(new NativeMenuItemSeparator());
        Item(file, "Menu_File_ClearAudioGroupCache", command: new RelayCommand(vm.FileClearAudioGroupCache));
        file.Items.Add(new NativeMenuItemSeparator());
        Item(file, "Menu_File_Settings", command: new RelayCommand(vm.FileSettings), gesture: new KeyGesture(Key.F4));
        Item(file, "Menu_File_Exit", command: new RelayCommand(vm.FileExit), gesture: new KeyGesture(Key.Q, modifier));

        NativeMenu tools = new();
        Item(tools, "Menu_Find_SearchInCode", command: new RelayCommand(vm.ToolsSearchInCode),
            gesture: new KeyGesture(Key.F, modifier | KeyModifiers.Shift));
        Item(tools, "Menu_Edit_FindReferences", command: new RelayCommand(vm.ToolsFindReferences));
        tools.Items.Add(new NativeMenuItemSeparator());
        Item(tools, "Menu_Tools_CompareDataFiles", command: new RelayCommand(vm.ToolsCompareDataFiles));
        Item(tools, "Menu_Tools_ApplyDataFilePatch", command: new RelayCommand(vm.ToolsApplyDataFilePatch));
        Item(tools, "Menu_Tools_InstallQmSupport", command: new RelayCommand(vm.ToolsInstallQmSupport));
        // Single-window hosts have no external editors to hand files to, so the entry is omitted.
        if (!isMobile)
            Item(tools, "Menu_Tools_OpenInExternalEditor", command: new AsyncRelayCommand(vm.ToolsOpenInExternalEditor));

        NativeMenu project = new();
        Item(project, "Menu_Project_New", command: new RelayCommand(vm.ProjectNew));
        Item(project, "Menu_Project_Open", command: new RelayCommand(vm.ProjectOpen));
        Item(project, "Menu_Project_Save", command: new RelayCommand(vm.ProjectSave), isEnabled: ActiveBinding(vm));
        project.Items.Add(new NativeMenuItemSeparator());
        Item(project, "Menu_Project_Reload", command: new RelayCommand(vm.ProjectReload), isEnabled: ActiveBinding(vm));
        project.Items.Add(new NativeMenuItemSeparator());
        Item(project, "Menu_Project_ViewUnexportedAssets", command: new RelayCommand(vm.ProjectViewUnexportedAssets), isEnabled: ActiveBinding(vm));
        project.Items.Add(new NativeMenuItemSeparator());
        Item(project, "Menu_Project_Close", command: new RelayCommand(vm.ProjectClose), isEnabled: ActiveBinding(vm));

        NativeMenu help = new();
        Item(help, "Menu_Help_CheckForUpdates", command: new RelayCommand(vm.HelpCheckForUpdates));
        help.Items.Add(new NativeMenuItemSeparator());
        Item(help, "Menu_Help_Contributors", command: new RelayCommand(vm.HelpContributors));
        Item(help, "Menu_Help_GitHub", command: new RelayCommand(vm.HelpGitHub));
        Item(help, "Menu_Help_About", command: new RelayCommand(vm.HelpAbout), gesture: new KeyGesture(Key.F1));

        NativeMenu menu = new();
        Item(menu, "Menu_File", submenu: file);
        Item(menu, "Menu_Tools", submenu: tools);
        Item(menu, "Menu_Scripts", submenu: BuiltInScripts.BuildRootMenu(vm));
        Item(menu, "Menu_Project", submenu: project);
        Item(menu, "Menu_Help", submenu: help);

        return menu;
    }

    /// <summary>
    /// Collects one key binding per menu command that carries a gesture, so the shortcuts work
    /// on platforms without a native menu bar (where menu gestures are display-only).
    /// </summary>
    private static List<KeyBinding> CollectKeyBindings(NativeMenu menu)
    {
        List<KeyBinding> bindings = [];
        Collect(menu, bindings);
        return bindings;

        static void Collect(NativeMenu menu, List<KeyBinding> bindings)
        {
            foreach (NativeMenuItemBase itemBase in menu.Items)
            {
                if (itemBase is not NativeMenuItem item)
                    continue;

                if (item.Menu is { } submenu)
                    Collect(submenu, bindings);
                else if (item.Command is { } command && item.Gesture is { } gesture)
                    bindings.Add(new KeyBinding { Gesture = gesture, Command = command });
            }
        }
    }
}
