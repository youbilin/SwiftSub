using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using CommunityToolkit.Mvvm.Input;
using H.NotifyIcon;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using SwiftSub.Native;
using SwiftSub.ViewModels;
using SwiftSub.ViewModels.Generator;
using SwiftSub.WinUI.Services;
using SwiftSub.WinUI.Views.Configs;
using SwiftSub.WinUI.Views.Generator;
using SwiftSub.WinUI.Views.Settings;
using Windows.Graphics;
using Windows.System;
using Windows.UI.Core;

namespace SwiftSub.WinUI.Shell;

[SuppressMessage("Design", "CA1001:Types that own disposable fields should be disposable", Justification = "WinUI Window cleans up TrayIconController in the Closed event handler.")]
public sealed partial class MainWindow : Window
{
    public MainShellViewModel ViewModel { get; }
    public FrameworkElement RootElement => ShellRoot;
    public IRelayCommand RestoreWindowCommand { get; }

    private readonly IEngineClient _engine;
    private readonly GeneratorViewModel _generator;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _toastTimer;
    private TrayIconController? _trayController;
    private bool _forceExit;

    public MainWindow(
        MainShellViewModel viewModel,
        IEngineClient engine,
        GeneratorViewModel generator)
    {
        ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _generator = generator ?? throw new ArgumentNullException(nameof(generator));
        RestoreWindowCommand = new RelayCommand(RestoreAndActivate);

        InitializeComponent();
        ContentFrame.CacheSize = 4;

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = 1024;
            presenter.PreferredMinimumHeight = 680;
        }

        AppWindow.Resize(new SizeInt32(1180, 760));
        AppWindow.Closing += AppWindow_Closing;

        _toastTimer = DispatcherQueue.CreateTimer();
        _toastTimer.Interval = TimeSpan.FromSeconds(3.2);
        _toastTimer.IsRepeating = false;
        _toastTimer.Tick += (_, _) => ViewModel.DismissToast();

