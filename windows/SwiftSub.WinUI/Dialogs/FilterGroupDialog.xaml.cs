using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SwiftSub.Native.Models;
using SwiftSub.ViewModels.Generator;
using SwiftSub.WinUI.Helpers;

namespace SwiftSub.WinUI.Dialogs;

public sealed partial class FilterGroupDialog : ContentDialog
{
    private readonly GeneratorViewModel _viewModel;
    private readonly string? _originalName;
    private readonly List<(string Code, CheckBox Box)> _regionBoxes = [];

    public FilterGroupDialog(GeneratorViewModel viewModel, FilterGroupSummary? existing = null)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        _viewModel = viewModel;
        _originalName = existing?.Name;
        InitializeComponent();

        Title = existing is null ? "新建按条件筛选组" : $"编辑筛选组：{existing.Name}";

        var selectedRegions = new HashSet<string>(existing?.Regions ?? [], StringComparer.OrdinalIgnoreCase);

        const int columns = 4;
        for (int c = 0; c < columns; c++)
        {
            RegionsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }

        var totalRows = (GeneratorViewModel.AllRegions.Count + columns - 1) / columns;
        for (int r = 0; r < totalRows; r++)
        {
            RegionsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }

        for (int i = 0; i < GeneratorViewModel.AllRegions.Count; i++)
        {
            var (code, label) = GeneratorViewModel.AllRegions[i];
            var cb = new CheckBox
            {
                Content = $"{label} ({code})",
                MinWidth = 0,
                IsChecked = selectedRegions.Contains(code),
            };
            Grid.SetRow(cb, i / columns);
            Grid.SetColumn(cb, i % columns);
            RegionsGrid.Children.Add(cb);
            _regionBoxes.Add((code, cb));
        }

        if (existing is not null)
        {
            GroupNameBox.Text = existing.Name;
            SourcesBox.Text = string.Join(", ", existing.Sources);
            IncludeKeywordsBox.Text = string.Join(", ", existing.IncludeKeywords);
            ExcludeKeywordsBox.Text = string.Join(", ", existing.ExcludeKeywords);
        }
    }

    private void ContentDialog_PrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        try
        {
            ThemeHelper.SetInfoBar(ErrorBar, null);
            var regions = _regionBoxes.Where(x => x.Box.IsChecked == true).Select(x => x.Code).ToList();
            var input = new UpsertFilterGroupInput(
                OriginalName: _originalName,
                Name: GroupNameBox.Text.Trim(),
                Regions: regions,
                Sources: SplitCsv(SourcesBox.Text),
                IncludeKeywords: SplitCsv(IncludeKeywordsBox.Text),
                ExcludeKeywords: SplitCsv(ExcludeKeywordsBox.Text));

            _viewModel.UpsertFilterGroup(input);
        }
        catch (SwiftSubEngineException ex)
        {
            ThemeHelper.SetInfoBar(ErrorBar, ex.Message);
            args.Cancel = true;
        }
    }

    private static List<string> SplitCsv(string text) =>
        [.. text.Split([',', '，', ';', '；'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
}
