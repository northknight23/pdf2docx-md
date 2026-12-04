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
        Vm.GoTo(Vm.Convert);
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
        if (!Vm.ConfirmClose()) return;
        // Ẩn cửa sổ ngay: phần dọn dẹp sau Huỷ (dừng Python, tắt Word chạy ngầm, xoá file tạm, kiểm tra lại Word
        // sau vài giây) chạy tiếp ở nền rồi app mới thoát hẳn — không còn cửa sổ "treo" vài giây.
        Hide();
        await Vm.ShutdownAsync();
        _closeConfirmed = true;
        Close();
    }
}
