using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using SwiftSub.Native.Models;

namespace SwiftSub.ViewModels.Generator;

public enum GroupDetailTab
{
    Nodes = 0,
    Rules = 1,
}

/// <summary>
/// Observable wrapper for a single selectable member row inside a policy group card.
/// Supports in-place updates so toggling switches never recreates ListView containers.
/// </summary>
public sealed partial class GroupMemberCandidateItemViewModel : ObservableObject
{
    public string Name { get; }

    [ObservableProperty]
    public partial string KindLabel { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool Included { get; set; }

    [ObservableProperty]
    public partial bool Enabled { get; set; }

    public GroupMemberCandidateItemViewModel(GroupMemberCandidate candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        Name = candidate.Name;
        Apply(candidate);
    }

    public void Apply(GroupMemberCandidate candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        KindLabel = candidate.KindLabel;
        Included = candidate.Included;
        Enabled = candidate.Enabled;
    }
}

/// <summary>
/// Observable view model for a single expandable <c>PolicyGroupAccordionCard</c>.
/// </summary>
public sealed partial class PolicyGroupCardViewModel : ObservableObject
{
    private int _excludedNodeCount;

    public string Id { get; private set; }
    public bool IsBuiltin { get; private set; }
    public bool IsFilterGroup { get; private set; }
    public bool IsSystemTarget { get; private set; }
    public bool CanDelete { get; private set; }
    public bool CanDisable { get; private set; }

