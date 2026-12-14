using System.Diagnostics;
using System.Text;
using static Sweetch.Core.Loc;

namespace Sweetch.Core.Backends;

/// <summary>Excel's desktop exporter, isolated from Sweetch and the user's open workbooks.</summary>
public static class ExcelBackend
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public static bool CanConvert(string input, string target) =>
        OperatingSystem.IsWindows() && Formats.Spreadsheets.Contains(input)
        && target is "pdf" or "ods" or "xlsx" or "csv" or "tsv";

    public static async Task<IReadOnlyList<string>> ConvertAsync(FileItem item, string target, OperationContext ctx)
    {
        if (!CanConvert(item.Format, target))
            throw new ConversionException(T("This conversion is not supported by Excel.", "Это преобразование через Excel не поддерживается."));
        ctx.Tools.Require(ExternalTool.Excel);
        ctx.CancellationToken.ThrowIfCancellationRequested();
        await Gate.WaitAsync(ctx.CancellationToken).ConfigureAwait(false);
        string? scratch = null;
        try
        {
            scratch = OutputPaths.TempDirectory();
            var input = item.Path;
            if (item.Format is "csv" or "tsv")
            {
                // Our parser handles UTF-8 and delimiters consistently, regardless of Excel's locale.
                var inputDir = Path.Combine(scratch, "input");
                Directory.CreateDirectory(inputDir);
                input = Path.Combine(inputDir, item.BaseName + ".xlsx");
                SpreadsheetBackend.WriteXlsx(SpreadsheetBackend.Read(item.Path), input);
            }
            var dir = ctx.OutputDirFor(item.Path);
            if (target is "csv" or "tsv")
            {
                // Excel SaveAs exports only the active sheet to text; preserve all sheets instead.
                var intermediate = Path.Combine(scratch, item.BaseName + ".xlsx");
                await ExportAsync(input, intermediate, "xlsx", scratch, ctx.CancellationToken).ConfigureAwait(false);
                return (await SpreadsheetBackend.ConvertAsync(new FileItem(intermediate), target, new OperationContext
                {
                    Tools = ctx.Tools, OutputDirectory = dir, Settings = ctx.Settings,
                    Parameters = ctx.Parameters, CancellationToken = ctx.CancellationToken, Progress = ctx.Progress,
                }).ConfigureAwait(false)).ToList();
            }
            return [await OutputPaths.ProduceAsync(dir, item.BaseName, target,
                output => ExportAsync(input, output, target, scratch, ctx.CancellationToken)).ConfigureAwait(false)];
        }
        finally
        {
            if (scratch is not null) OutputPaths.TryDelete(scratch);
            Gate.Release();
        }
    }

    private static async Task ExportAsync(string input, string output, string target, string scratch, CancellationToken ct)
    {
        var pidFile = Path.Combine(scratch, "excel-process.txt");
        var existing = new HashSet<int>();
        foreach (var process in Process.GetProcessesByName("EXCEL"))
        {
            using (process) existing.Add(process.Id);
        }
        using var stream = typeof(ExcelBackend).Assembly.GetManifestResourceStream("Sweetch.Core.Backends.ExcelWorker.ps1")
            ?? throw new InvalidOperationException("Excel worker resource is missing.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var script = await reader.ReadToEndAsync(ct).ConfigureAwait(false);
        var powershell = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"WindowsPowerShell\v1.0\powershell.exe");
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
        try
        {
            await ProcessRunner.RunAsync(powershell,
                ["-NoLogo", "-NoProfile", "-NonInteractive", "-Sta", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(script))],
                linked.Token, environment: new Dictionary<string, string>
                {
                    ["SWEETCH_EXCEL_INPUT"] = Path.GetFullPath(input),
                    ["SWEETCH_EXCEL_OUTPUT"] = Path.GetFullPath(output),
                    ["SWEETCH_EXCEL_FORMAT"] = target,
                    ["SWEETCH_EXCEL_PIDFILE"] = pidFile,
                }).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (!File.Exists(output) || new FileInfo(output).Length == 0)
                throw new ConversionException(T("Excel produced no output.", "Excel не создал выходной файл."));
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && timeout.IsCancellationRequested)
        {
            throw new ConversionException(T("Excel conversion timed out after two minutes.", "Преобразование через Excel превысило две минуты."));
        }
        finally
        {
            StopOwnedExcel(pidFile, existing);
        }
    }

    private static void StopOwnedExcel(string pidFile, HashSet<int> existing)
    {
        try
        {
            if (!File.Exists(pidFile)) return;
            var parts = File.ReadAllText(pidFile).Trim().Split(',');
            if (parts.Length != 2 || !int.TryParse(parts[0], out var id) || existing.Contains(id)
                || !long.TryParse(parts[1], out var ticks)) return;
            using var process = Process.GetProcessById(id);
            // Never terminate another Excel instance, including after Windows reuses a process ID.
            if (process.ProcessName.Equals("EXCEL", StringComparison.OrdinalIgnoreCase)
                && process.StartTime.ToUniversalTime().Ticks == ticks && !process.WaitForExit(1000))
                process.Kill();
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException
            or System.ComponentModel.Win32Exception or UnauthorizedAccessException) { }
    }
}
