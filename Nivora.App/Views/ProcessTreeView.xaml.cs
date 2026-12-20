using System.Windows;
using System.Windows.Controls;
using Nivora.App.ViewModels;

namespace Nivora.App.Views;

public partial class ProcessTreeView : UserControl
{
    public ProcessTreeView() => InitializeComponent();

    private void OnSelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (DataContext is ProcessTreeViewModel vm && e.NewValue is TreeNodeViewModel node) vm.Selected = node;
    }
}