        ViewModel.PropertyChanged += OnShellViewModelPropertyChanged;
        Closed += (_, _) =>
        {
            _toastTimer.Stop();
            AppWindow.Closing -= AppWindow_Closing;
            ViewModel.PropertyChanged -= OnShellViewModelPropertyChanged;
            _trayController?.Dispose();
            _trayController = null;
        };
    }

    public void InitializeTrayIcon(bool startMinimized)
    {
        _trayController = new TrayIconController(TrayIcon);
        _trayController.Initialize(
            startMinimized,
            TrayOpen_Click,
            TrayCopyCurrentUrl_Click,
            TrayRefreshAll_Click,
            TrayExit_Click);
    }

    public void NavigateToInitialTab()
    {
        NavigateForTab(ViewModel.SelectedTab);
    }

    public void HideToTrayWithEfficiencyMode()
    {
        this.Hide(enableEfficiencyMode: true);
    }

    public void RestoreAndActivate()
    {
        this.Show(disableEfficiencyMode: true);
        if (AppWindow.Presenter is OverlappedPresenter presenter && presenter.State == OverlappedPresenterState.Minimized)
        {
            presenter.Restore();
        }

        Activate();
    }

    public void RequestExplicitExit()
    {
        _forceExit = true;
        _trayController?.Dispose();
        _trayController = null;
        Close();
    }

    private void AppWindow_Closing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_forceExit)
        {
            return;
        }

        var closeToTray = _engine.IsStarted && _engine.GetAppSettings().CloseToTray;
        if (closeToTray)
        {
            args.Cancel = true;
            HideToTrayWithEfficiencyMode();
        }
    }

    private void TrayOpen_Click(object sender, RoutedEventArgs e) => RestoreAndActivate();

    private void TrayCopyCurrentUrl_Click(object sender, RoutedEventArgs e)
    {
        _generator.RefreshWorkspace();
        if (_generator.HasLocalUrl)
        {
            _generator.CopyLocalUrl();
        }
        else
        {
            RestoreAndActivate();
            ViewModel.ShowToast(Native.Models.ToastSeverity.Warning, "当前工作区尚未保存配置，无法复制订阅链接");
        }
    }

    private void TrayRefreshAll_Click(object sender, RoutedEventArgs e)
    {
        if (_engine.IsStarted)
        {
            _generator.RefreshAllSubscriptions();
        }
    }

    private void TrayExit_Click(object sender, RoutedEventArgs e) => RequestExplicitExit();

    private void OnShellViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainShellViewModel.SelectedTab))
        {
            NavigateForTab(ViewModel.SelectedTab);
        }
        else if (e.PropertyName == nameof(MainShellViewModel.ToastSequence) && ViewModel.IsToastOpen)
        {
            _toastTimer.Stop();
            _toastTimer.Start();
        }
    }

    private void NavigateForTab(ShellTab tab)
    {
        var targetType = tab switch
        {
            ShellTab.Generator => typeof(GeneratorPage),
            ShellTab.Configs => typeof(ConfigsLibraryPage),
            ShellTab.Settings => typeof(SettingsPage),
            _ => typeof(GeneratorPage),
        };

        if (ContentFrame.CurrentSourcePageType != targetType)
        {
            ContentFrame.Navigate(targetType, null, new SuppressNavigationTransitionInfo());
            if (ContentFrame.BackStackDepth > 0)
            {
                ContentFrame.BackStack.Clear();
            }
        }

        SyncNavTabStates(tab);
    }

    private void SyncNavTabStates(ShellTab tab)
    {
        GeneratorTabButton.IsChecked = tab == ShellTab.Generator;
        ConfigsTabButton.IsChecked = tab == ShellTab.Configs;
        SettingsTabButton.IsChecked = tab == ShellTab.Settings;
    }

    private void GeneratorTab_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.SelectTab(ShellTab.Generator);
        NavigateForTab(ShellTab.Generator);
    }

    private void ConfigsTab_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.SelectTab(ShellTab.Configs);
        NavigateForTab(ShellTab.Configs);
    }

    private void SettingsTab_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.SelectTab(ShellTab.Settings);
        NavigateForTab(ShellTab.Settings);
    }

    private void ShellRoot_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (ShellRoot.XamlRoot is null
            || VisualTreeHelper.GetOpenPopupsForXamlRoot(ShellRoot.XamlRoot).Any(p => p.Child is ContentDialog))
        {
            return;
        }

        if (ContentFrame.Content is not IShortcutHandlerPage handler)
        {
            return;
        }

        var ctrlDown = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control)
            .HasFlag(CoreVirtualKeyStates.Down);
        var shiftDown = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift)
            .HasFlag(CoreVirtualKeyStates.Down);

        if (ctrlDown && e.Key == VirtualKey.S)
        {
            if (handler.HandleSaveShortcut()) e.Handled = true;
            return;
        }

        if (ctrlDown && e.Key == VirtualKey.F)
        {
            if (handler.HandleFindShortcut()) e.Handled = true;
            return;
        }

        if (ctrlDown && e.Key == VirtualKey.Z && !IsTextInputFocused())
        {
            if (shiftDown ? handler.HandleRedoShortcut() : handler.HandleUndoShortcut()) e.Handled = true;
            return;
        }

        if (ctrlDown && e.Key == VirtualKey.Y && !IsTextInputFocused())
        {
            if (handler.HandleRedoShortcut()) e.Handled = true;
            return;
        }

        if (e.Key == VirtualKey.Escape && !IsTextInputFocused())
        {
            if (handler.HandleEscapeShortcut()) e.Handled = true;
        }
    }

    private bool IsTextInputFocused()
    {
        var focused = FocusManager.GetFocusedElement(ShellRoot.XamlRoot);
        return focused is TextBox or PasswordBox or RichEditBox or AutoSuggestBox;
    }
}
