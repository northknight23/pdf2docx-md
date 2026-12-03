using System.Windows;

namespace PdfToWord.Views;

/// <summary>Hộp thoại hỏi một dòng chữ. Trả về null nếu bấm Huỷ.</summary>
public partial class InputWindow : Window
{
    InputWindow(string title, string prompt, string initial)
    {
        InitializeComponent();
        Title = title;
        Heading.Text = title;
        Prompt.Text = prompt;
        Answer.Text = initial;
        Loaded += (_, _) => { Answer.Focus(); Answer.SelectAll(); };
    }

    public static string? Ask(string title, string prompt, string initial = "")
    {
        var w = new InputWindow(title, prompt, initial) { Owner = Application.Current.MainWindow };
        return w.ShowDialog() == true ? w.Answer.Text : null;
    }

    void OnOk(object sender, RoutedEventArgs e) => DialogResult = true;
}
