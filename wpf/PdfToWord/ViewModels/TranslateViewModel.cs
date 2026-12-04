using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PdfToWord.Services;

namespace PdfToWord.ViewModels;

public enum ChapterState { None, Partial, Done, Skipped }

public enum StepState { Todo, Current, Done }

/// <summary>Một bước của quy trình trên trang Dịch: ① Xuất → ② Dịch → ③ Soát lại → ④ Ra file Word.</summary>
public record StepItem(int Number, string Title, string Detail, StepState State, IRelayCommand? Command)
{
    public bool IsDone => State == StepState.Done;
    public bool IsCurrent => State == StepState.Current;
    public string Badge => IsDone ? "\uE73E" : Number.ToString();   // ✓ (Segoe Fluent Icons) hoặc số bước
    public string StateText => State switch
    {
        StepState.Done => Loc.T("w_step_done"),
        StepState.Current => Loc.T("w_step_next"),
        _ => "",
    };
}

public record ChapterRow(string Title, string File, int Done, int Total, ChapterState State, string StateText,
                         string CheckText, string CheckDetail, bool HasWarnings, bool Skipped)
{
    public double Percent => Total == 0 ? 0 : 100.0 * Done / Total;
}

/// <summary>Trang Dịch: xuất .md theo chương, dịch tự động, nhập bản dịch, bảng tiến độ từng chương.</summary>
public partial class TranslateViewModel : ObservableObject, IPage
{
    public MainViewModel Main { get; }

    public ObservableCollection<ChapterRow> Chapters { get; } = [];
    public ObservableCollection<string> GeneralWarnings { get; } = [];
    public ObservableCollection<StepItem> Steps { get; } = [];
    public List<string> Models { get; } = ["opus", "sonnet"];

    [ObservableProperty] private string _model;
    [ObservableProperty] private string _pdfText = "";
    [ObservableProperty] private string _doneText = "—";
    [ObservableProperty] private string _chaptersText = "—";
    [ObservableProperty] private string _warnText = "—";
    [ObservableProperty] private bool _loading;
    [ObservableProperty] private string? _outputPath;
    [ObservableProperty] private string _pagesSkippedText = "";
    [ObservableProperty] private string _seriesText = "";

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

    public void OnShown()
    {
        _ = RefreshAsync();
        _ = FindSourcePdfAsync();
    }

    /// <summary>Tập đang mở chưa có PDF tương ứng được nạp → tìm PDF gốc (tên ghi trong book.json) quanh thư mục tập
    /// và trong bộ truyện, nạp luôn — khỏi phải sang trang Chuyển đổi chọn lại.</summary>
    public async Task FindSourcePdfAsync()
    {
        if (!HasFolder || Main.IsBusy) return;
        if (Main.Pdf != null && SourceMatches(Folder, Main.Pdf.Path)) return;
        if (SourceOf(Folder) is not string src) return;
        var folder = Folder;
        var found = await Task.Run(() => SearchPdf(folder, src));
        if (found != null && folder == Folder && !Main.IsBusy
            && (Main.Pdf == null || !SourceMatches(Folder, Main.Pdf.Path)))
            await Main.Convert.LoadPdfAsync(found);
    }

    static string? SearchPdf(string folder, string source)
    {
        var want = NormalizeName(source);
        var roots = new List<string>();
        for (var d = Path.GetDirectoryName(folder); d != null && roots.Count < 2; d = Path.GetDirectoryName(d))
            roots.Add(d);
        if (SeriesInfo.Find(folder) is string s) roots.Add(s);
        foreach (var root in roots.Distinct())
        {
            try
            {
                var hit = Directory.EnumerateFiles(root, "*.pdf", new EnumerationOptions
                    { RecurseSubdirectories = true, MaxRecursionDepth = 3, IgnoreInaccessible = true })
                    .FirstOrDefault(p => NormalizeName(p) == want);
                if (hit != null) return hit;
            }
            catch (Exception) { /* thư mục không đọc được → thử chỗ khác */ }
        }
        return null;
    }

    [RelayCommand]
    async Task PickPdfAsync()
    {
        var init = Main.Pdf != null ? Path.GetDirectoryName(Main.Pdf.Path)! : HasFolder ? Path.GetDirectoryName(Folder)! : "";
        if (Dialogs.PickPdf(init) is string path) await Main.Convert.LoadPdfAsync(path);
    }

    public void OnFolderChanged()
    {
        OnPropertyChanged(nameof(Folder));
        OnPropertyChanged(nameof(HasFolder));
        _status = null;
        Render();
        if (Main.CurrentPage == this) _ = FindSourcePdfAsync();
    }

