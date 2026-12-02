using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SwiftSub.Native;
using SwiftSub.Native.Models;
using SwiftSub.ViewModels.Services;

namespace SwiftSub.ViewModels.Configs;

public enum SavedEditorTab
{
    Groups = 0,
    Rules = 1,
    BasicSettings = 2,
}

/// <summary>
/// ViewModel for the independent visual YAML config editor (<c>SavedConfigEditorPage</c>),
/// supporting 32-step Undo/Redo, external file conflict &amp; corrupt draft recovery,
/// multi-source node sync, sing-box JSON export, and Mihomo core validation.
/// </summary>
public sealed partial class SavedConfigEditorViewModel : ObservableObject, IDisposable
{
    private readonly IEngineClient _engine;
    private readonly MainShellViewModel _shell;
    private readonly IClipboardService _clipboard;
    private bool _disposed;

    public event EventHandler? SnapshotApplied;

    [ObservableProperty]
    public partial string ConfigId { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Name { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool Dirty { get; set; }

    [ObservableProperty]
    public partial bool ExternalChange { get; set; }

    [ObservableProperty]
    public partial bool CorruptDraft { get; set; }

    [ObservableProperty]
    public partial bool CanUndo { get; set; }

    [ObservableProperty]
    public partial bool CanRedo { get; set; }

    [ObservableProperty]
    public partial bool IsSaving { get; set; }

    [ObservableProperty]
    public partial bool IsImportingToClash { get; set; }

    [ObservableProperty]
    public partial bool IsCheckingMihomo { get; set; }

    [ObservableProperty]
    public partial string? MihomoCheckSummary { get; set; }

    [ObservableProperty]
    public partial bool MihomoCheckOk { get; set; }

    [ObservableProperty]
    public partial string? ErrorMessage { get; set; }

    [ObservableProperty]
    public partial string? LocalUrl { get; set; }

    [ObservableProperty]
    public partial string? LanUrl { get; set; }

    [ObservableProperty]
    public partial SavedEditorTab ActiveTab { get; set; } = SavedEditorTab.Groups;

    [ObservableProperty]
    public partial string NodeSearchQuery { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? ExpandedGroupName { get; set; }

    [ObservableProperty]
    public partial string NewGroupName { get; set; } = string.Empty;

    // Basic YAML Settings fields
    [ObservableProperty]
    public partial string MixedPortText { get; set; } = "7890";

    [ObservableProperty]
    public partial string Mode { get; set; } = "rule";

    [ObservableProperty]
    public partial string LogLevel { get; set; } = "info";

    [ObservableProperty]
    public partial bool AllowLan { get; set; }

    [ObservableProperty]
    public partial bool DnsEnabled { get; set; }

    public ObservableCollection<SavedDocNode> AllNodes { get; } = [];
    public ObservableCollection<SavedDocNode> FilteredNodes { get; } = [];
    public ObservableCollection<SavedDocGroup> Groups { get; } = [];
    public ObservableCollection<string> Rules { get; } = [];
    public ObservableCollection<string> DisabledRules { get; } = [];

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);
    public bool HasMihomoResult => !string.IsNullOrWhiteSpace(MihomoCheckSummary);
    public bool HasLocalUrl => !string.IsNullOrWhiteSpace(LocalUrl);
    public bool HasLanUrl => !string.IsNullOrWhiteSpace(LanUrl);
    public string StatusSummary => Dirty ? "有未保存修改" : "已与磁盘同步";
    public string NodeCountBadge => $"{AllNodes.Count(n => n.Enabled)}/{AllNodes.Count}";

    public SavedConfigEditorViewModel(
        IEngineClient engine,
        MainShellViewModel shell,
        IClipboardService clipboard)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _shell = shell ?? throw new ArgumentNullException(nameof(shell));
        _clipboard = clipboard ?? throw new ArgumentNullException(nameof(clipboard));

        _shell.EngineEventDispatched += OnEngineEventDispatched;
    }

    public void LoadActiveSession()
    {
        if (!_engine.IsStarted)
        {
            return;
        }

        try
        {
            ErrorMessage = null;
            MihomoCheckSummary = null;
            var snap = _engine.GetSavedEditorSnapshot();
            ApplySnapshot(snap);
            RefreshUrls();
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    public void ApplySnapshot(SavedEditorSnapshot snap)
    {
        ArgumentNullException.ThrowIfNull(snap);

        ConfigId = snap.ConfigId;
        Name = snap.Name;
        Dirty = snap.Dirty;
        ExternalChange = snap.ExternalChange;
        CorruptDraft = snap.CorruptDraft;
        CanUndo = snap.CanUndo;
        CanRedo = snap.CanRedo;
        ErrorMessage = snap.Error;

        MixedPortText = snap.MixedPort?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        Mode = string.IsNullOrWhiteSpace(snap.Mode) ? "rule" : snap.Mode;
        LogLevel = string.IsNullOrWhiteSpace(snap.LogLevel) ? "info" : snap.LogLevel;
        AllowLan = snap.AllowLan;
        DnsEnabled = snap.DnsEnabled;

        CollectionSync.ReconcileByKey(AllNodes, snap.Nodes, n => n.Name, StringComparer.Ordinal);
        RebuildFilteredNodes();
        CollectionSync.ReconcileByKey(Groups, snap.Groups, g => g.Name, StringComparer.Ordinal);
        CollectionSync.ReconcileSequence(Rules, snap.Rules);
        CollectionSync.ReconcileSequence(DisabledRules, snap.DisabledRules);

        OnPropertyChanged(nameof(StatusSummary));
        OnPropertyChanged(nameof(NodeCountBadge));
        SnapshotApplied?.Invoke(this, EventArgs.Empty);
    }

    private void RefreshUrls()
    {
        if (!_engine.IsStarted || string.IsNullOrWhiteSpace(ConfigId))
        {
            return;
        }

        var card = _engine.ListSavedConfigs().FirstOrDefault(c => c.Id == ConfigId);
        LocalUrl = card?.LocalUrl;
        LanUrl = card?.LanUrl;
        OnPropertyChanged(nameof(HasLocalUrl));
        OnPropertyChanged(nameof(HasLanUrl));
    }

    // -------------------------------------------------------------------------
    // Mutations & Undo/Redo
    // -------------------------------------------------------------------------

    public bool Mutate(SavedEditorAction action)
    {
        try
        {
            ErrorMessage = null;
            var snap = _engine.SavedEditorMutate(action);
            ApplySnapshot(snap);
            return true;
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorMessage = ex.Message;
            return false;
        }
    }

    [RelayCommand]
    public void Undo()
    {
        if (!CanUndo)
        {
            return;
        }

        try
        {
            ErrorMessage = null;
            var snap = _engine.SavedEditorUndo(redo: false);
            ApplySnapshot(snap);
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    [RelayCommand]
    public void Redo()
    {
        if (!CanRedo)
        {
            return;
        }

        try
        {
            ErrorMessage = null;
            var snap = _engine.SavedEditorUndo(redo: true);
            ApplySnapshot(snap);
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    public void CommitName(string newName)
    {
        var trimmed = newName.Trim();
        if (!string.IsNullOrEmpty(trimmed) && !string.Equals(trimmed, Name, StringComparison.Ordinal))
        {
            Mutate(new SavedEditorAction.SetName(trimmed));
        }
    }

    [RelayCommand]
    public void AddGroup()
    {
        var trimmed = NewGroupName.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            ErrorMessage = "请输入策略组名称";
            return;
        }

        if (Mutate(new SavedEditorAction.AddGroup(trimmed)))
        {
            NewGroupName = string.Empty;
            ExpandedGroupName = trimmed;
            _shell.ShowToast(ToastSeverity.Success, $"已新建策略组「{trimmed}」");
        }
    }

    [RelayCommand]
    public void ApplyBasicSettings()
    {
        if (Mutate(new SavedEditorAction.SetBasicSettings(MixedPortText.Trim(), Mode.Trim(), LogLevel.Trim(), AllowLan, DnsEnabled)))
        {
            _shell.ShowToast(ToastSeverity.Success, "已更新基础设置（尚未保存到磁盘）");
        }
    }

    // -------------------------------------------------------------------------
    // Save / External Conflict / Corrupt Draft / Raw YAML
    // -------------------------------------------------------------------------

    [RelayCommand]
    public void SaveCurrent() => Save(saveAsNew: false, newName: null, acceptExternal: false);

    [RelayCommand]
    public void ForceOverwriteExternal() => Save(saveAsNew: false, newName: null, acceptExternal: true);

    public bool Save(bool saveAsNew, string? newName, bool acceptExternal)
    {
        if (IsSaving || !_engine.IsStarted)
        {
            return false;
        }

        IsSaving = true;
        ErrorMessage = null;
        try
        {
            var card = _engine.SavedEditorSave(saveAsNew, newName, acceptExternal);
            var snap = _engine.GetSavedEditorSnapshot();
            ApplySnapshot(snap);
            LocalUrl = card.LocalUrl;
            LanUrl = card.LanUrl;
            OnPropertyChanged(nameof(HasLocalUrl));
            OnPropertyChanged(nameof(HasLanUrl));
            _shell.ShowToast(ToastSeverity.Success, saveAsNew ? $"已另存为「{card.Name}」" : $"已保存配置「{card.Name}」");
            return true;
        }
        catch (SwiftSubEngineException ex) when (ex.Kind == EngineErrorKind.ExternalFileConflict)
        {
            ExternalChange = true;
            ErrorMessage = ex.Message;
            _shell.ShowToast(ToastSeverity.Warning, "检测到磁盘 YAML 已被外部修改，请选择载入或覆盖保存");
            return false;
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorMessage = ex.Message;
            _shell.ShowToast(ToastSeverity.Error, ex.Message);
            return false;
        }
        finally
        {
            IsSaving = false;
        }
    }

    [RelayCommand]
    public void ReloadExternal()
    {
        try
        {
            ErrorMessage = null;
            var snap = _engine.SavedEditorReloadExternal();
            ApplySnapshot(snap);
            _shell.ShowToast(ToastSeverity.Info, "已载入磁盘上的最新外部文件修改");
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    [RelayCommand]
    public void DiscardCorruptDraft()
    {
        try
        {
            ErrorMessage = null;
            var snap = _engine.SavedEditorDiscardCorruptDraft();
            ApplySnapshot(snap);
            _shell.ShowToast(ToastSeverity.Info, "已放弃损坏草稿并恢复磁盘配置");
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    public string GetRawYaml() => _engine.SavedEditorGetRawYaml();

    public void ApplyRawYaml(string yaml)
    {
        var snap = _engine.SavedEditorApplyRawYaml(yaml);
        ApplySnapshot(snap);
        _shell.ShowToast(ToastSeverity.Success, "已应用完整 YAML 修改");
    }

    public void ImportNodesFromSource(long subId, bool replaceRemoved)
    {
        var snap = _engine.SavedEditorImportFromSource(subId, replaceRemoved);
        ApplySnapshot(snap);
        _shell.ShowToast(ToastSeverity.Success, "已从订阅源同步节点到当前配置");
    }

    public SubscriptionsDialogSnapshot GetSubscriptionsSnapshot() =>
        _engine.GetSubscriptionsAndLogs(10);

    public IReadOnlyList<RuleCatalogCandidate> SearchRuleCatalog(string targetGroup, string? sourceFilter, string? query) =>
        _engine.SearchRuleCatalog(targetGroup, sourceFilter, query);

    public IReadOnlyList<ConfigRevision> ListRevisions() =>
        _engine.ListConfigRevisions(ConfigId);

    public void RollbackRevision(long revisionId)
    {
        var card = _engine.RollbackConfigRevision(ConfigId, revisionId);
        // Re-open the rolled-back document in the editor
        _ = _engine.OpenSavedConfigForEdit(card.Id);
        LoadActiveSession();
        _shell.ShowToast(ToastSeverity.Success, $"已恢复「{card.Name}」到所选历史版本");
    }

    public string ExportSingboxJson(string destPath)
    {
        var json = _engine.ExportSingboxJson(destPath, ConfigId);
        _shell.ShowToast(ToastSeverity.Success, $"已导出 sing-box 配置至 {Path.GetFileName(destPath)}");
        return json;
    }

    [RelayCommand]
    public void RunMihomoCheck()
    {
        if (IsCheckingMihomo || !_engine.IsStarted)
        {
            return;
        }

        try
        {
            IsCheckingMihomo = true;
            MihomoCheckSummary = null;
            var yaml = _engine.SavedEditorGetRawYaml();
            _engine.RunMihomoCheck(yaml);
        }
        catch (SwiftSubEngineException ex)
        {
            IsCheckingMihomo = false;
            MihomoCheckOk = false;
            MihomoCheckSummary = ex.Message;
            ErrorMessage = ex.Message;
        }
    }

    [RelayCommand]
    public async Task ImportToClashAsync()
    {
        if (IsImportingToClash || !_engine.IsStarted || string.IsNullOrWhiteSpace(ConfigId))
        {
            return;
        }

        IsImportingToClash = true;
        ErrorMessage = null;
        try
        {
            await Task.Run(() => _engine.ImportToClashVerge(ConfigId)).ConfigureAwait(true);
            _shell.ShowToast(ToastSeverity.Info, "已唤起 Clash Verge 导入该配置…");
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsImportingToClash = false;
        }
    }

    [RelayCommand]
    public void CopyLocalUrl()
    {
        if (!string.IsNullOrWhiteSpace(LocalUrl))
        {
            _clipboard.SetText(LocalUrl);
            _shell.ShowToast(ToastSeverity.Success, "已复制本机订阅地址");
        }
    }

    public QrSvgResult EncodeQrSvg(string content) => _engine.EncodeQrSvg(content);

    public bool TryDismissInlineOverlay()
    {
        if (ExpandedGroupName is not null)
        {
            ExpandedGroupName = null;
            return true;
        }

        return false;
    }

    partial void OnNodeSearchQueryChanged(string value) => RebuildFilteredNodes();
    partial void OnErrorMessageChanged(string? value) => OnPropertyChanged(nameof(HasError));
    partial void OnMihomoCheckSummaryChanged(string? value) => OnPropertyChanged(nameof(HasMihomoResult));

    private void RebuildFilteredNodes()
    {
        var q = NodeSearchQuery.Trim();
        var filtered = new List<SavedDocNode>(AllNodes.Count);
        foreach (var node in AllNodes)
        {
            if (string.IsNullOrEmpty(q)
                || node.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
                || node.Protocol.Contains(q, StringComparison.OrdinalIgnoreCase)
                || node.Server.Contains(q, StringComparison.OrdinalIgnoreCase))
            {
                filtered.Add(node);
            }
        }

        CollectionSync.ReconcileByKey(FilteredNodes, filtered, n => n.Name, StringComparer.Ordinal);
    }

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
        if (ev is EngineEvent.MihomoCheckFinished check)
        {
            IsCheckingMihomo = false;
            MihomoCheckOk = check.Ok;
            MihomoCheckSummary = check.Summary;
            _shell.ShowToast(check.Ok ? ToastSeverity.Success : ToastSeverity.Error, check.Summary);
        }
    }
}
