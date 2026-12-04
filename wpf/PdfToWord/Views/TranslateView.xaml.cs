using System.Windows.Controls;
using System.Windows.Input;
using PdfToWord.ViewModels;

namespace PdfToWord.Views;

public partial class TranslateView : UserControl
{
    public TranslateView() => InitializeComponent();

    /// <summary>Cột "Chương" giãn theo bề ngang bảng (các cột khác giữ cỡ cố định).</summary>
    void OnListSizeChanged(object sender, System.Windows.SizeChangedEventArgs e) =>
        ColumnFill.Fill(ChapterList, ChapterColumn, 220);

    /// <summary>Nháy đúp một chương → mở Explorer, chọn sẵn file .md của chương đó.</summary>
    void OnRowDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ChapterList.SelectedItem is ChapterRow row && DataContext is TranslateViewModel vm)
            vm.OpenChapterCommand.Execute(row);
    }
}
