using System.Windows;
using PdfToWord.ViewModels;

namespace PdfToWord.Views;

public partial class NewSeriesWindow : Window
{
    public NewSeriesWindow(NewSeriesViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
    }

    async void OnCreate(object sender, RoutedEventArgs e)
    {
        IsEnabled = false;
        var ok = await ((NewSeriesViewModel)DataContext).CreateAsync();
        IsEnabled = true;
        if (ok) DialogResult = true;
    }
}