    [ObservableProperty]
    public partial string Name { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Description { get; set; } = string.Empty;

    [ObservableProperty]
    public partial GroupKind Kind { get; set; }

    [ObservableProperty]
    public partial bool Enabled { get; set; }

    [ObservableProperty]
    public partial bool IncludeAllNodes { get; set; }

    [ObservableProperty]
    public partial uint MemberCount { get; set; }

    [ObservableProperty]
    public partial uint RuleSetCount { get; set; }

    [ObservableProperty]
    public partial uint ManualRuleCount { get; set; }

    [ObservableProperty]
    public partial bool IsExpanded { get; set; }

    [ObservableProperty]
    public partial GroupDetailTab ActiveTab { get; set; } = GroupDetailTab.Nodes;

    [ObservableProperty]
    public partial bool IsEditingSettings { get; set; }

    [ObservableProperty]
    public partial string MemberSearchQuery { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsMemberSearchForcedOpen { get; set; }

    // Inline group settings edit fields
    [ObservableProperty]
    public partial string EditName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string EditDescription { get; set; } = string.Empty;

    [ObservableProperty]
    public partial GroupKind EditKind { get; set; }

    [ObservableProperty]
    public partial string EditTestUrl { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string EditTestInterval { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string EditTestTolerance { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string EditStrategy { get; set; } = "consistent-hashing";

    public ObservableCollection<string> SelectedMembers { get; } = [];
    public ObservableCollection<GroupMemberCandidateItemViewModel> Candidates { get; } = [];
    public ObservableCollection<RuleSetItem> RuleSets { get; } = [];
    public ObservableCollection<ManualRuleItem> ManualRules { get; } = [];

    public int ExcludedNodeCount => _excludedNodeCount;
    public bool ShowMemberSearch => Candidates.Count > 8 || !string.IsNullOrWhiteSpace(MemberSearchQuery) || IsMemberSearchForcedOpen;
    public bool HasMemberSearch => !string.IsNullOrWhiteSpace(MemberSearchQuery);
    public bool HasSelectedMembers => SelectedMembers.Count > 0;
    public bool HasExcludedNodes => IncludeAllNodes && !HasMemberSearch && _excludedNodeCount > 0;
    public bool ShowClearMembersButton => !HasMemberSearch && !IncludeAllNodes && HasSelectedMembers;
    public bool HasCandidates => Candidates.Count > 0;
    public bool HasRuleSets => RuleSets.Count > 0;
    public bool HasManualRules => ManualRules.Count > 0;
    public bool HasAnyRules => RuleSets.Count > 0 || ManualRules.Count > 0;
    public bool ShowTestOptions => EditKind is GroupKind.UrlTest or GroupKind.Fallback or GroupKind.LoadBalance;
    public bool ShowToleranceOption => EditKind == GroupKind.UrlTest;
    public bool ShowStrategyOption => EditKind == GroupKind.LoadBalance;

    public string MemberModeHint
    {
        get
        {
            if (IncludeAllNodes)
            {
                return _excludedNodeCount > 0
                    ? $"已包含全部启用节点（已排除 {_excludedNodeCount} 个），节点顺序跟随左侧列表；可开关单独启停节点、策略组或 DIRECT / REJECT。"
                    : "已包含全部启用节点，节点顺序跟随左侧列表；可用下方开关单独关闭部分节点，或切换策略组与 DIRECT / REJECT。";
            }

            return "节点顺序跟随左侧列表；打开下方开关即可加入该策略组。";
        }
    }

    public string NodesTabLabel => $"节点成员 ({MemberCount})";

    public string RulesTabLabel
    {
        get
        {
            var total = RuleSetCount + ManualRuleCount;
            return total > 0 ? $"分流规则 ({total})" : "分流规则";
        }
    }

    public string KindLabel => Kind switch
    {
        GroupKind.Select => "手动选择",
        GroupKind.UrlTest => "自动测速",
        GroupKind.Fallback => "故障转移",
        GroupKind.LoadBalance => "负载均衡",
        GroupKind.Relay => "链式转发",
        _ => "手动选择",
    };

    public string SummaryLine
    {
        get
        {
            if (IsSystemTarget)
            {
                return $"系统目标 · {RuleSetCount + ManualRuleCount} 条规则";
            }

            var nodePart = IncludeAllNodes
                ? (_excludedNodeCount > 0 ? $"全部节点 (排除 {_excludedNodeCount}) · {MemberCount} 项" : $"全部节点 ({MemberCount})")
                : $"{MemberCount} 个成员";
            var ruleTotal = RuleSetCount + ManualRuleCount;
            return ruleTotal > 0
                ? $"{KindLabel} · {nodePart} · {ruleTotal} 条规则"
                : $"{KindLabel} · {nodePart}";
        }
    }

    public PolicyGroupCardViewModel(PolicyGroupSummary summary)
    {
        ArgumentNullException.ThrowIfNull(summary);
        Id = summary.Id;
        ApplySummary(summary);
    }

    public void ApplySummary(PolicyGroupSummary summary)
    {
        ArgumentNullException.ThrowIfNull(summary);
        var prevKindLabel = KindLabel;
        var prevSummaryLine = SummaryLine;
        var prevNodesTabLabel = NodesTabLabel;
        var prevRulesTabLabel = RulesTabLabel;

        Id = summary.Id;
        Name = summary.Name;
        Description = summary.Description;
        Kind = summary.Kind;
        IsBuiltin = summary.IsBuiltin;
        IsFilterGroup = summary.IsFilterGroup;
        IsSystemTarget = summary.IsSystemTarget;
        Enabled = summary.Enabled;
        IncludeAllNodes = summary.IncludeAllNodes;
        MemberCount = summary.MemberCount;
        RuleSetCount = summary.RuleSetCount;
        ManualRuleCount = summary.ManualRuleCount;
        CanDelete = summary.CanDelete;
        CanDisable = summary.CanDisable;

        if (IsSystemTarget)
        {
            ActiveTab = GroupDetailTab.Rules;
        }

        if (!string.Equals(prevKindLabel, KindLabel, StringComparison.Ordinal))
        {
            OnPropertyChanged(nameof(KindLabel));
        }

        if (!string.Equals(prevSummaryLine, SummaryLine, StringComparison.Ordinal))
        {
            OnPropertyChanged(nameof(SummaryLine));
        }

        if (!string.Equals(prevNodesTabLabel, NodesTabLabel, StringComparison.Ordinal))
        {
            OnPropertyChanged(nameof(NodesTabLabel));
        }

        if (!string.Equals(prevRulesTabLabel, RulesTabLabel, StringComparison.Ordinal))
        {
            OnPropertyChanged(nameof(RulesTabLabel));
        }
    }

    public void ApplyDetail(PolicyGroupDetail detail)
    {
        ArgumentNullException.ThrowIfNull(detail);
        var prevShowSearch = ShowMemberSearch;
        var prevHasSelected = HasSelectedMembers;
        var prevExcludedCount = _excludedNodeCount;
        var prevHasExcluded = HasExcludedNodes;
        var prevShowClear = ShowClearMembersButton;
        var prevMemberModeHint = MemberModeHint;
        var prevSummaryLine = SummaryLine;
        var prevHasCandidates = HasCandidates;
        var prevHasRuleSets = HasRuleSets;
        var prevHasManualRules = HasManualRules;
        var prevHasAnyRules = HasAnyRules;

        ApplySummary(detail.Summary);

        if (!IsEditingSettings)
        {
            EditName = detail.Summary.Name;
            EditDescription = detail.Summary.Description;
            EditKind = detail.Summary.Kind;
            EditTestUrl = detail.TestUrl ?? string.Empty;
            EditTestInterval = detail.TestInterval?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
            EditTestTolerance = detail.TestTolerance?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
            EditStrategy = string.IsNullOrWhiteSpace(detail.Strategy) ? "consistent-hashing" : detail.Strategy;
        }

        if (!HasMemberSearch)
        {
            _excludedNodeCount = detail.Summary.IncludeAllNodes
                ? detail.Candidates.Count(c => (c.KindLabel is "节点" or "链式") && c.Enabled && !c.Included)
                : 0;
        }
        else if (!detail.Summary.IncludeAllNodes)
        {
            _excludedNodeCount = 0;
        }

        CollectionSync.ReconcileSequence(SelectedMembers, detail.SelectedMembers);
        CollectionSync.ReconcileViewModels(
            Candidates,
            detail.Candidates,
            vm => vm.Name,
            c => c.Name,
            c => new GroupMemberCandidateItemViewModel(c),
            (vm, c) => vm.Apply(c),
            StringComparer.Ordinal);
        CollectionSync.ReconcileByKey(RuleSets, detail.RuleSets, r => r.Id, StringComparer.Ordinal);
        CollectionSync.ReconcileByKey(ManualRules, detail.ManualRules, m => m.Index);

        if (prevShowSearch != ShowMemberSearch) OnPropertyChanged(nameof(ShowMemberSearch));
        if (prevHasSelected != HasSelectedMembers) OnPropertyChanged(nameof(HasSelectedMembers));
        if (prevExcludedCount != _excludedNodeCount) OnPropertyChanged(nameof(ExcludedNodeCount));
        if (prevHasExcluded != HasExcludedNodes) OnPropertyChanged(nameof(HasExcludedNodes));
        if (prevShowClear != ShowClearMembersButton) OnPropertyChanged(nameof(ShowClearMembersButton));
        if (!string.Equals(prevMemberModeHint, MemberModeHint, StringComparison.Ordinal)) OnPropertyChanged(nameof(MemberModeHint));
        if (!string.Equals(prevSummaryLine, SummaryLine, StringComparison.Ordinal)) OnPropertyChanged(nameof(SummaryLine));
        if (prevHasCandidates != HasCandidates) OnPropertyChanged(nameof(HasCandidates));
        if (prevHasRuleSets != HasRuleSets) OnPropertyChanged(nameof(HasRuleSets));
        if (prevHasManualRules != HasManualRules) OnPropertyChanged(nameof(HasManualRules));
        if (prevHasAnyRules != HasAnyRules) OnPropertyChanged(nameof(HasAnyRules));
    }

    partial void OnEditKindChanged(GroupKind value)
    {
        OnPropertyChanged(nameof(ShowTestOptions));
        OnPropertyChanged(nameof(ShowToleranceOption));
        OnPropertyChanged(nameof(ShowStrategyOption));
    }

    partial void OnMemberSearchQueryChanged(string value)
    {
        OnPropertyChanged(nameof(ShowMemberSearch));
        OnPropertyChanged(nameof(HasMemberSearch));
        OnPropertyChanged(nameof(HasExcludedNodes));
        OnPropertyChanged(nameof(ShowClearMembersButton));
    }

    partial void OnIsMemberSearchForcedOpenChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowMemberSearch));
    }
}
