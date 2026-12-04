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

    /// <summary>Kéo một ảnh chưa gán (thả vào ô ảnh gốc như thả file từ Explorer).</summary>
    void OnUnassignedMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || sender is not FrameworkElement { DataContext: UnassignedImage u } el)
            return;
        if (e.OriginalSource is Button || (e.OriginalSource as DependencyObject)?.FindParent<Button>() != null) return;
        DragDrop.DoDragDrop(el, new DataObject(DataFormats.FileDrop, new[] { u.Path }), DragDropEffects.Move | DragDropEffects.Copy);
    }

    void OnImageClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string path } && DataContext is ImagesViewModel vm)
            vm.OpenImageCommand.Execute(path);
    }
}

static class VisualTreeExtensions
{
    public static T? FindParent<T>(this DependencyObject d) where T : DependencyObject
    {
        for (var p = System.Windows.Media.VisualTreeHelper.GetParent(d); p != null; p = System.Windows.Media.VisualTreeHelper.GetParent(p))
            if (p is T t) return t;
        return null;
    }
}
