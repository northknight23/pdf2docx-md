using System.Windows.Controls;

namespace PdfToWord.Views;

/// <summary>GridView không tự giãn cột: cho một cột chiếm hết phần bề ngang còn lại của bảng.</summary>
static class ColumnFill
{
    public static void Fill(ListView list, GridViewColumn column, double min)
    {
        if (list.View is not GridView grid || list.ActualWidth <= 0) return;
        var others = grid.Columns.Where(c => c != column).Sum(c => double.IsNaN(c.Width) ? c.ActualWidth : c.Width);
        column.Width = Math.Max(min, list.ActualWidth - others - 36); // chừa thanh cuộn + viền
    }
}
