using System.Windows;
using PdfToWord.ViewModels;

namespace PdfToWord.Views;

public partial class GlossaryHistoryWindow : Window
{
    public GlossaryHistoryWindow(GlossaryHistoryViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        Loaded += async (_, _) => await vm.LoadAsync();
    }

    void OnRestore(object sender, RoutedEventArgs e)
    {
        var vm = (GlossaryHistoryViewModel)DataContext;
        if (vm.Selected == null || vm.VersionText.Length == 0) return;
        vm.RestoreText = vm.VersionText;
        DialogResult = true;
    }
}
