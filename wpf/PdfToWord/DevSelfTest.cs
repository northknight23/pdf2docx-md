using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Windows;
using PdfToWord.Services;
using PdfToWord.ViewModels;

namespace PdfToWord;

/// <summary>Chỉ dùng khi phát triển: PDF2WORD_SELFTEST=thư mục ghi log, PDF2WORD_SELFTEST_PDF=PDF để thử.
/// Thử các tình huống đa luồng (Huỷ, timeout, làm mới chồng nhau) trên app thật rồi thoát.</summary>
static class DevSelfTest
{
    static readonly StringBuilder Log = new();

    static void Say(string s)
    {
        Log.AppendLine($"{DateTime.Now:HH:mm:ss.fff} {s}");
    }

    static void Check(bool ok, string what) => Say((ok ? "PASS " : "FAIL ") + what);

    static int AutomationWordCount() =>
        Process.GetProcessesByName("WINWORD").Length;

    public static async Task RunAsync(MainViewModel vm, string dir, string pdf)
    {
        Directory.CreateDirectory(dir);
        Dialogs.Sink = s => Say("dialog " + s.Replace('\n', ' '));
        try
        {
            await vm.Convert.LoadPdfAsync(pdf);
            await CancelTest(vm, dir, "pdf2docx", "docx", 1, 60, waitFor: "st_analyzing");
            await CancelTest(vm, dir, "reflow", "doc", 1, 40, waitFor: "word_pid");
            await TimeoutTest(pdf, dir);
            await RefreshRaceTest(vm);
            await BrokenBackendTest(vm, dir);
            LanguageComboTest(vm);
            ExportPlanTest(vm, dir);
            await GlossarySwitchTest(vm, dir);
            await GlossaryStatusTest(vm, dir);
            GlossaryDocTest();
            await DoubleLoadTest(vm, pdf);
            await PythonCommandTest(vm);
            await FindSourcePdfTest(vm, pdf);
            await NearbyImagesTest(vm, dir);
            NewSeriesDefaultTest();
        }
        catch (Exception e)
        {
            Say("EXCEPTION " + e);
        }
        File.WriteAllText(Path.Combine(dir, "selftest.log"), Log.ToString());
        if (Environment.GetEnvironmentVariable("PDF2WORD_SELFTEST_CLOSE") is { Length: > 0 })
        {
            await CloseWhileBusyTest(vm, dir);
            return; // app tự thoát sau khi dọn dẹp
        }
        Application.Current.Shutdown();
    }

    /// <summary>Chạy job rồi Huỷ giữa chừng; IsBusy phải giữ true tới khi dọn xong, không còn file tạm, không còn Word mồ côi.</summary>
    static async Task CancelTest(MainViewModel vm, string dir, string engine, string fmt, int from, int to, string waitFor)
    {
        Say($"--- cancel test: {engine} -> {fmt}, wait for {waitFor}");
        var wordBefore = AutomationWordCount();
        vm.Convert.Engine = engine;
        vm.Convert.Fmt = fmt;
        vm.Convert.RangeCustom = true;
        vm.Convert.From = from;
        vm.Convert.To = to;
        vm.Convert.OutDir = dir;
        var name = $"cancel-{engine}-{DateTime.Now:HHmmssfff}";
        vm.Convert.OutName = $"{name}.{fmt}";

        var seen = new TaskCompletionSource();
        void OnMsg(System.Text.Json.Nodes.JsonObject m)
        {
            if (m["type"]?.ToString() == waitFor || m["key"]?.ToString() == waitFor) seen.TrySetResult();
        }
        vm.JobMessage += OnMsg;
        var run = vm.Convert.ConvertCommand.ExecuteAsync(null);
        var first = await Task.WhenAny(seen.Task, Task.Delay(TimeSpan.FromSeconds(90)));
        vm.JobMessage -= OnMsg;
        Check(first == seen.Task, $"job reached '{waitFor}' before cancel");
        if (fmt == "doc") Say($"WINWORD processes during job: {AutomationWordCount()} (before: {wordBefore})");

        var cancel = vm.CancelCommand.ExecuteAsync(null);
        var sw = Stopwatch.StartNew();
        // Lấy mẫu IsBusy trong lúc dọn dẹp: phải luôn true cho tới khi cả hai task xong
        var busyDropEarly = false;
        while (!run.IsCompleted || !cancel.IsCompleted)
        {
            // IsBusy chỉ được hạ khi job (gồm cả phần dọn dẹp sau Huỷ) đã xong. Không so với `cancel`: hai lệnh
            // chờ cùng một việc dọn dẹp nên `cancel` có thể được báo xong muộn hơn một nhịp — không phải lỗi.
            if (!vm.IsBusy && !run.IsCompleted) busyDropEarly = true;
            await Task.Delay(20);
        }
        await Task.WhenAll(run, cancel);
        Say($"cancel finished in {sw.ElapsedMilliseconds} ms; status: {vm.StatusText}");
        Check(!busyDropEarly, "IsBusy stayed true until cleanup finished");
        Check(!vm.IsBusy, "IsBusy false after cancel");
        var leftovers = Directory.GetFiles(dir, name + "*");
        Check(leftovers.Length == 0, "no partial/output files left: " + string.Join(", ", leftovers.Select(Path.GetFileName)));
        Check(vm.StatusText == Loc.T("st_cancelled"), "status shows cancelled");
        if (fmt == "doc")
            Check(AutomationWordCount() <= wordBefore, $"no orphan WINWORD (now {AutomationWordCount()}, before {wordBefore})");
    }

