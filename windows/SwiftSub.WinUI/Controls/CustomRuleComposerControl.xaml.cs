using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using SwiftSub.ViewModels.Rules;
using SwiftSub.WinUI.Helpers;
using Windows.System;
using Windows.UI.Core;

namespace SwiftSub.WinUI.Controls;

public sealed partial class CustomRuleComposerControl : UserControl
{
    public static readonly DependencyProperty GuidedInputHeightProperty =
        DependencyProperty.Register(
            nameof(GuidedInputHeight),
            typeof(double),
            typeof(CustomRuleComposerControl),
            new PropertyMetadata(116d));

    public static readonly DependencyProperty RawInputHeightProperty =
        DependencyProperty.Register(
            nameof(RawInputHeight),
            typeof(double),
            typeof(CustomRuleComposerControl),
            new PropertyMetadata(176d));

    public double GuidedInputHeight
    {
        get => (double)GetValue(GuidedInputHeightProperty);
        set => SetValue(GuidedInputHeightProperty, value);
    }

    public double RawInputHeight
    {
        get => (double)GetValue(RawInputHeightProperty);
        set => SetValue(RawInputHeightProperty, value);
    }

    private string _targetGroupName = string.Empty;
    private CustomRuleInputMode _mode = CustomRuleInputMode.Guided;
    private bool _initializing = true;

    public string TargetGroupName
    {
        get => _targetGroupName;
        set
        {
            _targetGroupName = value ?? string.Empty;
            UpdatePreview();
        }
    }

    public IReadOnlyCollection<string>? KnownTargets { get; set; }

    public int CurrentRuleCount { get; private set; }

    public event EventHandler? InputChanged;
    public event EventHandler? SubmitRequested;

    public CustomRuleComposerControl()
    {
        InitializeComponent();

        foreach (var opt in CustomRuleBuilder.MatchTypes)
        {
            MatchTypeCombo.Items.Add(new ComboBoxItem
            {
                Content = opt.DisplayLabel,
                Tag = opt.Kind,
            });
        }

        MatchTypeCombo.SelectedIndex = 0;
        _initializing = false;
        ApplySelectedMatchType(resetNoResolve: true);
    }

    public void FocusActiveInput()
    {
        if (_mode == CustomRuleInputMode.Guided)
        {
            GuidedValuesBox.Focus(FocusState.Programmatic);
        }
        else
        {
            RawRulesBox.Focus(FocusState.Programmatic);
        }
    }

    public bool TryBuildSubmission(
        bool ensureTarget,
        out string payload,
        out int count,
        out string errorMessage)
    {
        IReadOnlyList<string> lines;
        if (_mode == CustomRuleInputMode.Guided)
        {
            var opt = GetSelectedOption();
            var noResolve = opt.SupportsNoResolve && NoResolveCheckBox.IsChecked == true;
            lines = CustomRuleBuilder.BuildGuidedRules(
                opt.Kind,
                GuidedValuesBox.Text,
                _targetGroupName,
                noResolve,
                includeTarget: ensureTarget,
                knownTargets: KnownTargets);
        }
        else
        {
            lines = CustomRuleBuilder.BuildRawRules(
                RawRulesBox.Text,
                _targetGroupName,
                ensureTarget: ensureTarget,
                knownTargets: KnownTargets);
        }

        if (lines.Count == 0)
        {
            payload = string.Empty;
            count = 0;
            errorMessage = _mode == CustomRuleInputMode.Guided
                ? "请输入或粘贴至少一条匹配内容。"
                : "请输入或粘贴至少一条规则行。";
            return false;
        }

        payload = string.Join('\n', lines);
        count = lines.Count;
        errorMessage = string.Empty;
        return true;
    }

    private RuleMatchTypeOption GetSelectedOption()
    {
        var kind = (MatchTypeCombo.SelectedItem as ComboBoxItem)?.Tag as string;
        return CustomRuleBuilder.FindOption(kind);
    }

