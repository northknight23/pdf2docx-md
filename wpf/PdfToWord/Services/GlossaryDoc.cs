using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;

namespace PdfToWord.Services;

/// <summary>Một dòng bảng Thuật ngữ: | Tiếng Anh | Tiếng Việt | Ghi chú |</summary>
public partial class TermRow : ObservableObject
{
    [ObservableProperty] private string _en = "";
    [ObservableProperty] private string _vi = "";
    [ObservableProperty] private string _note = "";
    public bool IsEmpty => En.Trim().Length == 0 && Vi.Trim().Length == 0 && Note.Trim().Length == 0;
}

/// <summary>Một dòng bảng Xưng hô: | Người nói → người nghe | Xưng | Gọi | Ghi chú |</summary>
public partial class AddressRow : ObservableObject
{
    [ObservableProperty] private string _pair = "";
    [ObservableProperty] private string _self = "";
    [ObservableProperty] private string _call = "";
    [ObservableProperty] private string _note = "";
    public bool IsEmpty => (Pair + Self + Call + Note).Trim().Length == 0;
}

/// <summary>Một dòng mục Từ cấm: - sai → đúng</summary>
public partial class BannedRow : ObservableObject
{
    [ObservableProperty] private string _bad = "";
    [ObservableProperty] private string _good = "";
    public bool IsEmpty => (Bad + Good).Trim().Length == 0;
}

/// <summary>Đọc / ghi sổ tay Markdown theo từng phần để sửa bằng bảng, KHÔNG làm đổi phần không sửa:
/// chỉ các dòng bảng (Thuật ngữ, Xưng hô) và gạch đầu dòng (Từ cấm) được viết lại; mọi chữ khác giữ nguyên.
///
/// Văn bản chia thành các phần theo tiêu đề "# " / "## ". Ba phần có bảng (tiêu đề cấp 2 bắt đầu bằng
/// "Thuật ngữ", "Xưng hô", "Từ cấm") sửa bằng bảng; phần còn lại (mở đầu + các mục khác) gộp thành
/// "Văn phong & quy tắc" để sửa như văn bản. Khi ghép lại, mỗi phần có bảng đứng sau đúng mục văn bản
/// đứng trước nó lúc đọc.</summary>
public class GlossaryDoc
{
    enum Kind { Text, Terms, Address, Banned }

    class Section
    {
        public Kind Kind;
        public List<string> Lines = [];
        /// <summary>Phần có bảng: đứng sau mục văn bản thứ mấy (0 = phần mở đầu).</summary>
        public int After;
    }

    static readonly Regex Heading = new(@"^#{1,2}\s");
    static readonly Regex Bullet = new(@"^\s*[-*]\s*(.+?)\s*(?:(?:→|->|=>)\s*(.+?))?\s*$");

    readonly List<Section> _sections = [];

    public List<TermRow> Terms { get; } = [];
    public List<AddressRow> Address { get; } = [];
    public List<BannedRow> Banned { get; } = [];
    public string Rules { get; private set; } = "";
    public bool HasTerms => _sections.Any(s => s.Kind == Kind.Terms);
    public bool HasAddress => _sections.Any(s => s.Kind == Kind.Address);
    public bool HasBanned => _sections.Any(s => s.Kind == Kind.Banned);

    static Kind KindOf(string heading)
    {
        if (!heading.StartsWith("## ")) return Kind.Text;
        var t = heading.TrimStart('#').Trim().ToLowerInvariant();
        if (t.StartsWith("thuật ngữ")) return Kind.Terms;
        if (t.StartsWith("xưng hô")) return Kind.Address;
        if (t.StartsWith("từ cấm")) return Kind.Banned;
        return Kind.Text;
    }

    static List<Section> Split(IEnumerable<string> lines, bool structured)
    {
        var list = new List<Section> { new() { Kind = Kind.Text } };
        var texts = 0;
        foreach (var line in lines)
        {
            if (Heading.IsMatch(line))
            {
                var k = structured ? KindOf(line) : Kind.Text;
                if (k != Kind.Text && list.Any(s => s.Kind == k)) k = Kind.Text; // chỉ lấy mục đầu tiên
                if (k == Kind.Text) texts++;
                list.Add(new Section { Kind = k, After = texts });
            }
            list[^1].Lines.Add(line);
        }
        return list;
    }

