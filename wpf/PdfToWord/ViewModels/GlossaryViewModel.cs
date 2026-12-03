using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PdfToWord.Services;

namespace PdfToWord.ViewModels;

/// <summary>Trang Sổ tay: sửa so-tay-dich.md của tool hoặc _so-tay-dich.md của thư mục dịch.</summary>
public partial class GlossaryViewModel(MainViewModel main) : ObservableObject, IPage
{
    public MainViewModel Main { get; } = main;

    [ObservableProperty] private bool _useFolder;
    [ObservableProperty] private string _text = "";
    [ObservableProperty] private bool _isDirty;
    [ObservableProperty] private string _message = "";

    bool _loading;
    string _loadedPath = "";

    public bool HasFolder => Main.Translate.HasFolder;

    public string FilePath => UseFolder && HasFolder
        ? Path.Combine(Main.ExportFolder, "_so-tay-dich.md")
        : Path.Combine(Backend.AppDir, "so-tay-dich.md");

    public void OnShown()
    {
        OnPropertyChanged(nameof(HasFolder));
        if (!IsDirty) Load();
    }

    public void OnFolderChanged()
    {
        OnPropertyChanged(nameof(HasFolder));
        if (!HasFolder && UseFolder && !IsDirty) UseFolder = false;
        else if (UseFolder && !IsDirty) Load();
    }

    partial void OnUseFolderChanging(bool value)
    {
        // đổi sổ tay khi chưa lưu → hỏi trước (không huỷ được việc đổi ở đây, nên chỉ hỏi để lưu)
        if (IsDirty && Dialogs.Confirm(Loc.T("w_ask_discard")) == false) Save();
    }

    partial void OnUseFolderChanged(bool value) => Load();

    partial void OnTextChanged(string value)
    {
        if (_loading) return;
        IsDirty = true;
        Message = Loc.T("w_gl_dirty");
    }

    [RelayCommand]
    void Load()
    {
        OnPropertyChanged(nameof(FilePath));
        _loading = true;
        try
        {
            _loadedPath = FilePath;
            Text = File.Exists(_loadedPath) ? File.ReadAllText(_loadedPath, Encoding.UTF8) : "";
            IsDirty = false;
            Message = _loadedPath;
        }
        catch (Exception e)
        {
            Dialogs.Error("err_io", new JsonObject { ["detail"] = e.Message });
        }
        finally
        {
            _loading = false;
        }
    }

    [RelayCommand]
    void Save()
    {
        if (_loadedPath.Length == 0) return;
        try
        {
            File.WriteAllText(_loadedPath, Text.Replace("\r\n", "\n").Replace("\n", "\r\n"), new UTF8Encoding(false));
            IsDirty = false;
            Message = Loc.T("w_gl_saved", ("name", Path.GetFileName(_loadedPath)));
        }
        catch (Exception e)
        {
            Dialogs.Error("err_io", new JsonObject { ["detail"] = e.Message });
        }
    }

    [RelayCommand]
    void OpenEditor()
    {
        if (File.Exists(FilePath)) Dialogs.Open(FilePath);
    }

    /// <summary>Rời trang / đóng app khi chưa lưu → hỏi bỏ thay đổi.</summary>
    public bool CanLeave()
    {
        if (!IsDirty) return true;
        if (!Dialogs.Confirm(Loc.T("w_ask_discard"), warning: true)) return false;
        Load();
        return true;
    }
}