    private void GuidedModeBtn_Click(object sender, RoutedEventArgs e)
    {
        ThemeHelper.KeepChecked(sender);
        SetMode(CustomRuleInputMode.Guided);
    }

    private void RawModeBtn_Click(object sender, RoutedEventArgs e)
    {
        ThemeHelper.KeepChecked(sender);
        if (_mode == CustomRuleInputMode.Guided && string.IsNullOrWhiteSpace(RawRulesBox.Text))
        {
            var opt = GetSelectedOption();
            var noResolve = opt.SupportsNoResolve && NoResolveCheckBox.IsChecked == true;
            var generated = CustomRuleBuilder.BuildGuidedRules(
                opt.Kind,
                GuidedValuesBox.Text,
                _targetGroupName,
                noResolve,
                includeTarget: false,
                knownTargets: KnownTargets);
            if (generated.Count > 0)
            {
                RawRulesBox.Text = string.Join(Environment.NewLine, generated);
            }
        }

        SetMode(CustomRuleInputMode.Raw);
    }

    private void SetMode(CustomRuleInputMode mode)
    {
        _mode = mode;
        GuidedModeBtn.IsChecked = mode == CustomRuleInputMode.Guided;
        RawModeBtn.IsChecked = mode == CustomRuleInputMode.Raw;
        GuidedPanel.Visibility = mode == CustomRuleInputMode.Guided ? Visibility.Visible : Visibility.Collapsed;
        RawPanel.Visibility = mode == CustomRuleInputMode.Raw ? Visibility.Visible : Visibility.Collapsed;
        UpdatePreview();
        FocusActiveInput();
    }

    private void MatchTypeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing)
        {
            return;
        }

        ApplySelectedMatchType(resetNoResolve: true);
    }

    private void NoResolveCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (!_initializing)
        {
            UpdatePreview();
        }
    }

    private void InputText_Changed(object sender, TextChangedEventArgs e)
    {
        if (!_initializing)
        {
            UpdatePreview();
        }
    }

    private void InputText_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        var ctrlDown = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control)
            .HasFlag(CoreVirtualKeyStates.Down);
        if (ctrlDown && e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            SubmitRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    private void ApplySelectedMatchType(bool resetNoResolve)
    {
        var opt = GetSelectedOption();
        GuidedValuesBox.PlaceholderText = opt.Placeholder;
        NoResolveCheckBox.Visibility = opt.SupportsNoResolve ? Visibility.Visible : Visibility.Collapsed;
        if (resetNoResolve)
        {
            _initializing = true;
            NoResolveCheckBox.IsChecked = opt.DefaultNoResolve;
            _initializing = false;
        }

        UpdatePreview();
    }

    private void UpdatePreview()
    {
        if (PreviewText is null)
        {
            return;
        }

        var opt = GetSelectedOption();
        IReadOnlyList<string> previewLines;
        if (_mode == CustomRuleInputMode.Guided)
        {
            var noResolve = opt.SupportsNoResolve && NoResolveCheckBox.IsChecked == true;
            previewLines = CustomRuleBuilder.BuildGuidedRules(
                opt.Kind,
                GuidedValuesBox.Text,
                _targetGroupName,
                noResolve,
                includeTarget: true,
                knownTargets: KnownTargets);
        }
        else
        {
            previewLines = CustomRuleBuilder.BuildRawRules(
                RawRulesBox.Text,
                _targetGroupName,
                ensureTarget: true,
                knownTargets: KnownTargets);
        }

        CurrentRuleCount = previewLines.Count;
        CountBadgeBorder.Visibility = CurrentRuleCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        CountBadgeText.Text = $"{CurrentRuleCount} 条规则";

        var summary = CustomRuleBuilder.FormatPreviewSummary(previewLines, _mode, opt);
        PreviewText.Text = summary;
        ToolTipService.SetToolTip(
            PreviewText,
            previewLines.Count > 0 ? string.Join(Environment.NewLine, previewLines.Take(12)) : summary);

        InputChanged?.Invoke(this, EventArgs.Empty);
    }
}