    public static GlossaryDoc Parse(string text)
    {
        var doc = new GlossaryDoc();
        doc._sections.AddRange(Split(text.Replace("\r\n", "\n").Split('\n'), structured: true));
        foreach (var s in doc._sections)
        {
            switch (s.Kind)
            {
                case Kind.Terms:
                    foreach (var c in TableRows(s.Lines, out _, out _))
                        doc.Terms.Add(new TermRow { En = Cell(c, 0), Vi = Cell(c, 1), Note = Rest(c, 2) });
                    break;
                case Kind.Address:
                    foreach (var c in TableRows(s.Lines, out _, out _))
                        doc.Address.Add(new AddressRow { Pair = Cell(c, 0), Self = Cell(c, 1), Call = Cell(c, 2), Note = Rest(c, 3) });
                    break;
                case Kind.Banned:
                    foreach (var i in BulletLines(s.Lines))
                    {
                        var m = Bullet.Match(s.Lines[i]);
                        doc.Banned.Add(new BannedRow { Bad = m.Groups[1].Value, Good = m.Groups[2].Value });
                    }
                    break;
            }
        }
        doc.Rules = string.Join("\n", doc._sections.Where(s => s.Kind == Kind.Text).SelectMany(s => s.Lines));
        return doc;
    }

    static string Cell(List<string> c, int i) => i < c.Count ? c[i] : "";
    static string Rest(List<string> c, int i) => i < c.Count ? string.Join(" | ", c.Skip(i)) : "";

    /// <summary>Vùng của mục được tool đọc: từ sau tiêu đề tới tiêu đề kế tiếp (kể cả "###").</summary>
    static int ActiveEnd(List<string> lines)
    {
        for (var i = 1; i < lines.Count; i++)
            if (lines[i].StartsWith('#')) return i;
        return lines.Count;
    }

    static List<string> SplitCells(string line) =>
        line.Trim().Trim('|').Split('|').Select(c => c.Trim()).ToList();

    static bool IsSeparator(List<string> cells) => cells.All(c => c.All(ch => ch is '-' or ':' or ' '));

    /// <summary>Các dòng dữ liệu của bảng đầu tiên trong mục; start/end = khoảng dòng của cả bảng (-1 nếu chưa có).</summary>
    static List<List<string>> TableRows(List<string> lines, out int start, out int end)
    {
        start = end = -1;
        var stop = ActiveEnd(lines);
        for (var i = 1; i < stop; i++)
        {
            if (!lines[i].TrimStart().StartsWith('|')) continue;
            start = i;
            end = i;
            while (end < stop && lines[end].TrimStart().StartsWith('|')) end++;
            break;
        }
        var rows = new List<List<string>>();
        if (start < 0) return rows;
        for (var i = start + 1; i < end; i++)
        {
            var c = SplitCells(lines[i]);
            if (i == start + 1 && IsSeparator(c)) continue;
            rows.Add(c);
        }
        return rows;
    }

    static List<int> BulletLines(List<string> lines)
    {
        var stop = ActiveEnd(lines);
        var list = new List<int>();
        for (var i = 1; i < stop; i++)
            if (Bullet.IsMatch(lines[i])) list.Add(i);
        return list;
    }

    static string Clean(string s) => s.Replace("\r", " ").Replace("\n", " ").Replace("|", "/").Trim();

    /// <summary>"| a | b |"; ô trống ghi "| |" như cách viết tay thường gặp (không thành hai dấu cách).</summary>
    static string Row(IEnumerable<string> cells) =>
        "|" + string.Concat(cells.Select(c => Clean(c) is { Length: > 0 } t ? $" {t} |" : " |"));

