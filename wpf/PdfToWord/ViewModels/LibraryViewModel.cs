using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PdfToWord.Services;

namespace PdfToWord.ViewModels;

public record VolumeRow(string Folder, string Name, int Done, int Total, bool HasOutput, string GlossaryState = "")
{
    public double Percent => Total == 0 ? 0 : 100.0 * Done / Total;
    public string ProgressText => Loc.T("w_lib_vol_progress", ("done", Done), ("total", Total));

    /// <summary>Trạng thái bản sao sổ tay trong tập: synced / outdated / own_richer ("" = không rõ).</summary>
    public bool HasGlossaryState => GlossaryState.Length > 0;
    public bool GlossaryWarn => GlossaryState == "own_richer";
    public string GlossaryText => GlossaryState.Length == 0 ? "" : Loc.T("w_lib_gl_" + GlossaryState);
    public string GlossaryTip => GlossaryState.Length == 0 ? "" : Loc.T("w_lib_gl_tip_" + GlossaryState);
}

public record SeriesCard(string Dir, string Name, string Glossary, string Summary, double Percent, bool IsCurrent,
                         bool Missing, List<VolumeRow> Volumes)
{
    public bool HasVolumes => Volumes.Count > 0;
    public bool CanShowEmpty => !Missing && Volumes.Count == 0;
}

/// <summary>Trang Thư viện: các bộ truyện (mỗi bộ một sổ tay) và các tập của từng bộ.</summary>
public partial class LibraryViewModel(MainViewModel main) : ObservableObject, IPage
{
    public MainViewModel Main { get; } = main;
    public ObservableCollection<SeriesCard> Series { get; } = [];

    [ObservableProperty] private bool _isEmpty;
    [ObservableProperty] private bool _loading;

    CancellationTokenSource? _refreshCts;

    public void OnShown() => _ = RefreshAsync();

    /// <summary>Đổi ngôn ngữ: tóm tắt từng bộ ("n tập · đã dịch…") được dựng lại.</summary>
    public void OnLanguageChanged()
    {
        if (Series.Count > 0) _ = RefreshAsync();
    }

    [RelayCommand]
    public async Task RefreshAsync()
    {
        _refreshCts?.Cancel();
        var cts = _refreshCts = new CancellationTokenSource();
        var dirs = Main.SeriesDirs.ToList();
        if (dirs.Count == 0)
        {
            Series.Clear();
            IsEmpty = true;
            Loading = false; // lần làm mới trước (đã bị huỷ) có thể đã bật cờ này
            return;
        }
        Loading = true;
        JsonObject r;
        try
        {
            r = await Backend.CallAsync(["library", .. dirs], null, cts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (BackendException e)
        {
            if (cts == _refreshCts) { Loading = false; Dialogs.Error(e); }
            return;
        }
        if (cts != _refreshCts) return;
        Series.Clear();
        foreach (var n in r["series"]!.AsArray())
        {
            var s = n!.AsObject();
            var dir = s["dir"]!.GetValue<string>();
            if (s["missing"]?.GetValue<bool>() == true)
            {
                Series.Add(new SeriesCard(dir, Path.GetFileName(dir), "", Loc.T("w_lib_missing", ("dir", dir)), 0,
                                          false, true, []));
                continue;
            }
            var vols = s["volumes"]!.AsArray().Select(v => new VolumeRow(
                v!["folder"]!.GetValue<string>(),
                v["source"]?.GetValue<string>() is { Length: > 0 } src ? Path.GetFileNameWithoutExtension(src)
                    : Path.GetFileName(v["folder"]!.GetValue<string>()),
                v["done"]!.GetValue<int>(), v["total"]!.GetValue<int>(),
                v["has_output"]?.GetValue<bool>() == true,
                v["glossary_state"]?.GetValue<string>() ?? "")).ToList();
            int done = s["done"]!.GetValue<int>(), total = s["total"]!.GetValue<int>();
            Series.Add(new SeriesCard(
                dir, s["name"]!.GetValue<string>(), s["glossary"]!.GetValue<string>(),
                Loc.T("w_lib_summary", ("vols", vols.Count), ("done", done), ("total", total))
                    + " · " + Loc.T("w_lib_gl_lines", ("n", s["glossary_lines"]?.GetValue<int>() ?? 0)),
                total == 0 ? 0 : 100.0 * done / total,
                string.Equals(dir, Main.CurrentSeries, StringComparison.OrdinalIgnoreCase), false, vols));
        }
        IsEmpty = Series.Count == 0;
        Loading = false;
    }

    [RelayCommand]
    async Task AddAsync()
    {
        var vm = new NewSeriesViewModel(Main.SeriesDirs.Where(SeriesInfo.IsSeries).ToList());
        var w = new Views.NewSeriesWindow(vm) { Owner = System.Windows.Application.Current.MainWindow };
        if (w.ShowDialog() != true || vm.CreatedDir == null) return;
        Main.AddSeriesDir(vm.CreatedDir);
        Main.CurrentSeries = vm.CreatedDir;
        await RefreshAsync();
    }

    [RelayCommand]
    async Task UseAsync(SeriesCard? card)
    {
        if (card == null || card.Missing) return;
        Main.CurrentSeries = card.Dir;
        await RefreshAsync();
    }

    [RelayCommand]
    void OpenVolume(VolumeRow? vol)
    {
        if (vol == null) return;
        var s = SeriesInfo.Find(vol.Folder);
        if (s != null) Main.CurrentSeries = s;
        Main.ExportFolder = vol.Folder;
        Main.GoTo(Main.Translate);
    }

    [RelayCommand]
    void OpenGlossary(SeriesCard? card)
    {
        if (card == null || card.Missing) return;
        Main.CurrentSeries = card.Dir;
        Main.Glossary.ShowSeries();
        Main.GoTo(Main.Glossary);
    }

    /// <summary>Chép sổ tay bộ cho mọi tập của bộ (tập có sổ tay riêng dài hơn → hỏi trước).</summary>
    [RelayCommand]
    async Task SyncGlossaryAsync(SeriesCard? card)
    {
        if (card == null || card.Missing) return;
        if (await GlossaryViewModel.SyncSeriesAsync(card.Dir) is int n) Dialogs.Info(Loc.T("w_gl_sync_done", ("n", n)));
        await RefreshAsync();
        _ = Main.Glossary.RefreshStatusAsync();
    }

    [RelayCommand]
    void OpenFolder(SeriesCard? card)
    {
        if (card != null && Directory.Exists(card.Dir)) Dialogs.Open(card.Dir);
    }

    [RelayCommand]
    async Task RemoveAsync(SeriesCard? card)
    {
        if (card == null || !Dialogs.Confirm(Loc.T("w_lib_remove_ask", ("name", card.Name)))) return;
        Main.RemoveSeriesDir(card.Dir);
        await RefreshAsync();
    }
}
