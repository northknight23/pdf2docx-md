using System.Diagnostics;
using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using Microsoft.Win32;

namespace PdfToWord.Services;

public static class Dialogs
{
    static Window? Owner => Application.Current?.MainWindow;

    /// <summary>Chỉ dùng khi tự kiểm tra: hộp thoại không hiện ra mà ghi vào đây (Confirm trả về true).</summary>
    public static Action<string>? Sink { get; set; }

    /// <summary>Tự kiểm tra: câu trả lời giả cho AskSave (true lưu / false bỏ / null huỷ).</summary>
    public static bool? SinkSaveAnswer { get; set; } = true;

    static bool Sunk(string kind, string text)
    {
        if (Sink == null) return false;
        Sink($"[{kind}] {text}");
        return true;
    }

    public static void Error(string key, JsonObject? p = null)
    {
        if (Sunk("error", Loc.T(key, p))) return;
        MessageBox.Show(Owner!, Loc.T(key, p), Loc.T("title_error"), MessageBoxButton.OK, MessageBoxImage.Error);
    }

    public static void Error(BackendException e) => Error(e.Key, e.Params);

    public static void Info(string text)
    {
        if (Sunk("info", text)) return;
        MessageBox.Show(Owner!, text, Loc.T("app_title"), MessageBoxButton.OK, MessageBoxImage.Information);
    }

    public static void Warn(string text)
    {
        if (Sunk("warn", text)) return;
        MessageBox.Show(Owner!, text, Loc.T("title_warning"), MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    public static bool Confirm(string text, bool warning = false) =>
        Sunk("confirm", text) || MessageBox.Show(Owner!, text, Loc.T("title_confirm"), MessageBoxButton.YesNo,
                        warning ? MessageBoxImage.Warning : MessageBoxImage.Question) == MessageBoxResult.Yes;

    /// <summary>Có thay đổi chưa lưu: true = lưu, false = bỏ thay đổi, null = huỷ (ở lại).</summary>
    public static bool? AskSave(string text)
    {
        if (Sunk("asksave", text)) return SinkSaveAnswer;
        return MessageBox.Show(Owner!, text, Loc.T("title_confirm"), MessageBoxButton.YesNoCancel,
                               MessageBoxImage.Warning) switch
        {
            MessageBoxResult.Yes => true,
            MessageBoxResult.No => false,
            _ => null,
        };
    }

    public static string? PickPdf(string initialDir)
    {
        var d = new OpenFileDialog
        {
            Title = Loc.T("dlg_pick_pdf"),
            Filter = $"{Loc.T("ft_pdf")}|*.pdf|{Loc.T("ft_all")}|*.*",
            InitialDirectory = Directory.Exists(initialDir) ? initialDir : "",
        };
        return d.ShowDialog(Owner) == true ? d.FileName : null;
    }

    /// <summary>Chọn nhiều ảnh một lúc; mảng rỗng nếu bấm Huỷ.</summary>
    public static string[] PickImages(string initialDir)
    {
        var d = new OpenFileDialog
        {
            Title = Loc.T("w_dlg_pick_img"),
            Filter = $"{Loc.T("ft_img")}|*.jpg;*.jpeg;*.png;*.jfif;*.gif;*.bmp;*.tif;*.tiff;*.webp|{Loc.T("ft_all")}|*.*",
            InitialDirectory = Directory.Exists(initialDir) ? initialDir : "",
            Multiselect = true,
        };
        return d.ShowDialog(Owner) == true ? d.FileNames : [];
    }

    public static string? PickImage(string initialDir)
    {
        var d = new OpenFileDialog
        {
            Title = Loc.T("w_dlg_pick_img"),
            Filter = $"{Loc.T("ft_img")}|*.jpg;*.jpeg;*.png;*.jfif;*.gif;*.bmp;*.tif;*.tiff;*.webp|{Loc.T("ft_all")}|*.*",
            InitialDirectory = Directory.Exists(initialDir) ? initialDir : "",
        };
        return d.ShowDialog(Owner) == true ? d.FileName : null;
    }

    public static string? PickFolder(string titleKey, string initialDir)
    {
        var d = new OpenFolderDialog
        {
            Title = Loc.T(titleKey),
            InitialDirectory = Directory.Exists(initialDir) ? initialDir : "",
        };
        return d.ShowDialog(Owner) == true ? d.FolderName : null;
    }

    /// <summary>Mở file/thư mục bằng chương trình mặc định của Windows.</summary>
    public static void Open(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception e) { Error("err_io", new JsonObject { ["detail"] = e.Message }); }
    }

    /// <summary>Mở Explorer và chọn sẵn file.</summary>
    public static void Reveal(string path)
    {
        if (File.Exists(path))
            Process.Start("explorer.exe", $"/select,\"{path}\"");
        else if (Directory.Exists(path))
            Open(path);
    }
}
