using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PdfToWord.ViewModels;

namespace PdfToWord.Views;

public partial class PagePickerWindow : Window
{
    public PagePickerWindow(PagePickerViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        Loaded += async (_, _) => await vm.LoadThumbsAsync();
    }

    PagePickerViewModel Vm => (PagePickerViewModel)DataContext;

    void OnTileClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is ListBoxItem { DataContext: PageTile tile })
        {
            Vm.Toggle(tile, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
            e.Handled = true; // không để ListBox chọn/bôi đậm ô
        }
    }

    void OnExport(object sender, RoutedEventArgs e)
    {
        if (Vm.Validate() is string error)
        {
            Vm.Error = error;
            return;
        }
        DialogResult = true;
    }
}
