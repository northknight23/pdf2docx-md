using System.Windows;

namespace PdfToWord.Views;

/// <summary>Hộp thoại hỏi một dòng chữ. Trả về null nếu bấm Huỷ.</summary>
public partial class InputWindow : Window
{
    InputWindow(string title, string prompt)
    {
        InitializeComponent();
        Title = title;
        Heading.Text = title;
        Prompt.Text = prompt;
        Loaded += (_, _) => Answer.Focus();
    }

    public static string? Ask(string title, string prompt)
    {
        var w = new InputWindow(title, prompt) { Owner = Application.Current.MainWindow };
        return w.ShowDialog() == true ? w.Answer.Text : null;
    }

    void OnOk(object sender, RoutedEventArgs e) => DialogResult = true;
}
