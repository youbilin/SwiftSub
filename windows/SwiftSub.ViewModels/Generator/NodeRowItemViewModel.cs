using CommunityToolkit.Mvvm.ComponentModel;
using SwiftSub.Native.Models;

namespace SwiftSub.ViewModels.Generator;

/// <summary>
/// Observable wrapper for a single node or chain entry in the virtualized left node sidebar.
/// </summary>
public sealed partial class NodeRowItemViewModel : ObservableObject
{
    public string Key { get; }
    public bool IsChain { get; }
    public string Name { get; }
    public string ProtocolBadge { get; }
    public string RegionLabel { get; }
    public string SourceName { get; }
    public bool HasWarning { get; }
    public string? WarningSummary { get; }
    public string? ChainRoute { get; }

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
        Name = row.Name;
        ProtocolBadge = row.IsChain ? "链式" : row.ProtocolBadge;
        RegionLabel = row.RegionLabel;
        SourceName = row.SourceName;
        HasWarning = row.HasWarning;
        WarningSummary = row.WarningSummary;
        ChainRoute = row.ChainRoute;
        Enabled = row.Enabled;
    }
}
