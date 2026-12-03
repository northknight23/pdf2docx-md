using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PdfToWord.Services;

/// <summary>Lỗi có khoá i18n (cùng kiểu với ConvertError bên Python).</summary>
public class BackendException(string key, JsonObject? parameters = null) : Exception(key)
{
    public string Key { get; } = key;
    public JsonObject Params { get; } = parameters ?? [];
}

/// <summary>Gọi phần xử lý Python (backend.py) — mọi việc nặng vẫn do Python làm.</summary>
public static class Backend
{
    /// <summary>Thư mục chứa backend.py (cũng là thư mục của app.pyw, settings.json, so-tay-dich.md).</summary>
    public static string AppDir { get; } = FindAppDir();

    static string FindAppDir()
    {
        // exe nằm ở wpf\PdfToWord\bin\Debug\net10.0-windows\ (khi build) hoặc ngay cạnh backend.py (khi đóng gói)
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var d = dir; d != null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "backend.py")))
                return d.FullName;
        return dir.FullName;
    }

    /// <summary>Lệnh Python trong Cài đặt; trống → py (Python launcher của Windows).</summary>
    public static string PythonCommand { get; set; } = "";

    static ProcessStartInfo StartInfo(IEnumerable<string> args)
    {
        var exe = string.IsNullOrWhiteSpace(PythonCommand) ? "py" : PythonCommand.Trim().Trim('"');
        var psi = new ProcessStartInfo(exe)
        {
            WorkingDirectory = AppDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        if (Path.GetFileNameWithoutExtension(exe).Equals("py", StringComparison.OrdinalIgnoreCase))
            psi.ArgumentList.Add("-3");
        psi.ArgumentList.Add("-X");
        psi.ArgumentList.Add("utf8");
        psi.ArgumentList.Add(Path.Combine(AppDir, "backend.py"));
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.Environment["PYTHONUTF8"] = "1";
        psi.Environment["PYTHONIOENCODING"] = "utf-8";
        return psi;
    }

    static Process Start(IEnumerable<string> args)
    {
        try
        {
            return Process.Start(StartInfo(args)) ?? throw new InvalidOperationException("Process.Start returned null");
        }
        catch (Exception e)
        {
            throw new BackendException("w_err_backend", new JsonObject { ["detail"] = e.Message });
        }
    }

    /// <summary>Chạy một lệnh ngắn (info, status, env…) và trả về dòng JSON kết quả.
    /// Kết quả có "error" → BackendException.</summary>
    public static async Task<JsonObject> CallAsync(params string[] args)
    {
        using var p = Start(args);
        p.StandardInput.Close();
        var errTask = p.StandardError.ReadToEndAsync();
        var outText = await p.StandardOutput.ReadToEndAsync();
        await p.WaitForExitAsync();
        var err = await errTask;
        var line = outText.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                          .LastOrDefault();
        if (line == null || JsonNode.Parse(line) is not JsonObject obj)
            throw new BackendException("w_err_backend", new JsonObject { ["detail"] = Tail(err) });
        if (obj["error"] is JsonNode e)
            throw new BackendException(e.GetValue<string>(), obj["params"] as JsonObject);
        return obj;
    }

    public static string Tail(string s, int n = 1500) =>
        s.Length <= n ? s.Trim() : "…" + s[^n..].Trim();

    /// <summary>Chạy một job (convert/export/import/translate). Mỗi tin nhắn JSON gọi onMessage
    /// (trên luồng nền). Trả về Process để Huỷ.</summary>
    public static JobHandle StartJob(JsonObject job, Action<JsonObject> onMessage)
    {
        var p = Start(["run"]);
        var handle = new JobHandle(p);
        p.StandardInput.Write(job.ToJsonString());
        p.StandardInput.Close();
        var stderr = new StringBuilder();
        p.ErrorDataReceived += (_, e) =>
        {
            if (e.Data == null) return;
            lock (stderr)
            {
                stderr.AppendLine(e.Data);
                if (stderr.Length > 20000) stderr.Remove(0, stderr.Length - 10000);
            }
        };
        p.BeginErrorReadLine();
        handle.Completion = Task.Run(async () =>
        {
            bool finished = false;
            string? line;
            while ((line = await p.StandardOutput.ReadLineAsync()) != null)
            {
                JsonObject? msg = null;
                try { msg = JsonNode.Parse(line) as JsonObject; } catch (JsonException) { }
                if (msg == null) continue;
                if (msg["type"]?.GetValue<string>() is "done" or "error") finished = true;
                onMessage(msg);
            }
            await p.WaitForExitAsync();
            if (!finished && !handle.Cancelled)
            {
                string tail;
                lock (stderr) tail = Tail(stderr.ToString());
                onMessage(new JsonObject
                {
                    ["type"] = "error", ["key"] = "err_worker_died",
                    ["params"] = new JsonObject { ["code"] = p.ExitCode, ["detail"] = tail },
                });
            }
        });
        return handle;
    }
}

public class JobHandle(Process process)
{
    public Process Process { get; } = process;
    public Task Completion { get; set; } = Task.CompletedTask;
    public bool Cancelled { get; private set; }
    public HashSet<int> WordPids { get; } = [];

    /// <summary>Dừng ngay: kill cả cây process (python + claude.exe con).
    /// Word mở qua COM không phải process con → kill riêng theo PID.</summary>
    public void Kill()
    {
        Cancelled = true;
        try { if (!Process.HasExited) Process.Kill(entireProcessTree: true); } catch { /* đã thoát */ }
    }
}