    /// <summary>Lệnh ngắn quá thời gian phải báo lỗi w_err_timeout và kill Python.</summary>
    static async Task TimeoutTest(string pdf, string dir)
    {
        Say("--- timeout test");
        var pyBefore = Process.GetProcessesByName("python").Length;
        try
        {
            await Backend.CallAsync(["info", pdf, Path.Combine(dir, "t.png")], TimeSpan.FromMilliseconds(200), CancellationToken.None);
            Check(false, "timeout raised");
        }
        catch (BackendException e)
        {
            Check(e.Key == "w_err_timeout", $"timeout raised ({e.Key}): {Loc.T(e.Key, e.Params)}");
        }
        await Task.Delay(1000);
        var pyAfter = Process.GetProcessesByName("python").Length;
        Check(pyAfter <= pyBefore, $"python killed after timeout (before {pyBefore}, after {pyAfter})");

        using var cts = new CancellationTokenSource(200);
        try
        {
            await Backend.CallAsync(["info", pdf, Path.Combine(dir, "t.png")], null, cts.Token);
            Check(false, "cancellation raised");
        }
        catch (OperationCanceledException)
        {
            Check(true, "cancellation raised OperationCanceledException");
        }
    }

    /// <summary>Lỗi 1: "Lệnh Python" trỏ tới một chương trình không phải Python → job phải báo lỗi và
    /// IsBusy phải trở về false (trước đây kẹt ở "đang chạy").</summary>
    static async Task BrokenBackendTest(MainViewModel vm, string dir)
    {
        Say("--- broken backend test");
        var saved = Backend.PythonCommand;
        foreach (var exe in new[] { "whoami.exe", "hostname.exe" })
        {
            Backend.PythonCommand = exe;
            vm.Convert.Engine = "reflow";
            vm.Convert.Fmt = "docx";
            vm.Convert.OutDir = dir;
            vm.Convert.OutName = $"broken-{DateTime.Now:HHmmssfff}.docx";
            var run = vm.Convert.ConvertCommand.ExecuteAsync(null);
            var done = await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(60))) == run;
            Check(done, $"{exe}: job finished (no hang)");
            Check(!vm.IsBusy, $"{exe}: IsBusy false afterwards");
            Say($"{exe}: status = {vm.StatusText}");
        }
        Backend.PythonCommand = saved;
    }

    /// <summary>Đóng cửa sổ khi đang chạy job: cửa sổ phải ẩn ngay, app tự thoát sau khi dọn dẹp.</summary>
    static async Task CloseWhileBusyTest(MainViewModel vm, string dir)
    {
        var log = Path.Combine(dir, "selftest.log");
        void Append(string s) => File.AppendAllText(log, $"{DateTime.Now:HH:mm:ss.fff} {s}" + Environment.NewLine);
        Append("--- close while busy test");
        vm.Convert.Engine = "reflow";
        vm.Convert.Fmt = "doc";
        vm.Convert.RangeCustom = true;
        vm.Convert.From = 1;
        vm.Convert.To = 40;
        vm.Convert.OutDir = dir;
        vm.Convert.OutName = $"close-{DateTime.Now:HHmmssfff}.doc";
        var started = new TaskCompletionSource();
        vm.JobMessage += m => { if (m["type"]?.ToString() == "word_pid") started.TrySetResult(); };
        _ = vm.Convert.ConvertCommand.ExecuteAsync(null);
        await Task.WhenAny(started.Task, Task.Delay(60000));
        var w = Application.Current.MainWindow;
        var sw = Stopwatch.StartNew();
        w.Close();
        await Task.Delay(100);
        Append((w.IsVisible ? "FAIL" : "PASS") + $" window hidden {sw.ElapsedMilliseconds} ms after Close (busy={vm.IsBusy})");
        Application.Current.Exit += (_, _) => Append($"app exited {sw.ElapsedMilliseconds} ms after Close; WINWORD now {AutomationWordCount()}");
    }

    /// <summary>Thêm bộ truyện cho thư mục đã có tập dịch → mặc định lấy sổ tay đầy đủ nhất của các tập;
    /// chọn sổ tay mẫu trống thì có cảnh báo. (Chỉ đọc thư mục, không tạo bộ.)</summary>
    static void NewSeriesDefaultTest()
    {
        Say("--- new series default glossary test");
        var root = @"E:\mushoku bản dịch";
        if (!Directory.Exists(root)) { Say("SKIP no data folder"); return; }
        var ns = new NewSeriesViewModel([]) { Dir = root };
        Check(ns.GlossarySource.EndsWith("_so-tay-dich.md") && ns.Warning.Length == 0,
              $"default = richest volume glossary ({ns.GlossarySource}, {File.ReadAllLines(ns.GlossarySource).Length} lines)");
        ns.GlossarySource = "";
        Check(ns.Warning.Length > 0, "choosing the empty template warns: " + ns.Warning);
    }

    /// <summary>Ảnh nằm cạnh thư mục tập → trang Ảnh phát hiện; "Thêm các ảnh này" chép vào anh-thay-the và gợi ý số ảnh.</summary>
    static async Task NearbyImagesTest(MainViewModel vm, string dir)
    {
        Say("--- nearby images test");
        var vol = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(dir))!, "v3test", "xa tuc vol 3",
                               "Mushoku Tensei Redundant Reincarnation Vol. 3 - ban dich");
        if (!Directory.Exists(vol)) { Say("SKIP v3test missing"); return; }
        // Bài thử chạy lại được nhiều lần: xoá ảnh đã chép vào anh-thay-the ở lần chạy trước
        var repl = Path.Combine(vol, "anh-thay-the");
        if (Directory.Exists(repl)) foreach (var f in Directory.GetFiles(repl)) File.Delete(f);
        var saved = vm.ExportFolder;
        vm.ExportFolder = vol;
        await vm.Images.RefreshCommand.ExecuteAsync(null);
        Check(vm.Images.NearbyImages.Count == 7, $"7 nearby images detected ({vm.Images.NearbyImages.Count})");
        await vm.Images.AddNearbyCommand.ExecuteAsync(null);
        var withSuggestion = vm.Images.Unassigned.Count(u => u.HasSuggestion);
        Check(vm.Images.Unassigned.Count == 7 && !vm.Images.HasNearby,
              $"copied into anh-thay-the: {vm.Images.Unassigned.Count} unassigned, {withSuggestion} with suggestion, nearby left {vm.Images.NearbyImages.Count}");
        Say("suggestions: " + string.Join(", ", vm.Images.Unassigned.Select(u => $"{u.Name}→{u.SuggestNo}({u.Score:0.00})")));
        Check(File.Exists(Path.Combine(Path.GetDirectoryName(vol)!, "GttxWrAXUAAe1k6.jpg")), "original images stay in place");
        vm.ExportFolder = saved;
    }

    /// <summary>Mở một tập trên trang Dịch → tool tự tìm và nạp PDF gốc của tập (tên lệch một dấu "_" vẫn khớp).</summary>
    static async Task FindSourcePdfTest(MainViewModel vm, string backPdf)
    {
        Say("--- find source pdf test");
        var vol3 = @"E:\mushoku bản dịch\xa tuc vol 3\Mushoku Tensei Redundant Reincarnation Vol. 3 - ban dich";
        if (!Directory.Exists(vol3)) { Say("SKIP vol 3 missing"); return; }
        var saved = vm.ExportFolder;
        vm.ExportFolder = vol3;
        await vm.Translate.FindSourcePdfAsync();
        Check(vm.Pdf?.Path.EndsWith("Redundant Reincarnation Vol. 3.pdf") == true, "source PDF found and loaded: " + vm.Pdf?.Path);
        vm.ExportFolder = saved;
        await vm.Convert.LoadPdfAsync(backPdf);
    }

    /// <summary>Đổi "Lệnh Python" thì môi trường được kiểm tra lại ngay (không cần bấm Làm mới).</summary>
    static async Task PythonCommandTest(MainViewModel vm)
    {
        Say("--- python command test");
        var saved = vm.Settings.PythonCommand;
        vm.Settings.PythonCommand = "khong-co-python.exe";
        await vm.Settings.ReloadBackendAsync();
        Check(vm.Settings.Env == null && vm.Settings.EnvProblem, $"bad command → env shows problem ({vm.Settings.EnvPython})");
        vm.Settings.PythonCommand = saved;
        await vm.Settings.ReloadBackendAsync();
        Check(vm.Settings.Env != null && !vm.Settings.EnvProblem && Loc.T("nav_convert") != "nav_convert",
              $"restored command → env ok ({vm.Settings.EnvPython})");
    }

    /// <summary>Nạp hai PDF gần như cùng lúc: chỉ lần nạp sau cùng được dùng.</summary>
    static async Task DoubleLoadTest(MainViewModel vm, string first)
    {
        Say("--- double load test");
        var second = Path.Combine(Path.GetDirectoryName(first)!, "vol 18 - dịch.pdf");
        if (!File.Exists(second)) { Say("SKIP second pdf missing"); return; }
        var a = vm.Convert.LoadPdfAsync(first);
        var b = vm.Convert.LoadPdfAsync(second);
        await Task.WhenAll(a, b);
        Check(vm.Pdf?.Path == Path.GetFullPath(second) && vm.Pdf.Pages == 95, $"last load wins ({vm.Pdf?.Path}, {vm.Pdf?.Pages} pages)");
        Check(vm.Pdf != null && File.Exists(vm.Pdf.Png) && vm.Convert.Preview != null, "preview image of the last PDF");
        await vm.Convert.LoadPdfAsync(first); // trả lại PDF ban đầu cho các bài sau
    }

    /// <summary>Đổi sổ tay khi chưa lưu: Huỷ = ở lại (giữ chữ đang sửa), Không = bỏ, Có = lưu rồi đổi.</summary>
    static async Task GlossarySwitchTest(MainViewModel vm, string dir)
    {
        Say("--- glossary switch test");
        var vol = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(dir))!, "remap", "v18 - ban dich");
        var file = Path.Combine(vol, "_so-tay-dich.md");
        if (!File.Exists(file) || SeriesInfo.Find(vol) != null) { Say("SKIP test volume missing"); return; }
        var original = File.ReadAllText(file);
        var savedFolder = vm.ExportFolder;
        vm.ExportFolder = vol;
        vm.GoTo(vm.Glossary);
        vm.Glossary.Mode = "folder";
        await Task.Delay(200);
        var g = vm.Glossary;

        g.Text = original + "\nTHỬ-HUỶ";
        Dialogs.SinkSaveAnswer = null;            // Huỷ
        g.Mode = "tool";
        await Task.Delay(300);
        Check(g.Mode == "folder" && g.Text.EndsWith("THỬ-HUỶ") && g.IsDirty, $"cancel keeps editing (mode={g.Mode})");

        Dialogs.SinkSaveAnswer = false;           // Không = bỏ
        g.Mode = "tool";
        await Task.Delay(300);
        Check(g.Mode == "tool" && !g.IsDirty && !g.Text.Contains("THỬ-HUỶ") && File.ReadAllText(file) == original,
              "No discards and switches; file unchanged");

        g.Mode = "folder";
        await Task.Delay(200);
        g.Text = g.Text + "\nTHỬ-LƯU";
        Dialogs.SinkSaveAnswer = true;            // Có = lưu
        g.Mode = "tool";
        await Task.Delay(300);
        Check(g.Mode == "tool" && File.ReadAllText(file).Contains("THỬ-LƯU"), "Yes saves then switches");

        File.WriteAllText(file, original);        // trả lại như cũ
        Dialogs.SinkSaveAnswer = true;
        vm.ExportFolder = savedFolder;
    }

    /// <summary>Trang Sổ tay: banner trạng thái, "Dùng sổ tay của tập này cho cả bộ", lưu kèm lịch sử + chép cho các tập.
    /// Làm trên một bộ truyện tạm (tạo rồi xoá), không đụng dữ liệu thật.</summary>
    static async Task GlossaryStatusTest(MainViewModel vm, string dir)
    {
        Say("--- glossary status test");
        var root = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(dir))!, "gl-status-test");
        if (Directory.Exists(root)) Directory.Delete(root, true);
        var volA = Path.Combine(root, "vol a");
        var volB = Path.Combine(root, "vol b");
        foreach (var v in new[] { volA, volB })
        {
            Directory.CreateDirectory(Path.Combine(v, "_du-lieu"));
            File.WriteAllText(Path.Combine(v, "_du-lieu", "book.json"), "{\"source\": \"x.pdf\", \"chapters\": []}");
        }
        var own = "# Sổ tay riêng\n\n## Thuật ngữ\n\n| EN | VI |\n|---|---|\n"
                  + string.Concat(Enumerable.Range(0, 400).Select(i => $"| Term{i} | Từ{i} |\n"));
        File.WriteAllText(Path.Combine(volA, "_so-tay-dich.md"), own);
        await Backend.CallAsync("series-create", root, "Bộ thử sổ tay");
        var savedFolder = vm.ExportFolder;
        var savedSeries = vm.CurrentSeries;
        try
        {
            vm.ExportFolder = volA;
            var g = vm.Glossary;
            vm.GoTo(g);
            await g.RefreshStatusAsync();
            Check(g.CanAdopt && g.StatusWarn && g.StatusText.Contains("Bộ thử sổ tay"), "own-richer volume → warning + adopt button: " + g.StatusText);
            Check(g.EditingLabel.Contains("Bộ thử sổ tay"), "editing the series glossary by default: " + g.EditingLabel);

            await g.AdoptCommand.ExecuteAsync(null);
            var gl = Path.Combine(root, SeriesInfo.GlossaryFile);
            Check(File.ReadAllText(gl).Contains("Term399") && g.Text.Contains("Term399"), "adopt: series glossary = volume glossary, editor reloaded");
            Check(!g.CanAdopt && !g.StatusWarn, "after adopt: no warning (" + g.StatusDetail + ")");
            Check(File.ReadAllText(Path.Combine(volB, "_so-tay-dich.md")).Contains("Term399"), "adopt copied to the other volume");
            var hist = Path.Combine(root, "_so-tay-lich-su", "_so-tay-bo-truyen");
            Check(Directory.Exists(hist) && Directory.GetFiles(hist).Length == 1, "old series glossary kept in history");

            g.Text = g.Text + "| Mới | Từ mới |\n";
            g.SaveCommand.Execute(null);
            Check(!g.IsDirty && File.ReadAllText(Path.Combine(volB, "_so-tay-dich.md")).Contains("Từ mới"), "save syncs volumes: " + g.Message);
            Check(Directory.GetFiles(hist).Length == 2, "save adds a history entry");

            // Bảng: thêm thuật ngữ + từ cấm (có ghi chú trong ngoặc → cảnh báo khi lưu)
            g.SelectedTab = 0;
            g.Terms.Add(new TermRow { En = "Zzz Term", Vi = "Từ Zzz" });
            g.Banned.Add(new BannedRow { Bad = "Thần Kiếm (sai)", Good = "Kiếm Thần" });
            await Task.Delay(400);
            Check(g.IsDirty && g.Text.Contains("| Zzz Term | Từ Zzz |") && g.Text.Contains("## Từ cấm")
                  && g.Text.Contains("- Thần Kiếm (sai) → Kiếm Thần"), "grid edits render into the markdown");
            var prevSink = Dialogs.Sink;
            string? asked = null;
            Dialogs.Sink = m => { asked ??= m; prevSink?.Invoke(m); };
            g.SaveCommand.Execute(null);
            Dialogs.Sink = prevSink;
            Check(asked != null && asked.Contains("ngoặc"), "save warns about the banned word note: " + asked?.Split('\n')[0]);
            Check(File.ReadAllText(gl).Contains("Zzz Term"), "saved after confirming");
            g.SelectedTab = 4;
            g.Text = g.Text.Replace("| Zzz Term | Từ Zzz |", "| Zzz Term | Từ Zzz Mới |");
            g.SelectedTab = 0;
            Check(g.Terms.Any(t => t.Vi == "Từ Zzz Mới"), "markdown edits re-read when switching back to a table tab");

            // Lịch sử: so sánh + khôi phục bản đầu tiên (sổ tay mẫu lúc tạo bộ)
            g.LoadCommand.Execute(null);
            var hv = new GlossaryHistoryViewModel(gl, g.Text);
            await hv.LoadAsync();
            Check(hv.Items.Count >= 3, $"history lists {hv.Items.Count} versions");
            hv.Selected = hv.Items[^1];
            for (var i = 0; i < 50 && hv.VersionText.Length == 0; i++) await Task.Delay(100);
            Check(hv.Diff.Any(l => l.Kind == '-' && l.Text.Contains("Term399")) && hv.Summary.Length > 0,
                  "diff vs current shows removed terms: " + hv.Summary);
            var oldest = hv.VersionText;
            g.Restore(oldest, hv.Selected.Label);
            Check(!g.IsDirty && File.ReadAllText(gl).Replace("\r\n", "\n") == oldest.Replace("\r\n", "\n"), "restore saves the old version: " + g.Message);
            var hv2 = new GlossaryHistoryViewModel(gl, g.Text);
            await hv2.LoadAsync();
            Check(hv2.Items.Count == hv.Items.Count + 1, "the replaced version went into history");
            var same = GlossaryHistoryViewModel.Compare("a\nb\nc\n", "a\nb\nc\n");
            var d = GlossaryHistoryViewModel.Compare("a\nb\nc\nd\ne\nf\ng\nh\n", "a\nb\nc\nX\ne\nf\ng\nh\n", 1);
            Check(same.All(l => l.Kind == '…') && d.Count(l => l.Kind == '-') == 1 && d.Count(l => l.Kind == '+') == 1
                  && d.Any(l => l.Kind == '…'), "diff: one change, context folded");

            // Biên tập: chuột phải thêm thuật ngữ / từ cấm → ghi vào sổ tay bộ, chép cho tập, trang Sổ tay nạp lại
            Views.InputWindow.SinkAnswer = "Thử Nghiệm";
            await vm.Editor.AddTermAsync("  Test Term. ");
            Views.InputWindow.SinkAnswer = "Đúng Rồi";
            await vm.Editor.AddBannedAsync("Sai Rồi");
            await vm.Editor.AddBannedAsync("Sai Rồi");
            Views.InputWindow.SinkAnswer = null;
            var volCopy = File.ReadAllText(Path.Combine(volB, "_so-tay-dich.md"));
            Check(File.ReadAllText(gl).Contains("| Test Term | Thử Nghiệm |") && volCopy.Contains("- Sai Rồi → Đúng Rồi"),
                  "editor quick-add writes the series glossary and syncs volumes: " + vm.StatusText);
            Check(File.ReadAllText(gl).Split("Sai Rồi").Length == 2, "same banned word not added twice");
            Check(g.Terms.Any(t => t.En == "Test Term") && g.Banned.Any(b => b.Bad == "Sai Rồi"), "glossary page reloaded with the new rows");
        }
        finally
        {
            vm.ExportFolder = savedFolder;
            vm.CurrentSeries = savedSeries;
            Directory.Delete(root, true);
        }
    }

    /// <summary>Sổ tay đọc thành bảng rồi ghép lại: không đổi nội dung (chỉ có thể đổi khoảng trắng trong dòng bảng).</summary>
    static void GlossaryDocTest()
    {
        Say("--- glossary doc round-trip test");
        var files = new[]
        {
            Path.Combine(Backend.AppDir, "so-tay-dich.md"), Path.Combine(Backend.AppDir, "so-tay-mau.md"),
            @"E:\mushoku bản dịch\xa tuc vol 2\Mushoku Tensei_ Redundant Reincarnation Vol. 2 - ban dich\_so-tay-dich.md",
        };
        static string Norm(string t) => string.Join("\n", t.Replace("\r\n", "\n").Split('\n')
            .Select(l => l.TrimStart().StartsWith('|') ? string.Join("|", l.Trim().Split('|').Select(c => c.Trim())) : l));
        foreach (var f in files.Where(File.Exists))
        {
            var text = File.ReadAllText(f);
            var doc = GlossaryDoc.Parse(text);
            var back = doc.Render(doc.Terms, doc.Address, doc.Banned, doc.Rules);
            var a = Norm(text).Split('\n');
            var b = Norm(back).Split('\n');
            var diff = Enumerable.Range(0, Math.Min(a.Length, b.Length)).FirstOrDefault(i => a[i] != b[i], -1);
            Check(a.Length == b.Length && diff < 0,
                  $"round-trip {Path.GetFileName(f)}: {doc.Terms.Count} terms, {doc.Address.Count} address, {doc.Banned.Count} banned"
                  + (diff >= 0 ? $" — line {diff + 1}: '{a[diff]}' vs '{b[diff]}'" : a.Length != b.Length ? $" — {a.Length} vs {b.Length} lines" : ""));
        }
        var d = GlossaryDoc.Parse("# Sổ tay\n\nMở đầu.\n\n## Văn phong\n\n- viết gọn\n");
        d.Terms.Add(new TermRow { En = "Man-God", Vi = "Nhân Thần", Note = "kẻ thù" });
        d.Banned.Add(new BannedRow { Bad = "Thần Người", Good = "Nhân Thần" });
        var r = d.Render(d.Terms, d.Address, d.Banned, d.Rules + "Thêm dòng.\n");
        var d2 = GlossaryDoc.Parse(r);
        Check(d2.Terms.Count == 1 && d2.Terms[0].Note == "kẻ thù" && d2.Banned.Count == 1 && d2.Banned[0].Good == "Nhân Thần"
              && d2.Rules.Contains("Thêm dòng.") && d2.Rules.Contains("- viết gọn") && d2.Address.Count == 0,
              "new sections created, rules text kept:\n" + r);
    }

    /// <summary>Xuất nhầm bộ: PDF nằm trong bộ A trong khi đang dùng bộ B → vẫn xuất vào A (không kéo sang B);
    /// PDF không thuộc bộ nào → hỏi có đưa vào bộ đang dùng không.</summary>
    static void ExportPlanTest(MainViewModel vm, string dir)
    {
        Say("--- export plan test");
        var root = Path.GetDirectoryName(Path.GetFullPath(dir))!;
        var seriesA = Path.Combine(root, "lib", "mushoku");     // bộ chứa PDF
        var seriesB = Path.Combine(root, "full", "series");      // bộ đang dùng
        if (!SeriesInfo.IsSeries(seriesA) || !SeriesInfo.IsSeries(seriesB) || vm.Pdf == null)
        {
            Say("SKIP test series not found");
            return;
        }
        var savedSeries = vm.CurrentSeries;
        var savedOut = vm.Convert.OutDir;
        vm.CurrentSeries = seriesB;
        vm.Convert.OutDir = Path.Combine(seriesA, "xa tuc vol 2");
        vm.Translate.OnSeriesChanged();
        var t1 = vm.Translate.PdfText;
        Check(t1.Contains(Path.Combine(seriesA, "xa tuc vol 2")) && !t1.Contains(seriesB),
              "PDF in series A while using B → exports into A: " + t1);
        vm.Convert.OutDir = Path.Combine(root, "plain");
        Directory.CreateDirectory(vm.Convert.OutDir);
        vm.Translate.OnSeriesChanged();
        var t2 = vm.Translate.PdfText;
        Check(t2.Contains(SeriesInfo.Name(seriesB)), "PDF outside any series → will ask about current series: " + t2);
        // Đang mở đúng tập của PDF (tên thư mục khác, nằm ở nơi khác) → xuất vào chính tập đang mở
        var vol14 = Path.Combine(root, "full", "series", "vol14", "vol 14 - ban dich");
        if (Directory.Exists(vol14) && vm.Pdf.Path.EndsWith("vol 14-dich.pdf"))
        {
            var savedFolder = vm.ExportFolder;
            vm.ExportFolder = vol14;
            vm.Translate.OnSeriesChanged();
            Check(vm.Translate.PdfText.Contains(vol14), "open volume of this PDF → exports into it: " + vm.Translate.PdfText);
            vm.ExportFolder = savedFolder;
        }
        vm.CurrentSeries = savedSeries;
        vm.Convert.OutDir = savedOut;
    }

    /// <summary>Lỗi 2: đổi ngôn ngữ thì ô Ngôn ngữ không được trống.</summary>
    static void LanguageComboTest(MainViewModel vm)
    {
        Say("--- language combo test");
        var before = vm.Settings.Lang;
        vm.Settings.Lang = "en";
        Check(vm.Settings.Lang == "en" && Loc.Instance.Lang == "en", $"switched to en (Lang={vm.Settings.Lang}, Loc={Loc.Instance.Lang})");
        Check(vm.Settings.Languages.Any(l => l.Value == vm.Settings.Lang), "selected language is in the list");
        vm.Settings.Lang = before;
        Check(vm.Settings.Lang == before && Loc.Instance.Lang == before, $"switched back to {before}");
    }

    /// <summary>Gọi làm mới nhiều lần chồng nhau: chỉ kết quả cuối được dùng, ảnh không bị nhân đôi.</summary>
    static async Task RefreshRaceTest(MainViewModel vm)
    {
        Say("--- refresh race test");
        if (!vm.Translate.HasFolder)
        {
            Say("SKIP no translation folder");
            return;
        }
        Task Call(object target) =>
            (Task)target.GetType().GetMethod("RefreshAsync", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!
                .Invoke(target, null)!;

        var tasks = Enumerable.Range(0, 5).Select(_ => Call(vm.Images)).ToList();
        await Task.WhenAll(tasks);
        var r = await Backend.CallAsync("images", vm.ExportFolder);
        var expected = r["images"]!.AsArray().Count;
        Check(vm.Images.Cards.Count == expected, $"images not duplicated ({vm.Images.Cards.Count} cards, expected {expected})");
        Check(vm.Images.Cards.Select(c => c.No).Distinct().Count() == vm.Images.Cards.Count, "image numbers unique");

        tasks = Enumerable.Range(0, 5).Select(_ => Call(vm.Translate)).ToList();
        await Task.WhenAll(tasks);
        var s = await Backend.CallAsync("status", vm.ExportFolder);
        var chapters = s["chapters"]!.AsArray().Count;
        Check(vm.Translate.Chapters.Count == chapters, $"chapter rows correct ({vm.Translate.Chapters.Count}, expected {chapters})");
        Check(!vm.Translate.Loading && !vm.Images.Loading, "loading indicators cleared");

        // Đang làm mới thì thư mục biến mất (đổi sang thư mục không tồn tại) → cờ "đang tải" không được kẹt
        var saved = vm.ExportFolder;
        var pending = new[] { Call(vm.Translate), Call(vm.Terms), Call(vm.Images) };
        vm.ExportFolder = Path.Combine(Path.GetTempPath(), "khong-ton-tai-" + Guid.NewGuid().ToString("N"));
        var after = new[] { Call(vm.Translate), Call(vm.Terms), Call(vm.Images) };
        await Task.WhenAll(pending.Concat(after));
        Check(!vm.Translate.Loading && !vm.Terms.Loading && !vm.Images.Loading,
              "loading cleared when folder disappears mid-refresh");
        vm.ExportFolder = saved;
    }
}
