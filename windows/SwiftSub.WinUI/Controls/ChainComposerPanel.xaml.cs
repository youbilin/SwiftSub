using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using SwiftSub.ViewModels.Generator;
using Windows.System;

namespace SwiftSub.WinUI.Controls;

public sealed partial class ChainComposerPanel : UserControl
{
    public GeneratorViewModel? ViewModel
    {
        get => (GeneratorViewModel?)GetValue(ViewModelProperty);
        set => SetValue(ViewModelProperty, value);
    }

    public static readonly DependencyProperty ViewModelProperty =
        DependencyProperty.Register(
            nameof(ViewModel),
            typeof(GeneratorViewModel),
            typeof(ChainComposerPanel),
            new PropertyMetadata(null));

    public ChainComposerPanel()
    {
        InitializeComponent();
    }

    private void ChainName_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter && ViewModel is not null)
        {
            e.Handled = true;
            ViewModel.SaveChain();
        }
    }

    private void EditChain_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is null || sender is not FrameworkElement { Tag: string name })
        {
            return;
        }

        var chain = ViewModel.Chains.FirstOrDefault(c => c.Name == name);
        if (chain is not null)
        {
            ViewModel.BeginEditChain(chain);
        }
    }

    private void DeleteChain_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string name })
        {
            ViewModel?.DeleteChain(name);
        }
    }

    private void ChainEnabled_Toggled(object sender, RoutedEventArgs e)
    {
        if (ViewModel is null || sender is not ToggleSwitch { Tag: string name } toggle)
        {
            return;
        }

        var chain = ViewModel.Chains.FirstOrDefault(c => c.Name == name);
        if (chain is not null && chain.Enabled != toggle.IsOn)
        {
            ViewModel.ToggleChainEnabled(name, toggle.IsOn);
        }
    }
}
