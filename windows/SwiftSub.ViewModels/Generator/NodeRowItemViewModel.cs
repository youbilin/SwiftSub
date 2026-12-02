using CommunityToolkit.Mvvm.ComponentModel;
using SwiftSub.Native.Models;

namespace SwiftSub.ViewModels.Generator;

/// <summary>
/// Observable wrapper for a single node or chain entry in the virtualized left node sidebar.
/// Supports in-place updates so toggling or refreshing nodes never destroys visual containers
/// or resets list scroll position.
/// </summary>
public sealed partial class NodeRowItemViewModel : ObservableObject
{
    public string Key { get; }
    public bool IsChain { get; }

    [ObservableProperty]
    public partial string Name { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ProtocolBadge { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string RegionLabel { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string SourceName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool HasWarning { get; set; }

    [ObservableProperty]
    public partial string? WarningSummary { get; set; }

    [ObservableProperty]
    public partial string? ChainRoute { get; set; }

    [ObservableProperty]
    public partial bool Enabled { get; set; }

    public string Subtitle => IsChain
        ? (ChainRoute ?? "链式代理")
        : (string.IsNullOrWhiteSpace(RegionLabel) ? SourceName : $"{RegionLabel} · {SourceName}");

    public NodeRowItemViewModel(NodeRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        Key = row.Key;
        IsChain = row.IsChain;
        Apply(row);
    }

    public void Apply(NodeRow row)
    {
        ArgumentNullException.ThrowIfNull(row);

        var prevSubtitle = Subtitle;
        Name = row.Name;
        ProtocolBadge = row.IsChain ? "链式" : row.ProtocolBadge;
        RegionLabel = row.RegionLabel;
        SourceName = row.SourceName;
        HasWarning = row.HasWarning;
        WarningSummary = row.WarningSummary;
        ChainRoute = row.ChainRoute;
        Enabled = row.Enabled;

        if (!string.Equals(prevSubtitle, Subtitle, StringComparison.Ordinal))
        {
            OnPropertyChanged(nameof(Subtitle));
        }
    }
}
