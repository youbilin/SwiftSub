using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SwiftSub.Native;
using SwiftSub.Native.Models;
using SwiftSub.ViewModels.Rules;
using SwiftSub.ViewModels.Services;

namespace SwiftSub.ViewModels.Generator;

public enum RoutingSectionTab
{
    Groups = 0,
    Chains = 1,
}

/// <summary>
/// Full ViewModel for the「生成」workbench page: top action bar, resizable virtualized node sidebar,
/// accordion policy groups, filter groups, chain composer, rule sets/manual rules, rule repair, and save/import loop.
/// </summary>
public sealed partial class GeneratorViewModel : ObservableObject, IDisposable
{
    private readonly IEngineClient _engine;
    private readonly MainShellViewModel _shell;
    private readonly IClipboardService _clipboard;
    private bool _disposed;

    public const double MinSidebarWidth = 260;
    public const double DefaultSidebarWidth = 300;
    public const string SidebarWidthPrefKey = "ui_sidebar_width";

    public static readonly IReadOnlyList<(string Code, string Label)> AllRegions =
    [
        ("HK", "香港"), ("TW", "台湾"), ("JP", "日本"), ("SG", "新加坡"),
        ("US", "美国"), ("KR", "韩国"), ("GB", "英国"), ("DE", "德国"),
        ("FR", "法国"), ("NL", "荷兰"), ("CA", "加拿大"), ("AU", "澳大利亚"),
        ("IN", "印度"), ("RU", "俄罗斯"), ("TR", "土耳其"), ("AR", "阿根廷"),
        ("BR", "巴西"), ("OTHER", "其他"),
    ];

    public event EventHandler<EngineEvent.RuleContentLoaded>? RuleContentLoaded;

    // -------------------------------------------------------------------------
    // Top Action Bar State
    // -------------------------------------------------------------------------

    [ObservableProperty]
    public partial string ConfigName { get; set; } = "新建配置";

    [ObservableProperty]
    public partial string? SavedConfigId { get; set; }

    [ObservableProperty]
    public partial string SaveAndPullStatus { get; set; } = "未保存 · 点击「保存」生成本地订阅";

    [ObservableProperty]
    public partial string? LocalSubscriptionUrl { get; set; }

    [ObservableProperty]
    public partial string? LanSubscriptionUrl { get; set; }

    [ObservableProperty]
    public partial bool IsSaving { get; set; }

    [ObservableProperty]
    public partial bool IsImportingToClash { get; set; }

    [ObservableProperty]
    public partial bool UndoAvailable { get; set; }

    [ObservableProperty]
    public partial string? UndoLabel { get; set; }

    [ObservableProperty]
    public partial string? ErrorMessage { get; set; }

