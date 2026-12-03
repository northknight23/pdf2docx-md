using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PdfToWord.Services;

namespace PdfToWord.ViewModels;

public enum ChapterState { None, Partial, Done }

public record ChapterRow(string Title, string File, int Done, int Total, ChapterState State, string StateText,
                         string CheckText, string CheckDetail, bool HasWarnings)
{
    public double Percent => Total == 0 ? 0 : 100.0 * Done / Total;
}

/// <summary>Trang Dịch: xuất .md theo chương, dịch tự động, nhập bản dịch, bảng tiến độ từng chương.</summary>
public partial class TranslateViewModel : ObservableObject, IPage
{
    public MainViewModel Main { get; }

    public ObservableCollection<ChapterRow> Chapters { get; } = [];
    public ObservableCollection<string> GeneralWarnings { get; } = [];
    public List<string> Models { get; } = ["opus", "sonnet"];

    [ObservableProperty] private string _model;
    [ObservableProperty] private string _pdfText = "";
    [ObservableProperty] private string _doneText = "—";
    [ObservableProperty] private string _chaptersText = "—";
    [ObservableProperty] private string _warnText = "—";
    [ObservableProperty] private bool _loading;
    [ObservableProperty] private string? _outputPath;

    JsonObject? _status;
    DateTime _lastLiveRefresh = DateTime.MinValue;