    /// <summary>Thay bảng trong mục bằng các dòng mới (giữ dòng tiêu đề bảng nếu đã có).</summary>
    static void ReplaceTable(List<string> lines, string[] defaultHeader, int columns, List<string[]> rows)
    {
        TableRows(lines, out var start, out var end);
        var header = new List<string>();
        if (start >= 0)
        {
            var h = SplitCells(lines[start]);
            while (h.Count < columns) h.Add(defaultHeader[Math.Min(h.Count, defaultHeader.Length - 1)]);
            header.Add(h.Count == SplitCells(lines[start]).Count ? lines[start] : Row(h));
            var sep = start + 1 < end ? SplitCells(lines[start + 1]) : null;
            header.Add(sep != null && IsSeparator(sep) && sep.Count == h.Count ? lines[start + 1]
                       : "|" + string.Concat(Enumerable.Repeat("---|", h.Count)));
            columns = h.Count;
        }
        else
        {
            header.Add(Row(defaultHeader.Take(columns)));
            header.Add("|" + string.Concat(Enumerable.Repeat("---|", columns)));
        }
        var body = rows.Select(r => Row(Enumerable.Range(0, columns).Select(i => i < r.Length ? r[i] : ""))).ToList();
        if (start >= 0)
        {
            lines.RemoveRange(start, end - start);
            lines.InsertRange(start, [.. header, .. body]);
        }
        else
        {
            var at = ActiveEnd(lines);
            while (at > 1 && lines[at - 1].Trim().Length == 0) at--;
            lines.InsertRange(at, ["", .. header, .. body, ""]);
        }
    }

    static void ReplaceBullets(List<string> lines, List<BannedRow> rows)
    {
        var idx = BulletLines(lines);
        var items = rows.Where(r => !r.IsEmpty).Select(r =>
            "- " + Clean(r.Bad) + (r.Good.Trim().Length > 0 ? " → " + Clean(r.Good) : "")).ToList();
        if (idx.Count == 0 && items.Count == 0) return;
        int at;
        if (idx.Count > 0)
        {
            at = idx[0];
            for (var i = idx.Count - 1; i >= 0; i--) lines.RemoveAt(idx[i]);
        }
        else
        {
            at = ActiveEnd(lines);
            while (at > 1 && lines[at - 1].Trim().Length == 0) at--;
            items.Insert(0, "");
        }
        lines.InsertRange(at, items);
    }

    static Section NewSection(Kind k, string heading, int after) => new() { Kind = k, After = after, Lines = [heading, ""] };

    /// <summary>Ghép lại văn bản từ các bảng + phần văn bản. Mục có bảng chưa có mà bảng có dữ liệu → thêm mục mới.</summary>
    public string Render(IList<TermRow> terms, IList<AddressRow> address, IList<BannedRow> banned, string rules)
    {
        var structured = _sections.Where(s => s.Kind != Kind.Text)
                                  .Select(s => new Section { Kind = s.Kind, After = s.After, Lines = [.. s.Lines] }).ToList();
        var texts = Split(rules.Replace("\r\n", "\n").Split('\n'), structured: false);
        var last = texts.Count - 1;
        Section Get(Kind k, string heading)
        {
            var s = structured.FirstOrDefault(x => x.Kind == k);
            if (s == null) structured.Add(s = NewSection(k, heading, int.MaxValue));
            return s;
        }
        if (terms.Any(r => !r.IsEmpty) || HasTerms)
        {
            var rows = terms.Where(r => !r.IsEmpty).ToList();
            var withNote = rows.Any(r => r.Note.Trim().Length > 0);
            ReplaceTable(Get(Kind.Terms, "## Thuật ngữ").Lines, ["Tiếng Anh", "Tiếng Việt", "Ghi chú"], withNote ? 3 : 2,
                         rows.Select(r => new[] { r.En, r.Vi, r.Note }).ToList());
        }
        if (address.Any(r => !r.IsEmpty) || HasAddress)
            ReplaceTable(Get(Kind.Address, "## Xưng hô").Lines, ["Người nói → người nghe", "Tự xưng", "Gọi người nghe", "Ghi chú"], 4,
                         address.Where(r => !r.IsEmpty).Select(r => new[] { r.Pair, r.Self, r.Call, r.Note }).ToList());
        if (banned.Any(r => !r.IsEmpty) || HasBanned)
            ReplaceBullets(Get(Kind.Banned, "## Từ cấm").Lines, [.. banned]);

        var output = new List<string>();
        // Mục mới thêm (After = MaxValue) cần dòng trống ngăn cách với mục trước
        void Emit(Section s)
        {
            if (s.After == int.MaxValue && output.Count > 0 && output[^1].Length > 0) output.Add("");
            output.AddRange(s.Lines);
        }
        for (var i = 0; i < texts.Count; i++)
        {
            output.AddRange(texts[i].Lines);
            foreach (var s in structured.Where(s => s.After == i || (i == last && s.After > last))) Emit(s);
        }
        return string.Join("\n", output);
    }
}
