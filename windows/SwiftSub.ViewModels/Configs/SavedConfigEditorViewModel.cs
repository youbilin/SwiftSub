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

public sealed record SavedRuleRow(uint Index, string Line, bool Enabled);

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
    public partial string RuleSearchQuery { get; set; } = string.Empty;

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
    public ObservableCollection<SavedRuleRow> ActiveRuleRows { get; } = [];
    public ObservableCollection<SavedRuleRow> DisabledRuleRows { get; } = [];

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);
    public bool HasMihomoResult => !string.IsNullOrWhiteSpace(MihomoCheckSummary);
    public bool HasLocalUrl => !string.IsNullOrWhiteSpace(LocalUrl);
    public bool HasLanUrl => !string.IsNullOrWhiteSpace(LanUrl);
    public bool HasAnyNodes => AllNodes.Count > 0;
    public bool HasFilteredNodes => FilteredNodes.Count > 0;
    public bool HasNodeSearchQuery => !string.IsNullOrWhiteSpace(NodeSearchQuery);
    public bool HasAnyActiveRules => Rules.Count > 0;
    public bool HasActiveRuleRows => ActiveRuleRows.Count > 0;
    public bool HasDisabledRuleRows => DisabledRuleRows.Count > 0;
    public bool HasRuleSearchQuery => !string.IsNullOrWhiteSpace(RuleSearchQuery);
    public string RuleMatchSummary => HasRuleSearchQuery
        ? $"匹配 {ActiveRuleRows.Count}/{Rules.Count} 条"
        : $"共 {Rules.Count} 条";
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
            if (!string.Equals(ConfigId, snap.ConfigId, StringComparison.Ordinal))
            {
                // Switching to a different saved config: reset per-session transient filters and expansion.
                NodeSearchQuery = string.Empty;
                RuleSearchQuery = string.Empty;
                ExpandedGroupName = null;
                NewGroupName = string.Empty;
            }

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

        var prevStatus = StatusSummary;
        var prevNodeBadge = NodeCountBadge;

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
        RebuildFilteredRuleRows();

        if (!string.Equals(prevStatus, StatusSummary, StringComparison.Ordinal))
        {
            OnPropertyChanged(nameof(StatusSummary));
        }

        if (!string.Equals(prevNodeBadge, NodeCountBadge, StringComparison.Ordinal))
        {
            OnPropertyChanged(nameof(NodeCountBadge));
        }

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
        if (!_engine.IsStarted)
        {
            return false;
        }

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

    public void DeleteNodeWithToast(string name)
    {
        if (Mutate(new SavedEditorAction.DeleteNode(name)))
        {
            _shell.ShowToast(
                ToastSeverity.Info,
                CanUndo ? $"已删除节点「{name}」（可按 Ctrl+Z 撤销）" : $"已删除节点「{name}」");
        }
    }

    public void DeleteGroupWithToast(string name)
    {
        if (string.Equals(ExpandedGroupName, name, StringComparison.Ordinal))
        {
            ExpandedGroupName = null;
        }

        if (Mutate(new SavedEditorAction.DeleteGroup(name)))
        {
            _shell.ShowToast(
                ToastSeverity.Info,
                CanUndo ? $"已删除策略组「{name}」（可按 Ctrl+Z 撤销）" : $"已删除策略组「{name}」");
        }
    }

    [RelayCommand]
    public void Undo()
    {
        if (!CanUndo || !_engine.IsStarted)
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
        if (!CanRedo || !_engine.IsStarted)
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

        // Pre-select the new group before Mutate fires SnapshotApplied so the UI renders it expanded immediately.
        var previousExpanded = ExpandedGroupName;
        ExpandedGroupName = trimmed;
        if (Mutate(new SavedEditorAction.AddGroup(trimmed)))
        {
            NewGroupName = string.Empty;
            _shell.ShowToast(ToastSeverity.Success, $"已新建策略组「{trimmed}」");
        }
        else
        {
            ExpandedGroupName = previousExpanded;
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
        if (!_engine.IsStarted)
        {
            return;
        }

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
        if (!_engine.IsStarted)
        {
            return;
        }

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

        if (!string.IsNullOrWhiteSpace(RuleSearchQuery))
        {
            RuleSearchQuery = string.Empty;
            return true;
        }

        if (!string.IsNullOrWhiteSpace(NodeSearchQuery))
        {
            NodeSearchQuery = string.Empty;
            return true;
        }

        return false;
    }

    partial void OnNodeSearchQueryChanged(string value)
    {
        OnPropertyChanged(nameof(HasNodeSearchQuery));
        RebuildFilteredNodes();
    }

    partial void OnRuleSearchQueryChanged(string value)
    {
        OnPropertyChanged(nameof(HasRuleSearchQuery));
        RebuildFilteredRuleRows();
    }

    partial void OnErrorMessageChanged(string? value) => OnPropertyChanged(nameof(HasError));
    partial void OnMihomoCheckSummaryChanged(string? value) => OnPropertyChanged(nameof(HasMihomoResult));

    private void RebuildFilteredRuleRows()
    {
        var prevHasAnyActive = HasAnyActiveRules;
        var prevHasActiveRows = HasActiveRuleRows;
        var prevHasDisabledRows = HasDisabledRuleRows;
        var prevSummary = RuleMatchSummary;

        var q = RuleSearchQuery.Trim();
        var active = new List<SavedRuleRow>(Rules.Count);
        for (uint i = 0; i < Rules.Count; i++)
        {
            var line = Rules[(int)i];
            if (string.IsNullOrEmpty(q) || line.Contains(q, StringComparison.OrdinalIgnoreCase))
            {
                active.Add(new SavedRuleRow(i, line, Enabled: true));
            }
        }

        var disabled = new List<SavedRuleRow>(DisabledRules.Count);
        for (uint i = 0; i < DisabledRules.Count; i++)
        {
            var line = DisabledRules[(int)i];
            if (string.IsNullOrEmpty(q) || line.Contains(q, StringComparison.OrdinalIgnoreCase))
            {
                disabled.Add(new SavedRuleRow(i, line, Enabled: false));
            }
        }

        CollectionSync.ReconcileSequence(ActiveRuleRows, active);
        CollectionSync.ReconcileSequence(DisabledRuleRows, disabled);

        if (prevHasAnyActive != HasAnyActiveRules) OnPropertyChanged(nameof(HasAnyActiveRules));
        if (prevHasActiveRows != HasActiveRuleRows) OnPropertyChanged(nameof(HasActiveRuleRows));
        if (prevHasDisabledRows != HasDisabledRuleRows) OnPropertyChanged(nameof(HasDisabledRuleRows));
        if (!string.Equals(prevSummary, RuleMatchSummary, StringComparison.Ordinal)) OnPropertyChanged(nameof(RuleMatchSummary));
    }

    private void RebuildFilteredNodes()
    {
        var prevHasAny = HasAnyNodes;
        var prevHasFiltered = HasFilteredNodes;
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
        if (prevHasAny != HasAnyNodes) OnPropertyChanged(nameof(HasAnyNodes));
        if (prevHasFiltered != HasFilteredNodes) OnPropertyChanged(nameof(HasFilteredNodes));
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
        switch (ev)
        {
            case EngineEvent.MihomoCheckFinished check:
                IsCheckingMihomo = false;
                MihomoCheckOk = check.Ok;
                MihomoCheckSummary = check.Summary;
                _shell.ShowToast(check.Ok ? ToastSeverity.Success : ToastSeverity.Error, check.Summary);
                break;

            case EngineEvent.StateChanged { Domain: StateDomain.ServerAndLan }:
                RefreshUrls();
                break;
        }
    }
}
