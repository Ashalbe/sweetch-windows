using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

[assembly: AssemblyTitle("Установка Sweetch")]
[assembly: AssemblyProduct("Sweetch")]
[assembly: AssemblyVersion("1.2.1.0")]
[assembly: AssemblyFileVersion("1.2.1.0")]

internal sealed class Setup
{
    private readonly string workingDirectory;
    private readonly object logLock = new object();
    public readonly string ProgramPath;
    public readonly string LogPath;
    public bool IsInstalled
    {
        get { return File.Exists(ProgramPath) && File.Exists(Path.Combine(Path.GetDirectoryName(ProgramPath), ".sweetch-ready")); }
    }

    public Setup()
    {
        string local = Environment.GetEnvironmentVariable("LOCALAPPDATA");
        workingDirectory = Path.Combine(local, "Sweetch", "setup", "gui-1.2.1");
        ProgramPath = Path.Combine(local, "Programs", "Sweetch-Windows-1.2.1", "Sweetch.exe");
        LogPath = Path.Combine(workingDirectory, "setup.log");
    }

    public void Install(bool installSpeech, Action<string> status)
    {
        Directory.CreateDirectory(workingDirectory);
        File.WriteAllText(LogPath, "");
        status("Устанавливаем Sweetch. Это может занять несколько минут.");
        string script = Path.Combine(workingDirectory, "InstallApp.cmd");
        using (Stream source = typeof(Setup).Assembly.GetManifestResourceStream("InstallApp.cmd"))
        using (Stream output = File.Create(script))
            source.CopyTo(output);
        Run(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/d /c \"\"" + script + "\"\"", workingDirectory);
        if (!IsInstalled)
            throw new FileNotFoundException("Sweetch.exe");

        if (installSpeech)
        {
            status("Устанавливаем диктовку. Скачиваем модель Whisper, около 3,1 ГБ.");
            string speech = Path.Combine(Path.GetDirectoryName(ProgramPath), "speech");
            string powershell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
            Run(powershell, "-NoProfile -NonInteractive -ExecutionPolicy RemoteSigned -File \"" +
                Path.Combine(speech, "Install-Speech.ps1") + "\"", speech);
        }
    }

    private void Run(string program, string args, string directory)
    {
        using (var process = new Process())
        {
            process.StartInfo = new ProcessStartInfo(program, args) {
                WorkingDirectory = directory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            // Windows PowerShell must load its own built-in modules when started from pwsh.
            process.StartInfo.EnvironmentVariables.Remove("PSModulePath");
            DataReceivedEventHandler write = (sender, line) => {
                if (line.Data == null) return;
                lock (logLock)
                    File.AppendAllText(LogPath, line.Data + Environment.NewLine);
            };
            process.OutputDataReceived += write;
            process.ErrorDataReceived += write;
            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            process.WaitForExit();
            if (process.ExitCode != 0)
                throw new InvalidOperationException(Path.GetFileName(program) + ": " + process.ExitCode);
        }
    }

    public void OpenApp()
    {
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
        string programs = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
        dynamic shortcut = shell.CreateShortcut(Path.Combine(programs, "Sweetch.lnk"));
        shortcut.TargetPath = ProgramPath;
        shortcut.WorkingDirectory = Path.GetDirectoryName(ProgramPath);
        shortcut.Save();
        Process.Start(new ProcessStartInfo(ProgramPath) { WorkingDirectory = Path.GetDirectoryName(ProgramPath) });
    }
}

internal sealed class SetupWindow : Form
{
    private readonly Setup setup;
    private readonly CheckBox speech;
    private readonly Label status;
    private readonly ProgressBar progress;
    private readonly Button install;
    private readonly Button open;
    private readonly Button log;
    private bool busy;

    public SetupWindow(Setup setup)
    {
        this.setup = setup;
        Text = "Установка Sweetch";
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(484, 246);
        Font = new Font("Segoe UI", 10);
        BackColor = Color.White;

        var title = new Label { Text = "Установить Sweetch", Font = new Font("Segoe UI", 19, FontStyle.Bold),
            Location = new Point(22, 18), Size = new Size(438, 40) };
        var description = new Label { Text = "Установка скачает необходимые файлы. Нужен интернет.",
            Location = new Point(24, 66), Size = new Size(435, 31) };
        speech = new CheckBox { Text = "Добавить диктовку Whisper (загрузка 3,1 ГБ)",
            Location = new Point(24, 103), Size = new Size(435, 28) };
        status = new Label { Location = new Point(24, 139), Size = new Size(435, 40) };
        progress = new ProgressBar { Location = new Point(24, 181), Size = new Size(435, 7),
            Style = ProgressBarStyle.Marquee, Visible = false };
        install = new Button { Text = "Установить", Location = new Point(328, 200), Size = new Size(131, 32) };
        open = new Button { Text = "Открыть Sweetch", Location = new Point(183, 200), Size = new Size(137, 32), Visible = false };
        log = new Button { Text = "Журнал", Location = new Point(24, 200), Size = new Size(100, 32), Visible = false };
        Controls.AddRange(new Control[] { title, description, speech, status, progress, log, open, install });
        AcceptButton = install;
        install.Click += InstallClicked;
        log.Click += (sender, args) => Process.Start("notepad.exe", "\"" + setup.LogPath + "\"");
        open.Click += (sender, args) => OpenApp();
        FormClosing += (sender, args) => { if (busy) args.Cancel = true; };
    }

    private async void InstallClicked(object sender, EventArgs args)
    {
        bool installSpeech = speech.Checked;
        busy = true;
        install.Enabled = speech.Enabled = false;
        open.Visible = log.Visible = false;
        progress.Visible = true;
        try
        {
            await Task.Run(() => setup.Install(installSpeech, message => BeginInvoke(new Action(() => status.Text = message))));
            setup.OpenApp();
        }
        catch (Exception error)
        {
            if (File.Exists(setup.LogPath))
                File.AppendAllText(setup.LogPath, error + Environment.NewLine);
            status.Text = installSpeech && setup.IsInstalled
                ? "Sweetch установлен. Диктовку можно попробовать установить ещё раз."
                : "Установка прервалась. Проверьте интернет и свободное место.";
            log.Visible = File.Exists(setup.LogPath);
            open.Visible = setup.IsInstalled;
            install.Text = "Повторить";
            return;
        }
        finally
        {
            busy = false;
            progress.Visible = false;
            install.Enabled = speech.Enabled = true;
        }
        Close();
    }

    private void OpenApp()
    {
        setup.OpenApp();
        Close();
    }

    [STAThread]
    private static int Main(string[] args)
    {
        using (var guard = new Mutex(false, "Local\\Sweetch.Windows.Setup.1.2.1"))
        {
            bool acquired;
            try { acquired = guard.WaitOne(0); }
            catch (AbandonedMutexException) { acquired = true; }
            if (!acquired)
            {
                MessageBox.Show("Установка Sweetch уже открыта.", "Sweetch");
                return 1;
            }
            try
            {
                var setup = new Setup();
                if (args.Length > 0 && args[0] == "--check-installation")
                {
                    try { setup.Install(args.Length > 1 && args[1] == "--speech", message => { }); }
                    catch (Exception error)
                    {
                        File.AppendAllText(setup.LogPath, error + Environment.NewLine);
                        return 1;
                    }
                    return 0;
                }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new SetupWindow(setup));
                return 0;
            }
            finally { guard.ReleaseMutex(); }
        }
    }
}
