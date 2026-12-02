using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SwiftSub.Native;
using SwiftSub.Native.Models;
using SwiftSub.ViewModels.Generator;
using SwiftSub.ViewModels.Services;

namespace SwiftSub.ViewModels.Configs;

/// <summary>
/// ViewModel for the「我的配置」library page: listing saved generated &amp; YAML configs,
/// LAN sharing toggle, YAML file import, revision history/rollback, token rotation, and smart edit routing.
/// </summary>
public sealed partial class ConfigsLibraryViewModel : ObservableObject, IDisposable
{
    private readonly IEngineClient _engine;
    private readonly MainShellViewModel _shell;
    private readonly GeneratorViewModel _generator;
    private readonly IClipboardService _clipboard;
    private bool _disposed;

    public event EventHandler<OpenSavedConfigResult>? OpenSavedEditorRequested;

    [ObservableProperty]
    public partial bool LanEnabled { get; set; }

    [ObservableProperty]
    public partial string? ActiveLanHost { get; set; }

    [ObservableProperty]
    public partial bool IsImportingToClash { get; set; }

    [ObservableProperty]
    public partial string? ErrorMessage { get; set; }

    public ObservableCollection<SavedConfigCard> Configs { get; } = [];

    public string ConfigCountText => $"共 {Configs.Count} 份";
    public bool HasConfigs => Configs.Count > 0;
    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);

    public ConfigsLibraryViewModel(
        IEngineClient engine,
        MainShellViewModel shell,
        GeneratorViewModel generator,
        IClipboardService clipboard)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _shell = shell ?? throw new ArgumentNullException(nameof(shell));
        _generator = generator ?? throw new ArgumentNullException(nameof(generator));
        _clipboard = clipboard ?? throw new ArgumentNullException(nameof(clipboard));

        _shell.EngineEventDispatched += OnEngineEventDispatched;
    }

    public void Refresh()
    {
        if (!_engine.IsStarted)
        {
            return;
        }

        try
        {
            var prevCountText = ConfigCountText;
            var prevHasConfigs = HasConfigs;

            var status = _engine.GetServerStatus();
            LanEnabled = status.BindLan;
            ActiveLanHost = status.ActiveLanHost;

            var items = _engine.ListSavedConfigs();
            CollectionSync.ReconcileByKey(Configs, items, c => c.Id, StringComparer.Ordinal);

            if (!string.Equals(prevCountText, ConfigCountText, StringComparison.Ordinal))
            {
                OnPropertyChanged(nameof(ConfigCountText));
            }

            if (prevHasConfigs != HasConfigs)
            {
                OnPropertyChanged(nameof(HasConfigs));
            }
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    public void SetLanEnabled(bool enabled)
    {
        if (!_engine.IsStarted)
        {
            return;
        }

        try
        {
            ErrorMessage = null;
            var status = _engine.SetServerLanEnabled(enabled);
            LanEnabled = status.BindLan;
            ActiveLanHost = status.ActiveLanHost;
            Refresh();
            _shell.ShowToast(ToastSeverity.Info, enabled ? "已开启局域网订阅导入" : "已关闭局域网订阅导入");
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorMessage = ex.Message;
            Refresh();
        }
    }

    public SavedConfigCard? ImportYamlFile(string filePath, string? name = null)
    {
        try
        {
            ErrorMessage = null;
            var card = _engine.ImportYamlConfigFile(filePath, name);
            Refresh();
            _shell.ShowToast(ToastSeverity.Success, $"已导入配置「{card.Name}」");
            return card;
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorMessage = ex.Message;
            _shell.ShowToast(ToastSeverity.Error, ex.Message);
            return null;
        }
    }

    public OpenSavedConfigResult? OpenConfigForEdit(string configId)
    {
        try
        {
            ErrorMessage = null;
            var result = _engine.OpenSavedConfigForEdit(configId);
            if (!string.IsNullOrWhiteSpace(result.Warning))
            {
                _shell.ShowToast(ToastSeverity.Warning, result.Warning);
            }

            if (result.Route == OpenSavedConfigRoute.GeneratorWorkspace)
            {
                _generator.RefreshAll();
                _shell.SelectTab(ShellTab.Generator);
            }
            else
            {
                OpenSavedEditorRequested?.Invoke(this, result);
            }

            return result;
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorMessage = ex.Message;
            _shell.ShowToast(ToastSeverity.Error, ex.Message);
            return null;
        }
    }

    public void DeleteConfig(string configId)
    {
        try
        {
            ErrorMessage = null;
            _engine.DeleteSavedConfig(configId);
            Refresh();
            _generator.RefreshWorkspace();
            _shell.ShowToast(ToastSeverity.Info, "已删除保存的配置并撤销其订阅地址");
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorMessage = ex.Message;
            _shell.ShowToast(ToastSeverity.Error, ex.Message);
        }
    }

    public SavedConfigCard? RotateToken(string configId)
    {
        try
        {
            ErrorMessage = null;
            var rotated = _engine.RotateSavedConfigToken(configId);
            Refresh();
            _generator.RefreshWorkspace();
            _shell.ShowToast(ToastSeverity.Success, $"已轮换「{rotated.Name}」的订阅链接，旧链接立即失效");
            return rotated;
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorMessage = ex.Message;
            _shell.ShowToast(ToastSeverity.Error, ex.Message);
            return null;
        }
    }

    public IReadOnlyList<ConfigRevision> ListRevisions(string configId) =>
        _engine.ListConfigRevisions(configId);

    public SavedConfigCard? RollbackRevision(string configId, long revisionId)
    {
        try
        {
            ErrorMessage = null;
            var card = _engine.RollbackConfigRevision(configId, revisionId);
            Refresh();
            _generator.RefreshWorkspace();
            _shell.ShowToast(ToastSeverity.Success, $"已恢复「{card.Name}」到所选历史版本（订阅地址保持不变）");
            return card;
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorMessage = ex.Message;
            _shell.ShowToast(ToastSeverity.Error, ex.Message);
            return null;
        }
    }

    public async Task ImportToClashAsync(string configId)
    {
        if (IsImportingToClash || !_engine.IsStarted)
        {
            return;
        }

        IsImportingToClash = true;
        ErrorMessage = null;
        try
        {
            await Task.Run(() => _engine.ImportToClashVerge(configId)).ConfigureAwait(true);
            _shell.ShowToast(ToastSeverity.Info, "已唤起 Clash Verge 导入该配置，等待拉取确认…");
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorMessage = ex.Message;
            _shell.ShowToast(ToastSeverity.Error, ex.Message);
        }
        finally
        {
            IsImportingToClash = false;
        }
    }

    public void CopyUrl(string url, string label)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return;
        }

        _clipboard.SetText(url);
        _shell.ShowToast(ToastSeverity.Success, $"已复制{label}");
    }

    public QrSvgResult EncodeQrSvg(string content) => _engine.EncodeQrSvg(content);

    [RelayCommand]
    public void ClearError() => ErrorMessage = null;

    partial void OnErrorMessageChanged(string? value) => OnPropertyChanged(nameof(HasError));

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _shell.EngineEventDispatched -= OnEngineEventDispatched;
    }

    private void OnEngineEventDispatched(object? sender, EngineEvent ev)
    {
        if (ev is EngineEvent.StateChanged { Domain: StateDomain.SavedConfigs or StateDomain.ServerAndLan })
        {
            Refresh();
        }
    }
}
