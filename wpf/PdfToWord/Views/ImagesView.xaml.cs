using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PdfToWord.ViewModels;

namespace PdfToWord.Views;

public partial class ImagesView : UserControl
{
    public ImagesView() => InitializeComponent();

    static string? DroppedImage(DragEventArgs e) =>
        e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files && ImagesViewModel.IsImageFile(files[0])
            ? files[0]
            : null;

    void OnCardDragOver(object sender, DragEventArgs e)
    {
        var ok = DroppedImage(e) != null;
        e.Effects = ok ? DragDropEffects.Copy : DragDropEffects.None;
        if (sender is Border b && ok) b.BorderBrush = (System.Windows.Media.Brush)FindResource("AccentFillColorDefaultBrush");
        e.Handled = true; // không để cửa sổ chính coi đây là thả PDF
    }

    void OnCardDragLeave(object sender, DragEventArgs e)
    {
        if (sender is Border b) b.ClearValue(Border.BorderBrushProperty);
    }

    async void OnCardDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (sender is not Border { DataContext: ImageCard card } b || DataContext is not ImagesViewModel vm) return;
        b.ClearValue(Border.BorderBrushProperty);
        if (DroppedImage(e) is string path) await vm.ReplaceAsync(card, path);
    }

    void OnImageClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string path } && DataContext is ImagesViewModel vm)
            vm.OpenImageCommand.Execute(path);
    }
}
