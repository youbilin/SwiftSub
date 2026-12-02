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

    public bool ShowMemberSearch => Candidates.Count > 8 || !string.IsNullOrWhiteSpace(MemberSearchQuery);
    public bool HasMemberSearch => !string.IsNullOrWhiteSpace(MemberSearchQuery);
    public bool ShowTestOptions => EditKind is GroupKind.UrlTest or GroupKind.Fallback or GroupKind.LoadBalance;
    public bool ShowToleranceOption => EditKind == GroupKind.UrlTest;
    public bool ShowStrategyOption => EditKind == GroupKind.LoadBalance;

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

        OnPropertyChanged(nameof(KindLabel));
        OnPropertyChanged(nameof(SummaryLine));
    }

    public void ApplyDetail(PolicyGroupDetail detail)
    {
        ArgumentNullException.ThrowIfNull(detail);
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

        SyncCollection(SelectedMembers, detail.SelectedMembers);
        SyncCollection(Candidates, detail.Candidates);
        SyncCollection(RuleSets, detail.RuleSets);
        SyncCollection(ManualRules, detail.ManualRules);

        OnPropertyChanged(nameof(ShowMemberSearch));
        OnPropertyChanged(nameof(HasMemberSearch));
        OnPropertyChanged(nameof(ShowTestOptions));
        OnPropertyChanged(nameof(ShowToleranceOption));
        OnPropertyChanged(nameof(ShowStrategyOption));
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

    private static void SyncCollection<T>(ObservableCollection<T> target, IReadOnlyList<T> source)
    {
        target.Clear();
        foreach (var item in source)
        {
            target.Add(item);
        }
    }
}
