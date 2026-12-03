using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SwiftSub.Native;
using SwiftSub.Native.Models;
using SwiftSub.ViewModels.Services;

namespace SwiftSub.ViewModels;

public enum ShellTab
{
    Generator = 0,
    Configs = 1,
    Settings = 2,
}

public sealed record ToastNotification(ToastSeverity Severity, string Message, DateTimeOffset CreatedAt);

/// <summary>
/// Top-level shell ViewModel managing navigation tabs, 3-state theme, global Toast notifications,
/// engine lifecycle, and UI-thread-marshaled <see cref="EngineEvent"/> distribution.
/// Uses C# 14 partial properties for CommunityToolkit.Mvvm (zero MVVMTK0045 warnings).
/// </summary>
public sealed partial class MainShellViewModel : ObservableObject, IDisposable
{
    private readonly IEngineClient _engine;
    private readonly IDispatcherService _dispatcher;
    private readonly IThemeService _themeService;
    private readonly Lock _eventQueueLock = new();
    private readonly Queue<EngineEvent> _pendingEvents = new();
    private bool _eventDrainScheduled;
    private bool _subscribed;
    private bool _disposed;

    public event EventHandler<EngineEvent>? EngineEventDispatched;

    [ObservableProperty]
    public partial string CoreVersion { get; set; } = "未加载";

    [ObservableProperty]
    public partial uint SupportedRegionCount { get; set; }

    [ObservableProperty]
    public partial string StatusMessage { get; set; } = "正在连接 Rust 核心引擎...";

    [ObservableProperty]
    public partial bool HasError { get; set; }

    [ObservableProperty]
    public partial ShellTab SelectedTab { get; set; } = ShellTab.Generator;

    [ObservableProperty]
    public partial ThemeMode ThemeMode { get; set; } = ThemeMode.System;

    [ObservableProperty]
    public partial bool IsEngineStarted { get; set; }

    [ObservableProperty]
    public partial bool ServerRunning { get; set; }

    [ObservableProperty]
    public partial ushort ServerPort { get; set; }

    [ObservableProperty]
    public partial string? BootNotice { get; set; }

    [ObservableProperty]
    public partial bool IsRefreshingSubscriptions { get; set; }

    [ObservableProperty]
    public partial bool IsToastOpen { get; set; }

    [ObservableProperty]
    public partial ToastSeverity ToastSeverity { get; set; } = ToastSeverity.Info;

    [ObservableProperty]
    public partial string ToastMessage { get; set; } = string.Empty;

    [ObservableProperty]
    public partial ulong ToastSequence { get; set; }

    public MainShellViewModel(IEngineClient engine)
        : this(engine, new ImmediateDispatcherService(), new NullThemeService())
    {
    }

