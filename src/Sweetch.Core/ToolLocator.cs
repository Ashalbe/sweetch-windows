using System.Runtime.InteropServices;
using static Sweetch.Core.Loc;

namespace Sweetch.Core;

/// <summary>Finds ffmpeg, pandoc and LibreOffice next to the app, in PATH or in their default install folders.</summary>
public sealed class ToolLocator
{
    private readonly Dictionary<ExternalTool, string?> _cache = new();
    private readonly string _appDir;
    private readonly HashSet<ExternalTool> _assumed = [];
    private bool _onlyAssumed;

    /// <summary>A deterministic availability view without probing installed programs.</summary>
    public static ToolLocator Pretending(IEnumerable<ExternalTool> tools)
    {
        var view = new ToolLocator { _onlyAssumed = true };
        view._assumed.UnionWith(tools);
        return view;
    }

    /// <summary>Where the Windows app downloads FFmpeg and Pandoc when they are needed.</summary>
    public static string DownloadFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Sweetch", "tools");

    /// <summary>A view that pretends <paramref name="tools"/> are installed: "would this work after downloading X?"</summary>
    public ToolLocator Assuming(IEnumerable<ExternalTool> tools)
    {
        var view = new ToolLocator(_appDir);
        view._assumed.UnionWith(tools);
        return view;
    }

    public ToolLocator(string? appDir = null)
    {
        _appDir = appDir ?? AppContext.BaseDirectory;
    }

    private static bool IsWindows => RuntimeInformation.IsOSPlatform(OSPlatform.Windows);

    public string? Ffmpeg => Find(ExternalTool.Ffmpeg);
    public string? Pandoc => Find(ExternalTool.Pandoc);
    public string? LibreOffice => Find(ExternalTool.LibreOffice);
    public string? Excel => Find(ExternalTool.Excel);

    public bool Has(ExternalTool tool) => Find(tool) is not null;

    public void Refresh()
    {
        lock (_cache)
            _cache.Clear();
    }

    public string Require(ExternalTool tool) =>
        Find(tool) ?? throw new ConversionException(T($"{DisplayName(tool)} is missing. {InstallHint(tool)}", $"Отсутствует {DisplayName(tool)}. {InstallHint(tool)}"));

    public static string DisplayName(ExternalTool tool) => tool switch
    {
        ExternalTool.Ffmpeg => "FFmpeg",
        ExternalTool.Pandoc => "Pandoc",
        ExternalTool.LibreOffice => "LibreOffice",
        ExternalTool.Excel => "Microsoft Excel",
        ExternalTool.Whisper => "Whisper large-v3",
        _ => tool.ToString(),
    };

    public static string InstallHint(ExternalTool tool) => tool switch
    {
        ExternalTool.Ffmpeg => T("Install it with: ", "Установите командой: ") + "winget install Gyan.FFmpeg",
        ExternalTool.Pandoc => T("Install it with: ", "Установите командой: ") + "winget install JohnMacFarlane.Pandoc",
        ExternalTool.LibreOffice => T("Install it with: ", "Установите командой: ") + "winget install TheDocumentFoundation.LibreOffice",
        ExternalTool.Excel => T("Install and activate Microsoft Excel to convert spreadsheets.", "Установите и активируйте Microsoft Excel для конвертации таблиц."),
        ExternalTool.Whisper => T("Set up the local speech engine in Speech & dictation settings.", "Настройте локальный движок в разделе «Речь и диктовка»."),
        _ => "",
    };

    public string? Find(ExternalTool tool)
    {
        if (_onlyAssumed) return _assumed.Contains(tool) ? "(assumed)" : null;
        lock (_cache)
        {
            if (!_cache.TryGetValue(tool, out var path))
                _cache[tool] = path = Locate(tool);
            return path ?? (_assumed.Contains(tool) ? "(assumed)" : null);
        }
    }

    private string? Locate(ExternalTool tool)
    {
        if (tool == ExternalTool.Excel)
            return LocateExcel();
        if (tool == ExternalTool.Whisper)
            return Backends.SpeechBackend.IsInstalled ? Backends.SpeechBackend.PythonPath : null;
        var exe = tool switch
        {
            ExternalTool.Ffmpeg => "ffmpeg",
            ExternalTool.Pandoc => "pandoc",
            _ => "soffice",
        };

        var candidates = new List<string>();
        var bundledName = IsWindows ? exe + ".exe" : exe;
        candidates.Add(Path.Combine(_appDir, "tools", bundledName));
        candidates.Add(Path.Combine(_appDir, bundledName));
        candidates.Add(Path.Combine(DownloadFolder, bundledName));

        if (tool == ExternalTool.LibreOffice && IsWindows)
        {
            // soffice.com is the console launcher: it waits for the conversion to finish.
            foreach (var root in new[]
                     {
                         Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                         Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                     })
            {
                if (string.IsNullOrEmpty(root))
                    continue;
                candidates.Add(Path.Combine(root, "LibreOffice", "program", "soffice.com"));
                candidates.Add(Path.Combine(root, "LibreOffice", "program", "soffice.exe"));
            }
        }

        if (tool == ExternalTool.Pandoc && IsWindows)
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            candidates.Add(Path.Combine(local, "Pandoc", "pandoc.exe"));
        }

        if (tool == ExternalTool.Ffmpeg && IsWindows)
        {
            // winget installs Gyan.FFmpeg into a versioned package folder and adds a link here.
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            candidates.Add(Path.Combine(local, "Microsoft", "WinGet", "Links", "ffmpeg.exe"));
        }

        foreach (var c in candidates)
        {
            if (File.Exists(c))
                return c;
        }

        var pathVar = Environment.GetEnvironmentVariable("PATH") ?? "";
        if (IsWindows)
        {
            // Pick up tools installed after the app started (winget updates the registry, not our environment).
            pathVar += Path.PathSeparator + Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.User)
                + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.Machine);
        }
        var names = IsWindows
            ? (tool == ExternalTool.LibreOffice ? new[] { "soffice.com", "soffice.exe" } : new[] { exe + ".exe" })
            : new[] { exe, tool == ExternalTool.LibreOffice ? "libreoffice" : exe };
        foreach (var dir in pathVar.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var n in names)
            {
                try
                {
                    var full = Path.Combine(dir.Trim('"'), n);
                    if (File.Exists(full))
                        return full;
                }
                catch (ArgumentException) { }
            }
        }
        return null;
    }

    private static string? LocateExcel()
    {
        if (!IsWindows)
            return null;
        foreach (var hive in new[] { Microsoft.Win32.Registry.CurrentUser, Microsoft.Win32.Registry.LocalMachine })
        {
            using var key = hive.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\excel.exe");
            if (key?.GetValue(null) is string path && File.Exists(path.Trim('"')))
                return path.Trim('"');
        }
        foreach (var root in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) })
        {
            foreach (var relative in new[] { @"Microsoft Office\root\Office16\EXCEL.EXE", @"Microsoft Office\Office16\EXCEL.EXE" })
            {
                var path = Path.Combine(root, relative);
                if (File.Exists(path))
                    return path;
            }
        }
        return null;
    }
}
