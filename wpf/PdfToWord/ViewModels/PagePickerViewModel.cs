using System.Collections.ObjectModel;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PdfToWord.Services;

namespace PdfToWord.ViewModels;

public partial class PageTile(int no) : ObservableObject
{
    public int No { get; } = no;
    public string Label => Loc.T("w_pp_page", ("n", No));
    [ObservableProperty] private BitmapImage? _thumb;
    [ObservableProperty] private bool _skipped;
}

/// <summary>Bước 0: chọn các trang PDF bỏ đi trước khi xuất .md (trang bị bỏ không có trong .md lẫn file Word).</summary>
public partial class PagePickerViewModel : ObservableObject
{
    public ObservableCollection<PageTile> Pages { get; } = [];
    public string PdfName { get; }

    /// <summary>Thư mục sẽ xuất vào (hiện ở đầu cửa sổ để biết trước, tránh tạo nhầm tập mới).</summary>
    public string Destination { get; init; } = "";

    [ObservableProperty] private string _rangeText = "";
    [ObservableProperty] private string _summary = "";
    [ObservableProperty] private string _error = "";
    [ObservableProperty] private bool _loading = true;

    readonly string _pdf;
    readonly HashSet<int> _initial;
    int? _anchor;

    public PagePickerViewModel(string pdf, int pageCount, IEnumerable<int> skipped)
    {
        _pdf = pdf;
        PdfName = Path.GetFileName(pdf);
        _initial = skipped.Where(p => p >= 1 && p <= pageCount).ToHashSet();
        for (var i = 1; i <= pageCount; i++)
            Pages.Add(new PageTile(i) { Skipped = _initial.Contains(i) });
        Sync();
    }

    public List<int> SkippedPages => Pages.Where(p => p.Skipped).Select(p => p.No).ToList();

    /// <summary>Tạo ảnh nhỏ các trang (Python, có cache) rồi nạp dần vào lưới.</summary>
    public async Task LoadThumbsAsync()
    {
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                                   "PdfToWord", "thumbs");
            var r = await Backend.CallAsync(["thumbs", _pdf, dir], TimeSpan.FromMinutes(5), CancellationToken.None);
            var files = r["files"]!.AsArray().Select(f => f!.GetValue<string>()).ToList();
            var bitmaps = await Task.Run(() => files.Select(f => ConvertViewModel.LoadBitmap(f, 150)).ToList());
            for (var i = 0; i < bitmaps.Count && i < Pages.Count; i++)
                Pages[i].Thumb = bitmaps[i];
        }
        catch (BackendException e)
        {
            Error = Loc.T(e.Key, e.Params);
        }
        finally
        {
            Loading = false;
        }
    }

    /// <summary>Bấm một trang: đảo trạng thái. Shift: đặt cả đoạn từ trang bấm trước đó theo trạng thái mới.</summary>
    public void Toggle(PageTile tile, bool shift)
    {
        var target = !tile.Skipped;
        if (shift && _anchor is int a)
        {
            int lo = Math.Min(a, tile.No), hi = Math.Max(a, tile.No);
            foreach (var p in Pages.Where(p => p.No >= lo && p.No <= hi)) p.Skipped = target;
        }
        else
        {
            tile.Skipped = target;
        }
        _anchor = tile.No;
        Sync();
    }

    [RelayCommand]
    void Apply()
    {
        var parsed = ParseRanges(RangeText, Pages.Count, out var bad);
        if (bad != null)
        {
            Error = Loc.T("w_pp_bad", ("text", bad));
            return;
        }
        foreach (var p in Pages) p.Skipped = parsed.Contains(p.No);
        Sync();
    }

    [RelayCommand]
    void KeepAll()
    {
        foreach (var p in Pages) p.Skipped = false;
        Sync();
    }

    void Sync()
    {
        var skip = SkippedPages;
        RangeText = FormatRanges(skip);
        Summary = Loc.T("w_pp_summary", ("keep", Pages.Count - skip.Count), ("total", Pages.Count), ("skip", skip.Count));
        Error = "";
    }

    /// <summary>Kiểm tra trước khi xuất; trả về lỗi để hiện, hoặc null nếu được.</summary>
    public string? Validate()
    {
        // Người dùng gõ vào ô mà chưa bấm Áp dụng → áp dụng luôn
        if (RangeText.Trim() != FormatRanges(SkippedPages))
        {
            Apply();
            if (Error.Length > 0) return Error;
        }
        return SkippedPages.Count >= Pages.Count ? Loc.T("w_pp_none_left") : null;
    }

    // ------------------------------------------------------------------

    static readonly Regex Part = new(@"^\s*(\d+)\s*(?:[-–]\s*(\d+))?\s*$");

    /// <summary>"1-4, 150, 300-302" → {1,2,3,4,150,300,301,302}. bad = phần không hiểu được.</summary>
    public static HashSet<int> ParseRanges(string text, int max, out string? bad)
    {
        bad = null;
        var set = new HashSet<int>();
        foreach (var raw in text.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries))
        {
            var m = Part.Match(raw);
            if (!m.Success)
            {
                bad = raw.Trim();
                return set;
            }
            int a = int.Parse(m.Groups[1].Value), b = m.Groups[2].Success ? int.Parse(m.Groups[2].Value) : a;
            if (a > b) (a, b) = (b, a);
            if (a < 1 || b > max)
            {
                bad = raw.Trim();
                return set;
            }
            for (var i = a; i <= b; i++) set.Add(i);
        }
        return set;
    }

    /// <summary>{1,2,3,4,150} → "1-4, 150".</summary>
    public static string FormatRanges(IEnumerable<int> pages)
    {
        var parts = new List<string>();
        int? start = null, prev = null;
        foreach (var p in pages.Distinct().Order())
        {
            if (prev != null && p == prev + 1) { prev = p; continue; }
            if (start != null) parts.Add(start == prev ? $"{start}" : $"{start}-{prev}");
            start = prev = p;
        }
        if (start != null) parts.Add(start == prev ? $"{start}" : $"{start}-{prev}");
        return string.Join(", ", parts);
    }
}
