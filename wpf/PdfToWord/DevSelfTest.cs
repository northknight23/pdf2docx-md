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
        try
        {
            await vm.Convert.LoadPdfAsync(pdf);
            await CancelTest(vm, dir, "pdf2docx", "docx", 1, 60, waitFor: "st_analyzing");
            await CancelTest(vm, dir, "reflow", "doc", 1, 40, waitFor: "word_pid");
            await TimeoutTest(pdf, dir);
            await RefreshRaceTest(vm);
        }
        catch (Exception e)
        {
            Say("EXCEPTION " + e);
        }
        File.WriteAllText(Path.Combine(dir, "selftest.log"), Log.ToString());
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
            if (!vm.IsBusy && !(run.IsCompleted && cancel.IsCompleted)) busyDropEarly = true;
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
            (Task)target.GetType().GetMethod("RefreshAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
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
    }
}
