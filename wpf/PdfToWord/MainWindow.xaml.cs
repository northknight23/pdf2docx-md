using System.ComponentModel;
using System.IO;
using System.Windows;
using PdfToWord.ViewModels;

namespace PdfToWord;

public partial class MainWindow : Window
{
    bool _closeConfirmed;

    public MainWindow()
    {
        InitializeComponent();
    }

    MainViewModel Vm => (MainViewModel)DataContext;

    static string? DroppedPdf(DragEventArgs e) =>
        e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files
        && Path.GetExtension(files[0]).Equals(".pdf", StringComparison.OrdinalIgnoreCase)
            ? files[0]
            : null;

    void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = DroppedPdf(e) != null && !Vm.IsBusy ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    /// <summary>Thả file PDF vào bất cứ đâu trong cửa sổ → mở ở trang Chuyển đổi.</summary>
    async void OnDrop(object sender, DragEventArgs e)
    {
        if (DroppedPdf(e) is not string pdf || Vm.IsBusy) return;
        Vm.SelectedNav = Vm.NavItems[0];
        await Vm.Convert.LoadPdfAsync(pdf);
    }

    protected override async void OnClosing(CancelEventArgs e)
    {
        if (_closeConfirmed)
        {
            base.OnClosing(e);
            return;
        }
        e.Cancel = true;
        if (await Vm.TryCloseAsync())
        {
            _closeConfirmed = true;
            Close();
        }
    }
}