    public MainShellViewModel(
        IEngineClient engine,
        IDispatcherService dispatcher,
        IThemeService themeService)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _themeService = themeService ?? throw new ArgumentNullException(nameof(themeService));
        LoadRuntimeInfo();
    }

    public EngineBootResult StartEngine(EngineBootOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (!_subscribed)
        {
            _engine.EventReceived += OnNativeEngineEvent;
            _subscribed = true;
        }

        var boot = _engine.Start(options);
        IsEngineStarted = true;
        ServerRunning = boot.ServerStatus.Running;
        ServerPort = boot.ServerStatus.Port;
        ThemeMode = boot.Settings.ThemeMode;
        _themeService.ApplyTheme(ThemeMode);

        var notices = new List<string>();
        if (!string.IsNullOrWhiteSpace(boot.RestoreNotice))
        {
            notices.Add(boot.RestoreNotice);
        }

        if (!string.IsNullOrWhiteSpace(boot.StoreWarning))
        {
            notices.Add(boot.StoreWarning);
        }

        if (!string.IsNullOrWhiteSpace(boot.ServerStatus.Error))
        {
            notices.Add($"本地订阅服务异常：{boot.ServerStatus.Error}");
        }

        BootNotice = notices.Count > 0 ? string.Join(" · ", notices) : null;
        if (BootNotice is not null)
        {
            ShowToast(ToastSeverity.Warning, BootNotice);
        }

        return boot;
    }

    public void ShowToast(ToastSeverity severity, string message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return;
        }

        ToastSeverity = severity;
        ToastMessage = message;
        IsToastOpen = true;
        ToastSequence++;
    }

    [RelayCommand]
    public void DismissToast()
    {
        IsToastOpen = false;
    }

    [RelayCommand]
    public void SelectTab(ShellTab tab)
    {
        SelectedTab = tab;
    }

    [RelayCommand]
    public void CycleTheme()
    {
        var next = ThemeMode switch
        {
            ThemeMode.System => ThemeMode.Light,
            ThemeMode.Light => ThemeMode.Dark,
            _ => ThemeMode.System,
        };
        SetTheme(next);
    }

    public void SetTheme(ThemeMode mode)
    {
        ThemeMode = mode;
        _themeService.ApplyTheme(mode);

        if (_engine.IsStarted)
        {
            try
            {
                _engine.SetThemeMode(mode);
            }
            catch (SwiftSubEngineException ex)
            {
                ShowToast(ToastSeverity.Error, $"保存外观设置失败：{ex.Message}");
            }
        }
    }

    [RelayCommand]
    public void LoadRuntimeInfo()
    {
        try
        {
            var info = _engine.GetRuntimeInfo();
            CoreVersion = info.CoreVersion;
            SupportedRegionCount = info.SupportedRegionCount;
            HasError = false;
            StatusMessage = $"已连接 swiftsub_ffi.dll · swiftsub-core v{info.CoreVersion} · 支持 {info.SupportedRegionCount} 个内置地区";
        }
        catch (SwiftSubEngineException ex)
        {
            HasError = true;
            StatusMessage = $"引擎调用失败 ({ex.Kind}): {ex.Message}";
        }
        catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
        {
            HasError = true;
            StatusMessage = $"无法加载 swiftsub_ffi.dll: {ex.Message}";
        }
    }

    [RelayCommand]
    public void RunErrorMappingCheck()
    {
        try
        {
            _ = _engine.PingErrorMapping(triggerValidationError: true);
            HasError = true;
            StatusMessage = "预期触发校验异常，但调用返回了成功。";
        }
        catch (SwiftSubEngineException ex) when (ex.Kind == EngineErrorKind.Validation)
        {
            HasError = false;
            StatusMessage = $"FFI 异常映射正常 · Field={ex.Field}, Line={ex.Line}: {ex.Message}";
        }
        catch (SwiftSubEngineException ex)
        {
            HasError = true;
            StatusMessage = $"收到非预期错误类型 ({ex.Kind}): {ex.Message}";
        }
    }

    public void PrepareCloseAndShutdown()
    {
        if (_subscribed)
        {
            _engine.EventReceived -= OnNativeEngineEvent;
            _subscribed = false;
        }

        if (!_engine.IsStarted)
        {
            return;
        }

        try
        {
            _engine.PrepareClose();
        }
        catch (SwiftSubEngineException)
        {
            // Continue with shutdown even if draft flush reported a warning.
        }
        finally
        {
            _engine.Shutdown();
            IsEngineStarted = false;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        PrepareCloseAndShutdown();
    }

    private void OnNativeEngineEvent(object? sender, EngineEvent ev)
    {
        // Strictly enqueue onto UI thread and return immediately to avoid deadlocking Rust workers.
        // Coalesce bursts into a single drain pass so back-to-back StateChanged events never thrash the UI.
        bool shouldSchedule;
        lock (_eventQueueLock)
        {
            if (_disposed)
            {
                return;
            }

            _pendingEvents.Enqueue(ev);
            shouldSchedule = !_eventDrainScheduled;
            if (shouldSchedule)
            {
                _eventDrainScheduled = true;
            }
        }

        if (shouldSchedule && !_dispatcher.TryEnqueue(DrainPendingEventsOnUiThread))
        {
            // Dispatcher refused the callback (e.g. shutting down or not yet attached);
            // clear the scheduled flag so future events can still schedule once attached.
            lock (_eventQueueLock)
            {
                _eventDrainScheduled = false;
            }
        }
    }

    private void DrainPendingEventsOnUiThread()
    {
        List<EngineEvent> batch;
        lock (_eventQueueLock)
        {
            _eventDrainScheduled = false;
            if (_disposed || _pendingEvents.Count == 0)
            {
                _pendingEvents.Clear();
                return;
            }

            batch = new List<EngineEvent>(_pendingEvents.Count);
            while (_pendingEvents.Count > 0)
            {
                batch.Add(_pendingEvents.Dequeue());
            }
        }

        // Deduplicate identical StateChanged domains within the same UI batch while preserving order of all other events.
        HashSet<StateDomain>? seenDomains = null;
        var hasNodesDomain = false;
        foreach (var ev in batch)
        {
            if (ev is EngineEvent.StateChanged { Domain: StateDomain.NodesAndSubscriptions })
            {
                hasNodesDomain = true;
                break;
            }
        }

        foreach (var ev in batch)
        {
            if (ev is EngineEvent.StateChanged stateChanged)
            {
                seenDomains ??= [];
                if (!seenDomains.Add(stateChanged.Domain))
                {
                    continue;
                }

                // NodesAndSubscriptions triggers RefreshAll() (nodes + workspace), so a trailing
                // GeneratorWorkspace change in the same burst is already covered.
                if (hasNodesDomain && stateChanged.Domain == StateDomain.GeneratorWorkspace)
                {
                    continue;
                }
            }

            HandleEngineEventOnUiThread(ev);
        }
    }

    private void HandleEngineEventOnUiThread(EngineEvent ev)
    {
        switch (ev)
        {
            case EngineEvent.Toast toast:
                ShowToast(toast.Severity, toast.Message);
                break;

            case EngineEvent.RefreshStateChanged refresh:
                IsRefreshingSubscriptions = refresh.ActiveSubIds.Count > 0 || refresh.QueuedSubIds.Count > 0;
                break;

            case EngineEvent.ClashImportVerified verify:
                ShowToast(verify.Pulled ? ToastSeverity.Success : ToastSeverity.Warning, verify.Message);
                break;

            case EngineEvent.StateChanged { Domain: StateDomain.ServerAndLan }:
                if (_engine.IsStarted)
                {
                    try
                    {
                        var st = _engine.GetServerStatus();
                        ServerRunning = st.Running;
                        ServerPort = st.Port;
                    }
                    catch (SwiftSubEngineException)
                    {
                    }
                }
                break;
        }

        EngineEventDispatched?.Invoke(this, ev);
    }
}