    void RenderPdf()
    {
        PdfText = Main.Pdf == null ? Loc.T("w_tr_no_pdf") : Loc.T("w_tr_pdf", ("name", Path.GetFileName(Main.Pdf.Path)));
        if (Main.Pdf != null && ExportPlan(Main.Pdf.Path) is { } plan)
            PdfText += "  ·  " + (plan.IntoCurrent
                ? Loc.T("w_tr_export_ask", ("name", SeriesInfo.Name(Main.CurrentSeries)))
                : Loc.T("w_tr_export_to", ("path", plan.Folder)));
        var s = SeriesInfo.Find(Folder);
        SeriesText = !HasFolder ? "" : s != null ? Loc.T("w_tr_series", ("name", SeriesInfo.Name(s))) : Loc.T("w_tr_no_series");
    }

    public void OnSeriesChanged() => RenderPdf();

    /// <summary>Nơi xuất một PDF.
    /// Folder = cạnh PDF (thư mục "Lưu vào"). Nếu thư mục đó đã nằm trong một bộ truyện (bất kỳ bộ nào) → giữ nguyên:
    /// tập thuộc đúng bộ chứa PDF, không bao giờ bị kéo sang bộ khác. Chỉ khi nó KHÔNG thuộc bộ nào mà đang dùng một
    /// bộ → đề xuất xuất vào bộ đang dùng (SeriesFolder, IntoCurrent = true) và hỏi người dùng trước.</summary>
    record ExportPlanInfo(string Folder, string? SeriesFolder, bool IntoCurrent);

