using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using PdfToWord.Services;

namespace PdfToWord.ViewModels;

public record HistoryItem(string Id, DateTime Time, int Lines, int Size)
{
    public string Label => Time.ToString("dd/MM/yyyy HH:mm:ss", CultureInfo.InvariantCulture);
    public string Detail => Loc.T("w_hist_lines", ("n", Lines));
}

/// <summary>Một dòng so sánh: ' ' giống nhau · '-' chỉ có ở bản hiện tại (mất nếu khôi phục) ·
/// '+' chỉ có ở bản cũ (thêm lại nếu khôi phục) · '…' đoạn giống nhau được thu gọn.</summary>
public record DiffLine(char Kind, string Text)
{
    public string Prefix => Kind switch { '-' => "−", '+' => "+", _ => " " };
}

/// <summary>Cửa sổ Lịch sử sổ tay: các bản đã cất (mỗi lần lưu), so với bản hiện tại, khôi phục.</summary>
public partial class GlossaryHistoryViewModel(string path, string current) : ObservableObject
{
    public string Path { get; } = path;
    public string FileName => System.IO.Path.GetFileName(Path);
    public ObservableCollection<HistoryItem> Items { get; } = [];
    public ObservableCollection<DiffLine> Diff { get; } = [];

    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasSelection))] private HistoryItem? _selected;
    public bool HasSelection => Selected != null;
    [ObservableProperty] private string _versionText = "";
    [ObservableProperty] private string _summary = "";
    [ObservableProperty] private bool _showFull;
    [ObservableProperty] private bool _isEmpty;

    /// <summary>Nội dung bản người dùng chọn khôi phục (null = đóng không khôi phục).</summary>
    public string? RestoreText { get; set; }

    int _seq;

    public async Task LoadAsync()
    {
        try
        {
            var r = await Backend.CallAsync("glossary-history", Path);
            Items.Clear();
            foreach (var n in r["items"]!.AsArray())
                Items.Add(new HistoryItem(n!["id"]!.GetValue<string>(),
                                          DateTime.Parse(n["time"]!.GetValue<string>(), CultureInfo.InvariantCulture),
                                          n["lines"]!.GetValue<int>(), n["size"]!.GetValue<int>()));
        }
        catch (BackendException e)
        {
            Dialogs.Error(e);
        }
        IsEmpty = Items.Count == 0;
        Selected = Items.FirstOrDefault();
    }

    async partial void OnSelectedChanged(HistoryItem? value)
    {
        var seq = ++_seq;
        Diff.Clear();
        VersionText = Summary = "";
        if (value == null) return;
        string text;
        try
        {
            text = (await Backend.CallAsync("glossary-history", Path, value.Id))["text"]!.GetValue<string>();
        }
        catch (BackendException e)
        {
            if (seq == _seq) Dialogs.Error(e);
            return;
        }
        if (seq != _seq) return;
        VersionText = text;
        var lines = Compare(current, text);
        int added = lines.Count(l => l.Kind == '+'), removed = lines.Count(l => l.Kind == '-');
        Summary = added + removed == 0 ? Loc.T("w_hist_same") : Loc.T("w_hist_summary", ("a", added), ("r", removed));
        foreach (var l in lines) Diff.Add(l);
    }

    static string[] SplitLines(string t) => t.Replace("\r\n", "\n").TrimEnd('\n').Split('\n');

    /// <summary>So sánh từng dòng (LCS), chỉ giữ các dòng khác + 2 dòng ngữ cảnh mỗi bên.</summary>
    public static List<DiffLine> Compare(string currentText, string oldText, int context = 2)
    {
        var a = SplitLines(currentText);
        var b = SplitLines(oldText);
        int pre = 0;
        while (pre < a.Length && pre < b.Length && a[pre] == b[pre]) pre++;
        int suf = 0;
        while (suf < a.Length - pre && suf < b.Length - pre && a[^(suf + 1)] == b[^(suf + 1)]) suf++;
        int n = a.Length - pre - suf, m = b.Length - pre - suf;
        var lcs = new int[n + 1, m + 1];
        for (var i = n - 1; i >= 0; i--)
            for (var j = m - 1; j >= 0; j--)
                lcs[i, j] = a[pre + i] == b[pre + j] ? lcs[i + 1, j + 1] + 1 : Math.Max(lcs[i + 1, j], lcs[i, j + 1]);
        var all = new List<DiffLine>();
        for (var k = 0; k < pre; k++) all.Add(new(' ', a[k]));
        int x = 0, y = 0;
        while (x < n || y < m)
        {
            if (x < n && y < m && a[pre + x] == b[pre + y]) { all.Add(new(' ', a[pre + x])); x++; y++; }
            else if (y < m && (x == n || lcs[x, y + 1] >= lcs[x + 1, y])) { all.Add(new('+', b[pre + y])); y++; }
            else { all.Add(new('-', a[pre + x])); x++; }
        }
        for (var k = a.Length - suf; k < a.Length; k++) all.Add(new(' ', a[k]));

        // Thu gọn đoạn giống nhau dài
        var keep = new bool[all.Count];
        for (var i = 0; i < all.Count; i++)
            if (all[i].Kind != ' ')
                for (var k = Math.Max(0, i - context); k <= Math.Min(all.Count - 1, i + context); k++) keep[k] = true;
        var output = new List<DiffLine>();
        for (var i = 0; i < all.Count; i++)
        {
            if (keep[i]) { output.Add(all[i]); continue; }
            var start = i;
            while (i + 1 < all.Count && !keep[i + 1]) i++;
            output.Add(new('…', Loc.T("w_hist_skipped", ("n", i - start + 1))));
        }
        return output;
    }
}