    public TranslateViewModel(MainViewModel main)
    {
        Main = main;
        var model = AppSettings.Get("claude_model", "opus");
        _model = Models.Contains(model) ? model : "opus";
        Loc.Instance.LanguageChanged += Render;
        main.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MainViewModel.Pdf)) RenderPdf(); };
        main.JobMessage += OnJobMessage;
        RenderPdf();
    }

    public string Folder => Main.ExportFolder;
    public bool HasFolder => Directory.Exists(Path.Combine(Folder, "_du-lieu"));

    partial void OnModelChanged(string value) => AppSettings.Set("claude_model", value);

    public void OnShown() => _ = RefreshAsync();

    public void OnFolderChanged()
    {
        OnPropertyChanged(nameof(Folder));
        OnPropertyChanged(nameof(HasFolder));
        _status = null;
        Render();
    }

    void RenderPdf() =>
        PdfText = Main.Pdf == null ? Loc.T("w_tr_no_pdf") : Loc.T("w_tr_pdf", ("name", Path.GetFileName(Main.Pdf.Path)));

    [RelayCommand]
    async Task RefreshAsync()
    {
        if (!HasFolder)
        {
            _status = null;
            Render();
            return;
        }
        Loading = true;
        try
        {
            _status = await Backend.CallAsync("status", Folder);
        }
        catch (BackendException)
        {
            _status = null;
        }
        finally
        {
            Loading = false;
        }
        Render();
    }

    void Render()
    {
        RenderPdf();
        Chapters.Clear();
        GeneralWarnings.Clear();
        if (_status == null)
        {
            DoneText = ChaptersText = WarnText = "—";
            OutputPath = null;
            return;
        }
        int warnCount = 0, chDone = 0, chTotal = 0;
        foreach (var node in _status["chapters"]!.AsArray())
        {
            var c = node!.AsObject();
            int done = c["done"]!.GetValue<int>(), total = c["total"]!.GetValue<int>();
            var state = done >= total ? ChapterState.Done : done == 0 ? ChapterState.None : ChapterState.Partial;
            var stateText = state switch
            {
                ChapterState.Done => Loc.T("w_ch_done"),
                ChapterState.None => Loc.T("w_ch_none"),
                _ => $"{(int)Math.Floor(100.0 * done / total)}%",
            };
            var warns = c["warnings"]!.AsArray()
                .Select(w => Loc.T(w!["key"]!.GetValue<string>(), w["params"] as JsonObject)).ToList();
            warnCount += warns.Count;
            chTotal++;
            if (state == ChapterState.Done) chDone++;
            // Tên file ("03 - Chapter 1") rõ hơn tiêu đề trong sách ("Chapter 1:" — có thể trùng giữa các phần)
            var file = c["file"]!.GetValue<string>();
            Chapters.Add(new ChapterRow(
                Path.GetFileNameWithoutExtension(file), file, done, total, state, stateText,
                state == ChapterState.None ? "—" : warns.Count == 0 ? Loc.T("w_ok") : Loc.T("w_n_warn", ("n", warns.Count)),
                string.Join("\n", warns), warns.Count > 0));
        }
        foreach (var w in _status["warnings"]!.AsArray())
        {
            var key = w!["key"]!.GetValue<string>();
            if (key == "warn_tr_untranslated") continue; // bảng chương đã thể hiện
            GeneralWarnings.Add(Loc.T(key, w["params"] as JsonObject));
            warnCount++;
        }
        DoneText = $"{_status["done"]} / {_status["total"]}";
        ChaptersText = $"{chDone} / {chTotal}";
        WarnText = warnCount.ToString();
        OutputPath = _status["output"]?.GetValue<string>();
    }

    void OnJobMessage(JsonObject msg)
    {
        // Đang dịch tự động: làm mới bảng chương mỗi ~20 giây (mỗi phần dịch xong được lưu ngay)
        if (msg["key"]?.GetValue<string>() == "st_cli_translating" && Main.CurrentPage == this
            && DateTime.Now - _lastLiveRefresh > TimeSpan.FromSeconds(20))
        {
            _lastLiveRefresh = DateTime.Now;
            _ = RefreshAsync();
        }
    }

    // ------------------------------------------------------------------

    [RelayCommand]
    void ChangeFolder()
    {
        var init = HasFolder ? Folder : Main.Convert.OutDir;
        var folder = Dialogs.PickFolder("dlg_pick_export", init);
        if (folder == null) return;
        if (!File.Exists(Path.Combine(folder, "_du-lieu", "book.json")))
        {
            Dialogs.Error("err_tr_not_folder", new JsonObject { ["path"] = folder });
            return;
        }
        Main.ExportFolder = folder;
        _ = RefreshAsync();
    }

    bool CheckFolder()
    {
        if (HasFolder) return true;
        Dialogs.Error("err_tr_not_folder", new JsonObject { ["path"] = Folder.Length > 0 ? Folder : "—" });
        return false;
    }

    [RelayCommand]
    async Task ExportAsync()
    {
        var cv = Main.Convert;
        if (!Main.EnsureIdle() || !await cv.ReadyPdfAsync()) return;
        var range = cv.PageRange("reflow");
        if (range == null) return;
        var outDir = cv.ValidOutDir();
        if (outDir == null) return;
        var folder = Path.Combine(outDir, Path.GetFileNameWithoutExtension(Main.Pdf!.Path) + " - ban dich");
        if (File.Exists(Path.Combine(folder, "_du-lieu", "book.json"))
            && !Dialogs.Confirm(Loc.T("ask_reexport", ("path", folder)), warning: true))
            return;
        var job = new JsonObject
        {
            ["kind"] = "export", ["pdf"] = Main.Pdf.Path, ["out"] = folder, ["fmt"] = cv.Fmt, ["engine"] = "reflow",
            ["page_count"] = Main.Pdf.Pages, ["start"] = range.Value.start, ["end"] = range.Value.end,
            ["strip_running"] = cv.StripRunning,
        };
        AppSettings.Set("last_out_dir", outDir);
        if (await Main.RunJobAsync(job, usesWord: false) != null)
            Main.ExportFolder = folder;
        await RefreshAsync();
    }

    [RelayCommand]
    async Task AutoAsync()
    {
        if (!Main.EnsureIdle() || !CheckFolder()) return;
        var env = Main.Settings.Env;
        if (env != null && env["claude"] == null)
        {
            Dialogs.Error("err_cli_missing");
            return;
        }
        var fmt = Main.Convert.Fmt;
        if (fmt == "doc" && !Main.Convert.WordReady()) return;
        await RefreshAsync();
        if (_status == null) return;
        int total = _status["total"]!.GetValue<int>(), missing = total - _status["done"]!.GetValue<int>();
        if (missing == 0)
        {
            Dialogs.Info(Loc.T("info_cli_nothing"));
            return;
        }
        var chapters = Chapters.Count(c => c.State != ChapterState.Done);
        if (!Dialogs.Confirm(Loc.T("ask_cli_start", ("model", Model), ("path", Folder), ("missing", missing),
                                   ("total", total), ("chapters", chapters))))
            return;
        await Main.RunJobAsync(new JsonObject { ["kind"] = "translate", ["out"] = Folder, ["fmt"] = fmt, ["model"] = Model },
                               usesWord: fmt == "doc");
        await RefreshAsync();
    }

    [RelayCommand]
    async Task ImportAsync()
    {
        if (!Main.EnsureIdle() || !CheckFolder()) return;
        var fmt = Main.Convert.Fmt;
        if (fmt == "doc" && !Main.Convert.WordReady()) return;
        await Main.RunJobAsync(new JsonObject { ["kind"] = "import", ["out"] = Folder, ["fmt"] = fmt },
                               usesWord: fmt == "doc");
        await RefreshAsync();
    }

    [RelayCommand]
    void OpenReport()
    {
        var path = Path.Combine(Folder, "_bao-cao-kiem-tra.md");
        if (File.Exists(path)) Dialogs.Open(path);
        else if (CheckFolder()) Dialogs.Info(Loc.T("err_tr_nothing", ("path", Path.Combine(Folder, "da-dich"))));
    }

    [RelayCommand]
    void OpenOutput()
    {
        if (OutputPath != null) Dialogs.Open(OutputPath);
    }

    [RelayCommand]
    void OpenFolder()
    {
        if (CheckFolder()) Dialogs.Open(Folder);
    }

    [RelayCommand]
    void OpenChapter(ChapterRow? row)
    {
        if (row != null) Dialogs.Reveal(Path.Combine(Folder, row.File));
    }
}
