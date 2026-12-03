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
/// Observable view model for a single expandable <c>PolicyGroupAccordionCard</c>.
/// </summary>
public sealed partial class PolicyGroupCardViewModel : ObservableObject
{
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
    public ObservableCollection<GroupMemberCandidate> Candidates { get; } = [];
    public ObservableCollection<RuleSetItem> RuleSets { get; } = [];
    public ObservableCollection<ManualRuleItem> ManualRules { get; } = [];

    public bool ShowMemberSearch => Candidates.Count > 8 || !string.IsNullOrWhiteSpace(MemberSearchQuery) || IsMemberSearchForcedOpen;
    public bool HasMemberSearch => !string.IsNullOrWhiteSpace(MemberSearchQuery);
    public bool HasSelectedMembers => SelectedMembers.Count > 0;
    public bool HasCandidates => Candidates.Count > 0;
    public bool HasRuleSets => RuleSets.Count > 0;
    public bool HasManualRules => ManualRules.Count > 0;
    public bool HasAnyRules => RuleSets.Count > 0 || ManualRules.Count > 0;
    public bool ShowTestOptions => EditKind is GroupKind.UrlTest or GroupKind.Fallback or GroupKind.LoadBalance;
    public bool ShowToleranceOption => EditKind == GroupKind.UrlTest;
    public bool ShowStrategyOption => EditKind == GroupKind.LoadBalance;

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

            var nodePart = IncludeAllNodes ? $"全部节点 ({MemberCount})" : $"{MemberCount} 个成员";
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

        CollectionSync.ReconcileSequence(SelectedMembers, detail.SelectedMembers);
        CollectionSync.ReconcileByKey(Candidates, detail.Candidates, c => c.Name, StringComparer.Ordinal);
        CollectionSync.ReconcileByKey(RuleSets, detail.RuleSets, r => r.Id, StringComparer.Ordinal);
        CollectionSync.ReconcileByKey(ManualRules, detail.ManualRules, m => m.Index);

        if (prevShowSearch != ShowMemberSearch) OnPropertyChanged(nameof(ShowMemberSearch));
        if (prevHasSelected != HasSelectedMembers) OnPropertyChanged(nameof(HasSelectedMembers));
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
    }

    partial void OnIsMemberSearchForcedOpenChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowMemberSearch));
    }
}
