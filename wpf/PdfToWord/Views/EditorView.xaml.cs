using System.Windows;
using System.Windows.Controls;
using PdfToWord.ViewModels;

namespace PdfToWord.Views;

public partial class EditorView : UserControl
{
    public EditorView() => InitializeComponent();

    /// <summary>Chữ đang bôi đen trong ô mà menu chuột phải thuộc về.</summary>
    static string Selection(object sender) =>
        sender is MenuItem { Parent: ContextMenu { PlacementTarget: TextBox box } } ? box.SelectedText : "";

    async void OnAddTerm(object sender, RoutedEventArgs e)
    {
        if (DataContext is EditorViewModel vm) await vm.AddTermAsync(Selection(sender));
    }

    async void OnAddBanned(object sender, RoutedEventArgs e)
    {
        if (DataContext is EditorViewModel vm) await vm.AddBannedAsync(Selection(sender));
    }
}