    /// <summary>"Mushoku Tensei_Redundant Reincarnation Vol. 3.pdf" ~ "Mushoku Tensei Redundant Reincarnation Vol. 3.pdf"</summary>
    public static string NormalizeName(string name) =>
        new string(Path.GetFileNameWithoutExtension(name).ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    /// <summary>Tên PDF nguồn ghi trong book.json của một tập; null nếu không đọc được.</summary>
    public static string? SourceOf(string folder)
    {
        try
        {
            using var f = File.OpenRead(Path.Combine(folder, "_du-lieu", "book.json"));
            using var doc = System.Text.Json.JsonDocument.Parse(f);
            return doc.RootElement.TryGetProperty("source", out var s) ? s.GetString() : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    static bool SourceMatches(string folder, string pdfPath) =>
        SourceOf(folder) is string src && NormalizeName(src) == NormalizeName(pdfPath);

    ExportPlanInfo? ExportPlan(string pdfPath)
    {
        // Đang mở đúng tập của PDF này (book.json ghi tên PDF nguồn) → xuất lại vào chính tập đó, dù thư mục
        // không nằm cạnh PDF hay tên khác một dấu "_" (vd. "Vol. 3.pdf" ↔ "Mushoku Tensei Redundant… - ban dich")
        if (HasFolder && SourceMatches(Folder, pdfPath))
            return new ExportPlanInfo(Folder, null, false);
        var outDir = Main.Convert.OutDir.Trim().Trim('"');
        if (outDir.Length == 0) outDir = Path.GetDirectoryName(pdfPath) ?? "";
        if (outDir.Length == 0) return null;
        var name = Path.GetFileNameWithoutExtension(pdfPath) + " - ban dich";
        var beside = Path.Combine(outDir, name);
        var current = Main.CurrentSeries;
        if (SeriesInfo.Find(outDir) != null || !SeriesInfo.IsSeries(current))
            return new ExportPlanInfo(beside, null, false);
        return new ExportPlanInfo(beside, Path.Combine(current, name), true);
    }

    [RelayCommand]
    async Task RefreshAsync()
    {
        // Lần làm mới mới nhất thắng: huỷ lần trước (kill luôn process Python của nó) để kết quả cũ
        // về sau không ghi đè kết quả mới.
        _refreshCts?.Cancel();
        var cts = _refreshCts = new CancellationTokenSource();
        if (!HasFolder)
        {
            _status = null;
            Loading = false; // lần làm mới trước (đã bị huỷ) có thể đã bật cờ này
            Render();
            return;
        }
        Loading = true;
        JsonObject? status;
        try
        {
            status = await Backend.CallAsync(["status", Folder], null, cts.Token);
        }
        catch (OperationCanceledException)
        {
            return; // đã có lần làm mới mới hơn
        }
        catch (BackendException)
        {
            status = null;
        }
        if (cts != _refreshCts) return;
        Loading = false;
        _status = status;
        Render();
    }

    CancellationTokenSource? _refreshCts;

    void Render()
    {
        RenderPdf();
        Chapters.Clear();
        GeneralWarnings.Clear();
        if (_status == null)
        {
            DoneText = ChaptersText = WarnText = "—";
            OutputPath = null;
            PagesSkippedText = "";
            RenderSteps(0, 0, 0);
            return;
        }
        int warnCount = 0, chDone = 0, chTotal = 0;
        foreach (var node in _status["chapters"]!.AsArray())
        {
            var c = node!.AsObject();
            int done = c["done"]!.GetValue<int>(), total = c["total"]!.GetValue<int>();
            var skipped = c["skipped"]?.GetValue<bool>() == true;
            var state = skipped ? ChapterState.Skipped
                : done >= total ? ChapterState.Done : done == 0 ? ChapterState.None : ChapterState.Partial;
            var stateText = state switch
            {
                ChapterState.Skipped => Loc.T("w_ch_skipped"),
                ChapterState.Done => Loc.T("w_ch_done"),
                ChapterState.None => Loc.T("w_ch_none"),
                _ => $"{(int)Math.Floor(100.0 * done / total)}%",
            };
            var warns = c["warnings"]!.AsArray()
                .Select(w => Loc.T(w!["key"]!.GetValue<string>(), w["params"] as JsonObject)).ToList();
            warnCount += warns.Count;
            if (!skipped) chTotal++;
            if (state == ChapterState.Done) chDone++;
            // Tên file ("03 - Chapter 1") rõ hơn tiêu đề trong sách ("Chapter 1:" — có thể trùng giữa các phần)
            var file = c["file"]!.GetValue<string>();
            Chapters.Add(new ChapterRow(
                Path.GetFileNameWithoutExtension(file), file, done, total, state, stateText,
                state is ChapterState.None or ChapterState.Skipped ? "—"
                    : warns.Count == 0 ? Loc.T("w_ok") : Loc.T("w_n_warn", ("n", warns.Count)),
                string.Join("\n", warns), warns.Count > 0, skipped));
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
        var pages = _status["skip_pages"] is JsonArray a ? a.Select(x => x!.GetValue<int>()).ToList() : [];
        PagesSkippedText = pages.Count == 0 ? ""
            : Loc.T("w_tr_pages_skipped", ("n", pages.Count), ("pages", PagePickerViewModel.FormatRanges(pages)));
        RenderSteps(_status["done"]!.GetValue<int>(), _status["total"]!.GetValue<int>(), warnCount);
    }

    /// <summary>Trạng thái 4 bước. Bước đầu tiên chưa xong = "làm tiếp" (tô màu nhấn).</summary>
    void RenderSteps(int done, int total, int warnings)
    {
        var exported = HasFolder && _status != null;
        var translated = exported && total > 0 && done >= total;
        var reviewed = translated && warnings == 0;
        var wordUpToDate = exported && OutputPath != null && File.Exists(OutputPath)
                           && File.GetLastWriteTime(OutputPath) >= NewestTranslation();
        bool[] ok = [exported, translated, reviewed, wordUpToDate];
        var current = Array.IndexOf(ok, false);
        StepState St(int i) => ok[i] ? StepState.Done : i == current ? StepState.Current : StepState.Todo;
        Steps.Clear();
        Steps.Add(new StepItem(1, Loc.T("w_step_export"), Loc.T("w_step_export_d"), St(0), ExportCommand));
        Steps.Add(new StepItem(2, Loc.T("w_step_translate"),
            exported ? Loc.T("w_step_translate_d", ("done", done), ("total", total)) : "", St(1), AutoCommand));
        Steps.Add(new StepItem(3, Loc.T("w_step_review"),
            translated ? (warnings == 0 ? Loc.T("w_ok") : Loc.T("w_n_warn", ("n", warnings))) : Loc.T("w_step_review_d"),
            St(2), GoEditorCommand));
        Steps.Add(new StepItem(4, Loc.T("w_step_import"),
            wordUpToDate ? Loc.T("w_step_import_ok") : OutputPath != null ? Loc.T("w_step_import_old") : "",
            St(3), ImportCommand));
    }

    /// <summary>Lần sửa bản dịch gần nhất (file trong da-dich/) — file Word cũ hơn thì cần nhập lại.</summary>
    DateTime NewestTranslation()
    {
        try
        {
            var dir = Path.Combine(Folder, "da-dich");
            return Directory.Exists(dir)
                ? Directory.EnumerateFiles(dir).Select(File.GetLastWriteTime).DefaultIfEmpty(DateTime.MinValue).Max()
                : DateTime.MinValue;
        }
        catch (Exception)
        {
            return DateTime.MinValue;
        }
    }

    [RelayCommand]
    void GoEditor()
    {
        var first = Chapters.FirstOrDefault(c => c.HasWarnings) ?? Chapters.FirstOrDefault(c => !c.Skipped);
        if (first != null) Main.Editor.Open(first.File, first.HasWarnings);
        Main.GoTo(Main.Editor);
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

    /// <summary>Trang đã bỏ ở lần xuất trước (book.json); null nếu không đọc được.</summary>
    static List<int>? ReadSkipPages(string manifest)
    {
        try
        {
            using var f = File.OpenRead(manifest);
            using var doc = System.Text.Json.JsonDocument.Parse(f);
            return doc.RootElement.TryGetProperty("skip_pages", out var arr)
                ? arr.EnumerateArray().Select(x => x.GetInt32()).Order().ToList()
                : [];
        }
        catch (Exception)
        {
            return null;
        }
    }

    static bool HasTranslations(string folder)
    {
        var done = Path.Combine(folder, "da-dich");
        return Directory.Exists(done) && Directory.EnumerateFiles(done).Any();
    }

    /// <summary>Bật/tắt "Bỏ qua" cho một chương: chương bỏ qua không dịch, không kiểm tra, lược khỏi file Word.</summary>
    [RelayCommand]
    async Task ToggleSkipAsync(ChapterRow? row)
    {
        if (row == null || !HasFolder) return;
        var names = Chapters.Where(c => c.Skipped).Select(c => c.File).ToHashSet();
        if (!names.Add(row.File)) names.Remove(row.File);
        try
        {
            await Backend.CallAsync(["skip", Folder, .. names]);
        }
        catch (BackendException e)
        {
            Dialogs.Error(e);
        }
        await RefreshAsync();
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
        var outDir = cv.ValidOutDir();
        if (outDir == null) return;
        var pdf = Main.Pdf!;
        var plan = ExportPlan(pdf.Path)!;
        var folder = plan.Folder;
        if (plan.IntoCurrent)
        {
            // PDF không thuộc bộ nào: hỏi có đưa tập mới vào bộ đang dùng không (Không = xuất cạnh PDF như thường)
            if (Dialogs.Confirm(Loc.T("w_tr_export_into_series", ("name", SeriesInfo.Name(Main.CurrentSeries)),
                                      ("series", plan.SeriesFolder), ("beside", plan.Folder))))
                folder = plan.SeriesFolder!;
        }
        var manifest = Path.Combine(folder, "_du-lieu", "book.json");
        var exported = File.Exists(manifest);
        if (exported && !Dialogs.Confirm(Loc.T("ask_reexport", ("path", folder)), warning: true))
            return;

        // Bước 0: chọn trang. Mặc định = trang đã bỏ ở lần xuất trước; chưa xuất bao giờ → các trang
        // nằm ngoài khoảng "từ … đến …" ở trang Chuyển đổi (nếu có chọn khoảng).
        var previous = exported ? ReadSkipPages(manifest) : null;
        var initial = previous ?? (cv.RangeCustom && cv.From >= 1 && cv.To >= cv.From
            ? Enumerable.Range(1, pdf.Pages).Where(p => p < cv.From || p > cv.To).ToList()
            : []);
        var picker = new PagePickerViewModel(pdf.Path, pdf.Pages, initial)
        {
            Destination = Loc.T("w_tr_export_to", ("path", folder)),
        };
        var window = new Views.PagePickerWindow(picker) { Owner = System.Windows.Application.Current.MainWindow };
        if (window.ShowDialog() != true) return;
        var skip = picker.SkippedPages;
        if (exported && HasTranslations(folder) && !skip.SequenceEqual(previous ?? [])
            && !Dialogs.Confirm(Loc.T("w_pp_changed_translated"), warning: true))
            return;

        var job = new JsonObject
        {
            ["kind"] = "export", ["pdf"] = pdf.Path, ["out"] = folder, ["fmt"] = cv.Fmt, ["engine"] = "reflow",
            ["page_count"] = pdf.Pages, ["strip_running"] = cv.StripRunning,
            ["skip_pages"] = new JsonArray(skip.Select(p => (JsonNode)p).ToArray()),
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
        var chapters = Chapters.Count(c => c.State is ChapterState.None or ChapterState.Partial);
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
        if (row == null) return;
        // Nháy đúp một chương → mở ở trang Biên tập (chương có cảnh báo: chỉ hiện đoạn có cảnh báo)
        Main.Editor.Open(row.File, row.HasWarnings);
        Main.GoTo(Main.Editor);
    }
}