    public bool HasSavedConfig => !string.IsNullOrWhiteSpace(SavedConfigId);
    public bool HasLocalUrl => !string.IsNullOrWhiteSpace(LocalSubscriptionUrl);
    public bool HasLanUrl => !string.IsNullOrWhiteSpace(LanSubscriptionUrl);
    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);

    // -------------------------------------------------------------------------
    // Left Node Sidebar State
    // -------------------------------------------------------------------------

    [ObservableProperty]
    public partial double SidebarWidth { get; set; } = DefaultSidebarWidth;

    [ObservableProperty]
    public partial string NodeSearchQuery { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsNodeSearchForcedOpen { get; set; }

    [ObservableProperty]
    public partial uint TotalNodeCount { get; set; }

    [ObservableProperty]
    public partial uint EnabledNodeCount { get; set; }

    [ObservableProperty]
    public partial uint FilteredNodeCount { get; set; }

    public bool ShowNodeSearch => TotalNodeCount > 10 || !string.IsNullOrWhiteSpace(NodeSearchQuery) || IsNodeSearchForcedOpen;
    public bool HasNodes => Nodes.Count > 0;
    public bool HasAnyNodes => TotalNodeCount > 0;
    public bool HasNodeSearchQuery => !string.IsNullOrWhiteSpace(NodeSearchQuery);
    public bool HasFilterGroups => FilterGroups.Count > 0;
    public bool HasRestorableBuiltins => RestorableBuiltins.Count > 0;
    public bool HasChains => Chains.Count > 0;
    public bool HasWarnings => Warnings.Count > 0;
    public string WarningsTooltip => Warnings.Count > 0
        ? $"预览完整 YAML 与生成诊断（{Warnings.Count} 条提醒）"
        : "预览完整 YAML 与生成诊断";
    public string NodeCountBadge => $"{EnabledNodeCount}/{TotalNodeCount}";
    public string SearchMatchSummary => HasNodeSearchQuery
        ? $"匹配 {FilteredNodeCount} / {TotalNodeCount} 个节点"
        : string.Empty;

    public ObservableCollection<NodeRowItemViewModel> Nodes { get; } = [];
    public ObservableCollection<NodeRowItemViewModel> AvailableChainNodes { get; } = [];

    // -------------------------------------------------------------------------
    // Right Routing Area State
    // -------------------------------------------------------------------------

    [ObservableProperty]
    public partial RoutingSectionTab ActiveRoutingTab { get; set; } = RoutingSectionTab.Groups;

    [ObservableProperty]
    public partial bool DnsOverride { get; set; }

    [ObservableProperty]
    public partial bool RuleRepairNeeded { get; set; }

    [ObservableProperty]
    public partial string RawCustomRules { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsAddGroupPanelOpen { get; set; }

    [ObservableProperty]
    public partial string NewGroupName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial GroupKind NewGroupKind { get; set; } = GroupKind.Select;

    [ObservableProperty]
    public partial string? ExpandedGroupId { get; set; }

    public ObservableCollection<PolicyGroupCardViewModel> PolicyGroups { get; } = [];
    public ObservableCollection<FilterGroupSummary> FilterGroups { get; } = [];
    public ObservableCollection<RestorableBuiltinGroup> RestorableBuiltins { get; } = [];
    public ObservableCollection<string> Warnings { get; } = [];

    // -------------------------------------------------------------------------
    // Chain Composer State
    // -------------------------------------------------------------------------

    [ObservableProperty]
    public partial string? EditingChainOriginalName { get; set; }

    [ObservableProperty]
    public partial string ChainName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? ChainEntryKey { get; set; }

    [ObservableProperty]
    public partial string? ChainLandingKey { get; set; }

    public bool IsEditingChain => !string.IsNullOrWhiteSpace(EditingChainOriginalName);
    public ObservableCollection<ChainSummary> Chains { get; } = [];

    public GeneratorViewModel(
        IEngineClient engine,
        MainShellViewModel shell,
        IClipboardService clipboard)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _shell = shell ?? throw new ArgumentNullException(nameof(shell));
        _clipboard = clipboard ?? throw new ArgumentNullException(nameof(clipboard));

        _shell.EngineEventDispatched += OnEngineEventDispatched;
    }

    public void InitializeFromEngine()
    {
        if (!_engine.IsStarted)
        {
            return;
        }

        try
        {
            var savedWidth = _engine.GetUiPreference(SidebarWidthPrefKey);
            if (double.TryParse(savedWidth, CultureInfo.InvariantCulture, out var parsed)
                && parsed >= MinSidebarWidth && parsed <= 520)
            {
                SidebarWidth = parsed;
            }
        }
        catch (SwiftSubEngineException)
        {
        }

        RefreshAll();
    }

    public void PersistSidebarWidth(double width, double containerWidth)
    {
        var maxWidth = Math.Clamp(containerWidth * 0.42, 280, 440);
        var clamped = Math.Clamp(width, MinSidebarWidth, maxWidth);
        SidebarWidth = clamped;

        if (_engine.IsStarted)
        {
            try
            {
                _engine.SetUiPreference(SidebarWidthPrefKey, Math.Round(clamped).ToString(CultureInfo.InvariantCulture));
            }
            catch (SwiftSubEngineException)
            {
            }
        }
    }

    public void RefreshAll()
    {
        if (!_engine.IsStarted)
        {
            return;
        }

        RefreshNodes();
        RefreshWorkspace();
    }

    public void RefreshNodes(bool refreshChainCandidates = true)
    {
        if (!_engine.IsStarted)
        {
            return;
        }

        try
        {
            var prevShowSearch = ShowNodeSearch;
            var prevBadge = NodeCountBadge;
            var prevMatchSummary = SearchMatchSummary;
            var prevHasNodes = HasNodes;
            var prevHasAnyNodes = HasAnyNodes;

            var query = string.IsNullOrWhiteSpace(NodeSearchQuery) ? null : NodeSearchQuery.Trim();
            var snap = _engine.GetNodesSnapshot(query);
            TotalNodeCount = snap.TotalCount;
            EnabledNodeCount = snap.EnabledCount;
            FilteredNodeCount = snap.FilteredCount;

            CollectionSync.ReconcileViewModels(
                Nodes,
                snap.Items,
                vm => vm.Key,
                row => row.Key,
                row => new NodeRowItemViewModel(row),
                (vm, row) => vm.Apply(row),
                StringComparer.Ordinal);

            // Refresh full non-chain nodes list in-place only when underlying node data may have changed
            // (not on every search-box keystroke), keeping Chain Composer dropdowns stable and search fast.
            if (refreshChainCandidates || (AvailableChainNodes.Count == 0 && TotalNodeCount > 0))
            {
                var fullSnap = query is null ? snap : _engine.GetNodesSnapshot(null);
                var chainCandidates = new List<NodeRow>(fullSnap.Items.Count);
                foreach (var item in fullSnap.Items)
                {
                    if (!item.IsChain)
                    {
                        chainCandidates.Add(item);
                    }
                }

                CollectionSync.ReconcileViewModels(
                    AvailableChainNodes,
                    chainCandidates,
                    vm => vm.Key,
                    row => row.Key,
                    row => new NodeRowItemViewModel(row),
                    (vm, row) => vm.Apply(row),
                    StringComparer.Ordinal);
            }

            if (prevShowSearch != ShowNodeSearch) OnPropertyChanged(nameof(ShowNodeSearch));
            if (!string.Equals(prevBadge, NodeCountBadge, StringComparison.Ordinal)) OnPropertyChanged(nameof(NodeCountBadge));
            if (!string.Equals(prevMatchSummary, SearchMatchSummary, StringComparison.Ordinal)) OnPropertyChanged(nameof(SearchMatchSummary));
            if (prevHasNodes != HasNodes) OnPropertyChanged(nameof(HasNodes));
            if (prevHasAnyNodes != HasAnyNodes) OnPropertyChanged(nameof(HasAnyNodes));
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    public void RefreshWorkspace()
    {
        if (!_engine.IsStarted)
        {
            return;
        }

        try
        {
            var prevHasSaved = HasSavedConfig;
            var prevHasLocal = HasLocalUrl;
            var prevHasLan = HasLanUrl;
            var prevHasFilterGroups = HasFilterGroups;
            var prevHasRestorable = HasRestorableBuiltins;
            var prevHasChains = HasChains;
            var prevHasWarnings = HasWarnings;
            var prevWarningsTooltip = WarningsTooltip;

            var snap = _engine.GetGeneratorSnapshot();
            ConfigName = string.IsNullOrWhiteSpace(snap.ConfigName) ? "新建配置" : snap.ConfigName;
            SavedConfigId = snap.SavedConfigId;
            SaveAndPullStatus = snap.SaveAndPullStatus;
            LocalSubscriptionUrl = snap.LocalSubscriptionUrl;
            LanSubscriptionUrl = snap.LanSubscriptionUrl;
            DnsOverride = snap.DnsOverride;
            UndoAvailable = snap.UndoAvailable;
            UndoLabel = snap.UndoLabel;
            RuleRepairNeeded = snap.RuleRepairNeeded;
            RawCustomRules = snap.RawCustomRules;

            SyncPolicyGroups(snap.Groups);
            CollectionSync.ReconcileByKey(FilterGroups, snap.FilterGroups, f => f.Name, StringComparer.Ordinal);
            CollectionSync.ReconcileByKey(Chains, snap.Chains, c => c.Name, StringComparer.Ordinal);
            CollectionSync.ReconcileByKey(RestorableBuiltins, snap.RestorableBuiltins, r => r.ModuleId, StringComparer.Ordinal);
            CollectionSync.ReconcileSequence(Warnings, snap.Warnings);

            if (prevHasSaved != HasSavedConfig) OnPropertyChanged(nameof(HasSavedConfig));
            if (prevHasLocal != HasLocalUrl) OnPropertyChanged(nameof(HasLocalUrl));
            if (prevHasLan != HasLanUrl) OnPropertyChanged(nameof(HasLanUrl));
            if (prevHasFilterGroups != HasFilterGroups) OnPropertyChanged(nameof(HasFilterGroups));
            if (prevHasRestorable != HasRestorableBuiltins) OnPropertyChanged(nameof(HasRestorableBuiltins));
            if (prevHasChains != HasChains) OnPropertyChanged(nameof(HasChains));
            if (prevHasWarnings != HasWarnings) OnPropertyChanged(nameof(HasWarnings));
            if (!string.Equals(prevWarningsTooltip, WarningsTooltip, StringComparison.Ordinal)) OnPropertyChanged(nameof(WarningsTooltip));
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    // -------------------------------------------------------------------------
    // Top Bar Commands
    // -------------------------------------------------------------------------

    [RelayCommand]
    public void SaveCurrent()
    {
        SaveGeneratedInternal(saveAsNew: false, name: null);
    }

    public bool SaveAsNew(string name)
    {
        return SaveGeneratedInternal(saveAsNew: true, name: name);
    }

    private bool SaveGeneratedInternal(bool saveAsNew, string? name)
    {
        if (IsSaving || !_engine.IsStarted)
        {
            return false;
        }

        IsSaving = true;
        ErrorMessage = null;
        try
        {
            var card = _engine.SaveGeneratedConfig(saveAsNew, string.IsNullOrWhiteSpace(name) ? null : name.Trim());
            RefreshWorkspace();
            _shell.ShowToast(ToastSeverity.Success, $"已保存配置「{card.Name}」");
            return true;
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
    public async Task ImportToClashAsync()
    {
        if (IsImportingToClash || !_engine.IsStarted)
        {
            return;
        }

        IsImportingToClash = true;
        ErrorMessage = null;
        try
        {
            await Task.Run(() => _engine.ImportToClashVerge(SavedConfigId)).ConfigureAwait(true);
            RefreshWorkspace();
            _shell.ShowToast(ToastSeverity.Info, "已唤起 Clash Verge 导入，正在等待拉取确认…");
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

    [RelayCommand]
    public void Undo()
    {
        if (!_engine.IsStarted || !UndoAvailable)
        {
            return;
        }

        try
        {
            if (_engine.WorkspaceUndo())
            {
                ErrorMessage = null;
                RefreshAll();
                _shell.ShowToast(ToastSeverity.Info, "已撤销上一步操作");
            }
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    [RelayCommand]
    public void CopyLocalUrl()
    {
        if (string.IsNullOrWhiteSpace(LocalSubscriptionUrl))
        {
            return;
        }

        _clipboard.SetText(LocalSubscriptionUrl);
        _shell.ShowToast(ToastSeverity.Success, "已复制本机订阅地址");
    }

    [RelayCommand]
    public void CopyLanUrl()
    {
        if (string.IsNullOrWhiteSpace(LanSubscriptionUrl))
        {
            return;
        }

        _clipboard.SetText(LanSubscriptionUrl);
        _shell.ShowToast(ToastSeverity.Success, "已复制局域网订阅地址");
    }

    public GenerationPreview? BuildGenerationPreview()
    {
        if (!_engine.IsStarted)
        {
            return null;
        }

        try
        {
            ErrorMessage = null;
            return _engine.GetGenerationPreview();
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorMessage = ex.Message;
            _shell.ShowToast(ToastSeverity.Error, ex.Message);
            return null;
        }
    }

    // -------------------------------------------------------------------------
    // Node Sidebar Operations
    // -------------------------------------------------------------------------

    partial void OnNodeSearchQueryChanged(string value)
    {
        OnPropertyChanged(nameof(HasNodeSearchQuery));
        OnPropertyChanged(nameof(ShowNodeSearch));
        RefreshNodes(refreshChainCandidates: false);
    }

    partial void OnIsNodeSearchForcedOpenChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowNodeSearch));
    }

    public ImportInputPreview InspectImportInput(string rawText) =>
        _engine.InspectImportInput(rawText);

    public AddSourceResult? AddSubscriptionOrNodes(string rawText, string? customName)
    {
        try
        {
            ErrorMessage = null;
            var res = _engine.AddSubscriptionOrNodes(new AddSourceInput(rawText, string.IsNullOrWhiteSpace(customName) ? null : customName.Trim()));
            RefreshAll();
            _shell.ShowToast(ToastSeverity.Success, res.Summary);
            return res;
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorMessage = ex.Message;
            return null;
        }
    }

    public void ToggleNodeEnabled(string nodeKey, bool enabled)
    {
        try
        {
            ErrorMessage = null;
            var item = Nodes.FirstOrDefault(n => n.Key == nodeKey);
            if (item is { IsChain: true })
            {
                _engine.ToggleChain(item.Name, enabled);
            }
            else
            {
                _engine.ToggleNodeEnabled(nodeKey, enabled);
            }

            RefreshAll();
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorMessage = ex.Message;
            RefreshNodes();
        }
    }

    public void DeleteNode(string nodeKey)
    {
        try
        {
            ErrorMessage = null;
            var item = Nodes.FirstOrDefault(n => n.Key == nodeKey);
            var label = item?.Name ?? nodeKey;
            if (item is { IsChain: true })
            {
                _engine.DeleteChain(item.Name);
            }
            else
            {
                _engine.DeleteNode(nodeKey);
            }

            RefreshAll();
            _shell.ShowToast(
                ToastSeverity.Info,
                UndoAvailable ? $"已删除「{label}」（可按 Ctrl+Z 撤销）" : $"已删除「{label}」");
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorMessage = ex.Message;
            _shell.ShowToast(ToastSeverity.Error, ex.Message);
        }
    }

    public void ReorderNode(string fromKey, string toKey)
    {
        if (string.Equals(fromKey, toKey, StringComparison.Ordinal))
        {
            return;
        }

        try
        {
            ErrorMessage = null;
            _engine.ReorderWorkspaceNode(fromKey, toKey);
            RefreshAll();
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorMessage = ex.Message;
            RefreshNodes();
        }
    }

    public void BatchToggleFilteredNodes(BatchToggleMode mode)
    {
        var keys = Nodes.Where(n => !n.IsChain).Select(n => n.Key).ToList();
        if (keys.Count == 0)
        {
            return;
        }

        try
        {
            ErrorMessage = null;
            var changed = _engine.BatchToggleNodes(keys, mode);
            RefreshAll();
            _shell.ShowToast(ToastSeverity.Info, $"已批量更新 {changed} 个节点状态");
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    public uint BatchRenameFilteredNodes(string prefix, string find, string replace)
    {
        var keys = Nodes.Where(n => !n.IsChain).Select(n => n.Key).ToList();
        if (keys.Count == 0)
        {
            return 0;
        }

        var count = _engine.BatchRenameNodes(new BatchRenameInput(keys, prefix, find, replace));
        RefreshAll();
        _shell.ShowToast(ToastSeverity.Success, $"已重命名 {count} 个节点");
        return count;
    }

    public NodeEditDetail GetNodeEditDetail(string nodeKey) => _engine.GetNodeEditDetail(nodeKey);

    public void SaveNodeEdit(string nodeKey, string newName, string proxyYaml)
    {
        _engine.SaveNodeEdit(nodeKey, newName, proxyYaml);
        RefreshAll();
        _shell.ShowToast(ToastSeverity.Success, $"已更新节点「{newName}」");
    }

    public string ExportNodeShareLink(string nodeKey) => _engine.ExportNodeShareLink(nodeKey);

    public QrSvgResult EncodeQrSvg(string content) => _engine.EncodeQrSvg(content);

    public SubscriptionsDialogSnapshot GetSubscriptionsAndLogs(uint limit = 40) =>
        _engine.GetSubscriptionsAndLogs(limit);

    public void RefreshSubscription(long subId)
    {
        _engine.RefreshSubscription(subId);
        _shell.ShowToast(ToastSeverity.Info, "已提交订阅刷新任务");
    }

    public uint RefreshAllSubscriptions()
    {
        var count = _engine.RefreshAllSubscriptions();
        _shell.ShowToast(ToastSeverity.Info, count > 0 ? $"正在刷新 {count} 个订阅源…" : "暂无可刷新的远程订阅");
        return count;
    }

    public void DeleteSubscription(long subId)
    {
        _engine.DeleteSubscription(subId);
        RefreshAll();
        _shell.ShowToast(ToastSeverity.Info, "已删除订阅源");
    }

    // -------------------------------------------------------------------------
    // Policy Groups & Rules Operations
    // -------------------------------------------------------------------------

    public void SetDnsOverride(bool enabled)
    {
        if (!_engine.IsStarted)
        {
            return;
        }

        try
        {
            ErrorMessage = null;
            _engine.SetWorkspaceDnsOverride(enabled);
            DnsOverride = enabled;
            RefreshWorkspace();
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorMessage = ex.Message;
            RefreshWorkspace();
        }
    }

    [RelayCommand]
    public void ToggleAddGroupPanel()
    {
        IsAddGroupPanelOpen = !IsAddGroupPanelOpen;
    }

    [RelayCommand]
    public void CreatePolicyGroup()
    {
        if (string.IsNullOrWhiteSpace(NewGroupName))
        {
            ErrorMessage = "请输入策略组名称";
            return;
        }

        try
        {
            ErrorMessage = null;
            var id = _engine.CreatePolicyGroup(NewGroupName.Trim(), NewGroupKind);
            NewGroupName = string.Empty;
            IsAddGroupPanelOpen = false;
            ExpandedGroupId = id;
            RefreshWorkspace();
            _shell.ShowToast(ToastSeverity.Success, "已新建策略组");
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    public void RestoreBuiltinGroup(string moduleId)
    {
        try
        {
            ErrorMessage = null;
            _engine.RestoreBuiltinGroup(moduleId);
            IsAddGroupPanelOpen = false;
            RefreshWorkspace();
            _shell.ShowToast(ToastSeverity.Success, "已恢复内置策略组");
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    public void ToggleExpandGroup(PolicyGroupCardViewModel card)
    {
        ArgumentNullException.ThrowIfNull(card);
        if (string.Equals(ExpandedGroupId, card.Id, StringComparison.Ordinal))
        {
            ExpandedGroupId = null;
            card.IsExpanded = false;
            card.IsEditingSettings = false;
            return;
        }

        ExpandedGroupId = card.Id;
        foreach (var group in PolicyGroups)
        {
            group.IsExpanded = string.Equals(group.Id, card.Id, StringComparison.Ordinal);
            if (!group.IsExpanded)
            {
                group.IsEditingSettings = false;
            }
        }

        LoadGroupDetail(card);
    }

    public void LoadGroupDetail(PolicyGroupCardViewModel card)
    {
        ArgumentNullException.ThrowIfNull(card);
        if (!_engine.IsStarted)
        {
            return;
        }

        try
        {
            var search = string.IsNullOrWhiteSpace(card.MemberSearchQuery) ? null : card.MemberSearchQuery.Trim();
            var detail = _engine.GetPolicyGroupDetail(card.Id, search);
            card.ApplyDetail(detail);
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    public void TogglePolicyGroupEnabled(PolicyGroupCardViewModel card, bool enabled)
    {
        ArgumentNullException.ThrowIfNull(card);
        try
        {
            ErrorMessage = null;
            _engine.TogglePolicyGroup(card.Id, enabled);
            RefreshWorkspace();
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorMessage = ex.Message;
            RefreshWorkspace();
        }
    }

    public void DeletePolicyGroup(PolicyGroupCardViewModel card)
    {
        ArgumentNullException.ThrowIfNull(card);
        try
        {
            ErrorMessage = null;
            _engine.DeletePolicyGroup(card.Id);
            if (string.Equals(ExpandedGroupId, card.Id, StringComparison.Ordinal))
            {
                ExpandedGroupId = null;
            }

            RefreshWorkspace();
            _shell.ShowToast(
                ToastSeverity.Info,
                UndoAvailable ? $"已删除策略组「{card.Name}」（可按 Ctrl+Z 撤销）" : $"已删除策略组「{card.Name}」");
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorMessage = ex.Message;
            _shell.ShowToast(ToastSeverity.Error, ex.Message);
        }
    }

    public void ReorderPolicyGroup(string fromId, string toId)
    {
        if (string.Equals(fromId, toId, StringComparison.Ordinal))
        {
            return;
        }

        try
        {
            ErrorMessage = null;
            _engine.ReorderPolicyGroup(fromId, toId);
            RefreshWorkspace();
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorMessage = ex.Message;
            RefreshWorkspace();
        }
    }

    public void SavePolicyGroupSettings(PolicyGroupCardViewModel card)
    {
        ArgumentNullException.ThrowIfNull(card);
        try
        {
            ErrorMessage = null;
            uint? interval = uint.TryParse(card.EditTestInterval.Trim(), out var iv) ? iv : null;
            uint? tolerance = uint.TryParse(card.EditTestTolerance.Trim(), out var tol) ? tol : null;

            _engine.UpdatePolicyGroupSettings(new UpdatePolicyGroupInput(
                GroupId: card.Id,
                Name: card.EditName.Trim(),
                Description: card.EditDescription.Trim(),
                Kind: card.EditKind,
                TestUrl: string.IsNullOrWhiteSpace(card.EditTestUrl) ? null : card.EditTestUrl.Trim(),
                TestInterval: interval,
                TestTolerance: tolerance,
                Strategy: card.EditKind == GroupKind.LoadBalance ? card.EditStrategy : null));

            card.IsEditingSettings = false;
            RefreshWorkspace();
            _shell.ShowToast(ToastSeverity.Success, "已更新策略组参数");
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    public void ResetBuiltinGroupDefaults(PolicyGroupCardViewModel card)
    {
        ArgumentNullException.ThrowIfNull(card);
        try
        {
            ErrorMessage = null;
            _engine.ResetBuiltinGroupDefaults(card.Id);
            card.IsEditingSettings = false;
            RefreshWorkspace();
            _shell.ShowToast(ToastSeverity.Info, $"已恢复「{card.Name}」默认配置");
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    public void SetGroupIncludeAllNodes(PolicyGroupCardViewModel card, bool includeAll)
    {
        ArgumentNullException.ThrowIfNull(card);
        try
        {
            ErrorMessage = null;
            _engine.SetGroupIncludeAllNodes(card.Id, includeAll);
            RefreshWorkspace();
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorMessage = ex.Message;
            RefreshWorkspace();
        }
    }

    public bool SetGroupMember(PolicyGroupCardViewModel card, string member, bool included)
    {
        ArgumentNullException.ThrowIfNull(card);
        try
        {
            ErrorMessage = null;
            _engine.SetGroupMember(card.Id, member, included);
            RefreshWorkspace();
            return true;
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorMessage = ex.Message;
            LoadGroupDetail(card);
            return false;
        }
    }

    public void RestoreAllGroupNodes(PolicyGroupCardViewModel card)
    {
        ArgumentNullException.ThrowIfNull(card);
        SetGroupIncludeAllNodes(card, includeAll: true);
    }

    public void BatchSetFilteredMembers(PolicyGroupCardViewModel card, bool included)
    {
        ArgumentNullException.ThrowIfNull(card);
        var members = card.Candidates.Where(c => c.Enabled).Select(c => c.Name).ToList();
        if (members.Count == 0)
        {
            return;
        }

        try
        {
            ErrorMessage = null;
            _engine.BatchSetGroupMembers(card.Id, members, included);
            RefreshWorkspace();
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorMessage = ex.Message;
            LoadGroupDetail(card);
        }
    }

    public void ClearGroupMembers(PolicyGroupCardViewModel card)
    {
        ArgumentNullException.ThrowIfNull(card);
        var selected = card.SelectedMembers.ToList();
        if (selected.Count == 0)
        {
            return;
        }

        try
        {
            ErrorMessage = null;
            _engine.BatchSetGroupMembers(card.Id, selected, included: false);
            RefreshWorkspace();
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorMessage = ex.Message;
            LoadGroupDetail(card);
        }
    }

    public void ReorderGroupMember(PolicyGroupCardViewModel card, string fromMember, string toMember)
    {
        ArgumentNullException.ThrowIfNull(card);
        if (string.Equals(fromMember, toMember, StringComparison.Ordinal))
        {
            return;
        }

        try
        {
            ErrorMessage = null;
            _engine.ReorderGroupMember(card.Id, fromMember, toMember);
            RefreshWorkspace();
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorMessage = ex.Message;
            LoadGroupDetail(card);
        }
    }

    // -------------------------------------------------------------------------
    // Filter Groups
    // -------------------------------------------------------------------------

    public void UpsertFilterGroup(UpsertFilterGroupInput input)
    {
        _engine.UpsertFilterGroup(input);
        RefreshWorkspace();
        _shell.ShowToast(ToastSeverity.Success, $"已保存筛选组「{input.Name}」");
    }

    public void DeleteFilterGroup(string name)
    {
        try
        {
            ErrorMessage = null;
            _engine.DeleteFilterGroup(name);
            RefreshWorkspace();
            _shell.ShowToast(
                ToastSeverity.Info,
                UndoAvailable ? $"已删除筛选组「{name}」（可按 Ctrl+Z 撤销）" : $"已删除筛选组「{name}」");
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    // -------------------------------------------------------------------------
    // Chain Composer
    // -------------------------------------------------------------------------

    [RelayCommand]
    public void SwapChainEndpoints()
    {
        (ChainEntryKey, ChainLandingKey) = (ChainLandingKey, ChainEntryKey);
    }

    public void BeginEditChain(ChainSummary chain)
    {
        ArgumentNullException.ThrowIfNull(chain);
        EditingChainOriginalName = chain.Name;
        ChainName = chain.Name;
        ChainEntryKey = chain.EntryNode;
        ChainLandingKey = chain.LandingNode;
        ActiveRoutingTab = RoutingSectionTab.Chains;
        OnPropertyChanged(nameof(IsEditingChain));
    }

    [RelayCommand]
    public void CancelEditChain()
    {
        EditingChainOriginalName = null;
        ChainName = string.Empty;
        ChainEntryKey = null;
        ChainLandingKey = null;
        OnPropertyChanged(nameof(IsEditingChain));
    }

    [RelayCommand]
    public void SaveChain()
    {
        if (string.IsNullOrWhiteSpace(ChainEntryKey) || string.IsNullOrWhiteSpace(ChainLandingKey))
        {
            ErrorMessage = "请先选择入口节点与出口节点";
            return;
        }

        var entry = AvailableChainNodes.FirstOrDefault(n => n.Key == ChainEntryKey);
        var landing = AvailableChainNodes.FirstOrDefault(n => n.Key == ChainLandingKey);
        var entryName = entry?.Name ?? ChainEntryKey;
        var landingName = landing?.Name ?? ChainLandingKey;
        var name = string.IsNullOrWhiteSpace(ChainName) ? $"{entryName} → {landingName}" : ChainName.Trim();

        try
        {
            ErrorMessage = null;
            _engine.UpsertChain(new UpsertChainInput(
                OriginalName: EditingChainOriginalName,
                Name: name,
                Hops: [],
                EntryNode: ChainEntryKey,
                EntryName: entryName,
                LandingNode: ChainLandingKey,
                LandingName: landingName));

            CancelEditChain();
            RefreshAll();
            _shell.ShowToast(ToastSeverity.Success, $"已保存链式代理「{name}」");
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    public void ToggleChainEnabled(string name, bool enabled)
    {
        try
        {
            ErrorMessage = null;
            _engine.ToggleChain(name, enabled);
            RefreshAll();
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorMessage = ex.Message;
            RefreshAll();
        }
    }

    public void DeleteChain(string name)
    {
        try
        {
            ErrorMessage = null;
            _engine.DeleteChain(name);
            if (string.Equals(EditingChainOriginalName, name, StringComparison.Ordinal))
            {
                CancelEditChain();
            }

            RefreshAll();
            _shell.ShowToast(
                ToastSeverity.Info,
                UndoAvailable ? $"已删除链式代理「{name}」（可按 Ctrl+Z 撤销）" : $"已删除链式代理「{name}」");
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    // -------------------------------------------------------------------------
    // Rule Catalog, Rule Sets, Rule Content & Manual Rules
    // -------------------------------------------------------------------------

    public IReadOnlyList<RuleCatalogCandidate> SearchRuleCatalog(string targetGroup, string? sourceFilter, string? query) =>
        _engine.SearchRuleCatalog(targetGroup, sourceFilter, query);

    public void AddCatalogRulesToGroup(string targetGroup, IReadOnlyList<string> ruleIds, bool moveExisting)
    {
        _engine.AddCatalogRulesToGroup(targetGroup, ruleIds, moveExisting);
        RefreshWorkspace();
        _shell.ShowToast(ToastSeverity.Success, $"已添加 {ruleIds.Count} 条规则集到「{targetGroup}」");
    }

    public RuleSetItem AddCustomRuleUrl(string targetGroup, string url)
    {
        var item = _engine.AddCustomRuleUrl(targetGroup, url);
        RefreshWorkspace();
        _shell.ShowToast(ToastSeverity.Success, $"已添加自定义规则链接「{item.Name}」");
        return item;
    }

    public void UpdateRuleSetMetadata(UpdateRuleSetMetaInput input)
    {
        _engine.UpdateRuleSetMetadata(input);
        RefreshWorkspace();
        _shell.ShowToast(ToastSeverity.Success, $"已更新规则集「{input.Name}」");
    }

    public void ToggleRuleSet(string ruleId, bool enabled)
    {
        try
        {
            ErrorMessage = null;
            _engine.ToggleRuleSet(ruleId, enabled);
            RefreshWorkspace();
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorMessage = ex.Message;
            RefreshWorkspace();
        }
    }

    public void RemoveRuleSet(string ruleId)
    {
        try
        {
            ErrorMessage = null;
            _engine.RemoveRuleSet(ruleId);
            RefreshWorkspace();
            _shell.ShowToast(
                ToastSeverity.Info,
                UndoAvailable ? "已移除规则集（可按 Ctrl+Z 撤销）" : "已移除规则集");
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    public ulong RequestRuleContent(string ruleId, bool forceRefresh) =>
        _engine.RequestRuleContent(ruleId, forceRefresh);

    public void SaveRuleContentOverride(string ruleId, string content, bool draftOnly)
    {
        _engine.SaveRuleContentOverride(ruleId, content, draftOnly);
        RefreshWorkspace();
        if (!draftOnly)
        {
            _shell.ShowToast(ToastSeverity.Success, "已应用规则正文修改");
        }
    }

    public void RevertRuleContentOverride(string ruleId)
    {
        _engine.RevertRuleContentOverride(ruleId);
        RefreshWorkspace();
        _shell.ShowToast(ToastSeverity.Info, "已撤回本地规则正文覆写");
    }

    public void UpsertManualRule(uint? editIndex, string? targetHint, string line)
    {
        _engine.UpsertManualRule(editIndex, targetHint, line);
        RefreshWorkspace();
        if (editIndex is null)
        {
            var count = CustomRuleBuilder.BuildRawRules(line, targetHint ?? string.Empty, ensureTarget: false).Count;
            _shell.ShowToast(
                ToastSeverity.Success,
                count > 1 ? $"已批量添加 {count} 条自定义规则" : "已添加自定义规则");
        }
    }

    public void ToggleManualRule(uint index, bool enabled)
    {
        try
        {
            ErrorMessage = null;
            _engine.ToggleManualRule(index, enabled);
            RefreshWorkspace();
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorMessage = ex.Message;
            RefreshWorkspace();
        }
    }

    public void DeleteManualRule(uint index)
    {
        try
        {
            ErrorMessage = null;
            _engine.DeleteManualRule(index);
            RefreshWorkspace();
            _shell.ShowToast(
                ToastSeverity.Info,
                UndoAvailable ? "已删除手写规则（可按 Ctrl+Z 撤销）" : "已删除手写规则");
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    [RelayCommand]
    public void ApplyRuleRepair()
    {
        try
        {
            ErrorMessage = null;
            _engine.ApplyRuleRepair(RawCustomRules);
            RefreshWorkspace();
            _shell.ShowToast(ToastSeverity.Success, "已修正手写规则");
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    [RelayCommand]
    public void RevertRuleRepair()
    {
        try
        {
            ErrorMessage = null;
            _engine.RevertRuleRepair();
            RefreshWorkspace();
            _shell.ShowToast(ToastSeverity.Info, "已恢复上次有效规则");
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    /// <summary>
    /// Layered Esc dismissal matching 04-UI-UX-AND-XAML-DESIGN.md Section 5.
    /// Returns true if an inline state was dismissed.
    /// </summary>
    public bool TryDismissInlineOverlay()
    {
        if (IsAddGroupPanelOpen)
        {
            IsAddGroupPanelOpen = false;
            return true;
        }

        var editingCard = PolicyGroups.FirstOrDefault(g => g.IsEditingSettings);
        if (editingCard is not null)
        {
            editingCard.IsEditingSettings = false;
            return true;
        }

        if (IsEditingChain)
        {
            CancelEditChain();
            return true;
        }

        if (ExpandedGroupId is not null)
        {
            var expanded = PolicyGroups.FirstOrDefault(g => g.Id == ExpandedGroupId);
            if (expanded is not null && (!string.IsNullOrWhiteSpace(expanded.MemberSearchQuery) || expanded.IsMemberSearchForcedOpen))
            {
                expanded.MemberSearchQuery = string.Empty;
                expanded.IsMemberSearchForcedOpen = false;
                LoadGroupDetail(expanded);
                return true;
            }

            ExpandedGroupId = null;
            if (expanded is not null)
            {
                expanded.IsExpanded = false;
            }

            return true;
        }

        if (!string.IsNullOrWhiteSpace(NodeSearchQuery) || IsNodeSearchForcedOpen)
        {
            NodeSearchQuery = string.Empty;
            IsNodeSearchForcedOpen = false;
            return true;
        }

        return false;
    }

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
        switch (ev)
        {
            case EngineEvent.StateChanged s when s.Domain is StateDomain.GeneratorWorkspace or StateDomain.SavedConfigs or StateDomain.ServerAndLan:
                RefreshWorkspace();
                break;

            case EngineEvent.StateChanged { Domain: StateDomain.NodesAndSubscriptions }:
                RefreshAll();
                break;

            case EngineEvent.RuleContentLoaded loaded:
                RuleContentLoaded?.Invoke(this, loaded);
                break;
        }
    }

    private void SyncPolicyGroups(IReadOnlyList<PolicyGroupSummary> summaries)
    {
        CollectionSync.ReconcileViewModels(
            PolicyGroups,
            summaries,
            card => card.Id,
            summary => summary.Id,
            summary => new PolicyGroupCardViewModel(summary)
            {
                IsExpanded = string.Equals(ExpandedGroupId, summary.Id, StringComparison.Ordinal),
            },
            (existing, summary) =>
            {
                existing.ApplySummary(summary);
                existing.IsExpanded = string.Equals(ExpandedGroupId, existing.Id, StringComparison.Ordinal);
            },
            StringComparer.Ordinal);

        foreach (var card in PolicyGroups)
        {
            if (card.IsExpanded)
            {
                LoadGroupDetail(card);
            }
        }
    }
}
