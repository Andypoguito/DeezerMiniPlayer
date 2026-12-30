using Microsoft.Win32;
using System;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace DeezerMiniPlayer.Setup;

internal static class SetupStrings
{
    private static readonly bool IsFr = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("fr", StringComparison.OrdinalIgnoreCase);

    public static string ConfirmUninstallBody => IsFr
        ? "Voulez-vous désinstaller complètement Deezer Mini Player et supprimer tous ses fichiers, raccourcis et données ?"
        : "Do you want to completely uninstall Deezer Mini Player and remove all its files, shortcuts, and data?";

    public static string ConfirmUninstallTitle => IsFr
        ? "Désinstaller Deezer Mini Player"
        : "Uninstall Deezer Mini Player";

    public static string UninstallDoneBody => IsFr
        ? "Deezer Mini Player et tous ses fichiers ont été intégralement supprimés."
        : "Deezer Mini Player and all its files have been completely removed.";

    public static string UninstallDoneTitle => IsFr
        ? "Désinstallation terminée"
        : "Uninstall Complete";

    public static string ShortcutDesc => IsFr
        ? "Lecteur minimaliste pour Deezer Desktop"
        : "Minimalist player for Deezer Desktop";

    public static string WindowTitle => IsFr
        ? "Installation — Deezer Mini Player"
        : "Setup — Deezer Mini Player";

    public static string StatusAlreadyInstalled(string pub) => IsFr
        ? $"Développé par {pub} — Déjà installé (mise à jour ou désinstallation)."
        : $"Developed by {pub} — Already installed (update or uninstall).";

    public static string StatusFreshInstall(string pub, string dir) => IsFr
        ? $"Développé par {pub}\nDossier : {dir}"
        : $"Developed by {pub}\nFolder: {dir}";

    public static string DesktopShortcutCheck => IsFr
        ? "Créer un raccourci sur le Bureau"
        : "Create a Desktop shortcut";

    public static string LaunchAfterCheck => IsFr
        ? "Lancer Deezer Mini Player à la fin"
        : "Launch Deezer Mini Player when finished";

    public static string UpdateBtn => IsFr ? "Mettre à jour" : "Update";
    public static string InstallBtn => IsFr ? "Installer" : "Install";
    public static string UninstallBtn => IsFr ? "Désinstaller" : "Uninstall";
    public static string InstallingStatus => IsFr ? "Installation en cours..." : "Installing...";
    public static string InstallErrorTitle => IsFr ? "Erreur" : "Error";
}

internal static class Program
{
    internal const string AppId = "DeezerMiniPlayer";
    internal const string AppDisplayName = "Deezer Mini Player";
    internal const string AppPublisher = "Andypoguito";
    internal const string AppExeName = "DeezerMiniPlayer.exe";
    internal const string UninstallerExeName = "Uninstall.exe";
    internal const string AppVersion = "0.1";
    internal const string UninstallRegistrySubKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + AppId;

    internal static string DefaultInstallDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", AppId);

    [STAThread]
    private static int Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        bool isQuiet = args.Any(a =>
            a.Equals("--quiet", StringComparison.OrdinalIgnoreCase) ||
            a.Equals("/quiet", StringComparison.OrdinalIgnoreCase) ||
            a.Equals("/qn", StringComparison.OrdinalIgnoreCase) ||
            a.Equals("/s", StringComparison.OrdinalIgnoreCase) ||
            a.Equals("--silent", StringComparison.OrdinalIgnoreCase));

        string currentExePath = Environment.ProcessPath ?? Application.ExecutablePath;
        string currentExeName = Path.GetFileName(currentExePath);

        bool isUninstallMode =
            currentExeName.Equals(UninstallerExeName, StringComparison.OrdinalIgnoreCase) ||
            args.Any(a =>
                a.Equals("--uninstall", StringComparison.OrdinalIgnoreCase) ||
                a.Equals("/uninstall", StringComparison.OrdinalIgnoreCase) ||
                a.Equals("/x", StringComparison.OrdinalIgnoreCase));

        bool hasPayload = Assembly.GetExecutingAssembly().GetManifestResourceInfo("payload.zip") is not null;

        if (isUninstallMode || !hasPayload)
        {
            return RunUninstallerFlow(currentExePath, isQuiet);
        }

        bool isRelaunch = args.Any(a =>
            a.Equals("--relaunch", StringComparison.OrdinalIgnoreCase));

        if (isQuiet)
        {
            try
            {
                InstallApplication(DefaultInstallDir, createDesktopShortcut: !IsAlreadyInstalled(), launchAfter: isRelaunch);
                return 0;
            }
            catch
            {
                return 1;
            }
        }

        using var form = new SetupForm();
        Application.Run(form);
        return 0;
    }

    internal static int RunUninstallerFlow(string currentExePath, bool isQuiet)
    {
        string installDir = ResolveInstalledLocation(currentExePath);

        if (!isQuiet)
        {
            var answer = MessageBox.Show(
                SetupStrings.ConfirmUninstallBody,
                SetupStrings.ConfirmUninstallTitle,
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question);

            if (answer != DialogResult.Yes)
                return 0;
        }

        PerformCompleteUninstall(installDir, currentExePath, out bool deferredSelfDelete);

        if (!isQuiet && !deferredSelfDelete)
        {
            MessageBox.Show(
                SetupStrings.UninstallDoneBody,
                SetupStrings.UninstallDoneTitle,
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }

        return 0;
    }

    internal static string ResolveInstalledLocation(string currentExePath)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(UninstallRegistrySubKey, writable: false);
            var regLoc = key?.GetValue("InstallLocation") as string;
            if (!string.IsNullOrWhiteSpace(regLoc))
                return regLoc;
        }
        catch
        {
            // Fallback below
        }

        var exeDir = Path.GetDirectoryName(currentExePath);
        if (!string.IsNullOrWhiteSpace(exeDir) && File.Exists(Path.Combine(exeDir, AppExeName)))
            return exeDir;

        return DefaultInstallDir;
    }

    internal static bool IsAlreadyInstalled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(UninstallRegistrySubKey, writable: false);
            if (key is not null)
                return true;
        }
        catch
        {
            // Ignore
        }

        return File.Exists(Path.Combine(DefaultInstallDir, AppExeName));
    }

    internal static void InstallApplication(string installDir, bool createDesktopShortcut, bool launchAfter)
    {
        StopRunningAppInstances();

        Directory.CreateDirectory(installDir);

        // Extract embedded payload.zip cleanly
        using var payloadStream = Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.zip")
            ?? throw new InvalidOperationException("Archive d'installation introuvable dans Setup.exe.");

        using (var archive = new ZipArchive(payloadStream, ZipArchiveMode.Read))
        {
            foreach (var entry in archive.Entries)
            {
                string destinationPath = Path.GetFullPath(Path.Combine(installDir, entry.FullName));
                if (!destinationPath.StartsWith(Path.GetFullPath(installDir), StringComparison.OrdinalIgnoreCase))
                    continue;

                if (string.IsNullOrEmpty(entry.Name))
                {
                    Directory.CreateDirectory(destinationPath);
                    continue;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
                entry.ExtractToFile(destinationPath, overwrite: true);
            }
        }

        // Ensure Uninstall.exe is present inside installDir
        string uninstallerTarget = Path.Combine(installDir, UninstallerExeName);
        if (!File.Exists(uninstallerTarget))
        {
            string selfExe = Environment.ProcessPath ?? Application.ExecutablePath;
            File.Copy(selfExe, uninstallerTarget, overwrite: true);
        }

        string appExePath = Path.Combine(installDir, AppExeName);

        // Create Start Menu shortcut
        string startMenuPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.Programs),
            $"{AppDisplayName}.lnk");
        CreateShortcut(startMenuPath, appExePath, installDir, "Lecteur minimaliste pour Deezer Desktop");

        // Optional Desktop shortcut
        string desktopPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            $"{AppDisplayName}.lnk");
        if (createDesktopShortcut)
        {
            CreateShortcut(desktopPath, appExePath, installDir, "Lecteur minimaliste pour Deezer Desktop");
        }

        // Compute exact installed size in KB for Windows Settings / Third-party uninstallers
        long totalBytes = new DirectoryInfo(installDir)
            .EnumerateFiles("*", SearchOption.AllDirectories)
            .Sum(f => f.Length);
        int sizeKb = (int)Math.Clamp(totalBytes / 1024L, 1, int.MaxValue);

        // Register standard Windows Uninstall entry (compatible with Windows Settings, Control Panel, Revo, Geek, BCU)
        using (var key = Registry.CurrentUser.CreateSubKey(UninstallRegistrySubKey))
        {
            key.SetValue("DisplayName", AppDisplayName, RegistryValueKind.String);
            key.SetValue("DisplayVersion", AppVersion, RegistryValueKind.String);
            key.SetValue("Publisher", AppPublisher, RegistryValueKind.String);
            key.SetValue("DisplayIcon", $"{appExePath},0", RegistryValueKind.String);
            key.SetValue("InstallLocation", installDir, RegistryValueKind.String);
            key.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"), RegistryValueKind.String);
            key.SetValue("UninstallString", $"\"{uninstallerTarget}\" --uninstall", RegistryValueKind.String);
            key.SetValue("QuietUninstallString", $"\"{uninstallerTarget}\" --uninstall --quiet", RegistryValueKind.String);
            key.SetValue("NoModify", 1, RegistryValueKind.DWord);
            key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            key.SetValue("EstimatedSize", sizeKb, RegistryValueKind.DWord);
        }

        if (launchAfter && File.Exists(appExePath))
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = appExePath,
                WorkingDirectory = installDir,
                UseShellExecute = true
            });
        }
    }

    internal static void PerformCompleteUninstall(string installDir, string currentExePath, out bool deferredSelfDelete)
    {
        deferredSelfDelete = false;

        // 1. Stop any running instance of DeezerMiniPlayer
        StopRunningAppInstances();

        // 2. Delete Desktop & Start Menu shortcuts
        TryDeleteFile(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), $"{AppDisplayName}.lnk"));
        TryDeleteFile(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), $"{AppDisplayName}.lnk"));
        TryDeleteDirectory(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), AppDisplayName));

        // 3. Delete any potential LocalAppData / Roaming AppData / Temp / .NET single-file bundle traces
        TryDeleteDirectory(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppId));
        TryDeleteDirectory(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), AppId));

        try
        {
            var tempDir = Path.GetTempPath();
            TryDeleteDirectory(Path.Combine(tempDir, ".net", AppId));
            TryDeleteDirectory(Path.Combine(tempDir, ".net", "Uninstall"));
            TryDeleteDirectory(Path.Combine(tempDir, ".net", "DeezerMiniPlayer-Setup"));

            foreach (var f in Directory.EnumerateFileSystemEntries(tempDir, "DeezerMiniPlayer*"))
            {
                if (Directory.Exists(f)) TryDeleteDirectory(f);
                else TryDeleteFile(f);
            }
        }
        catch
        {
            // Ignore locked unrelated temp items
        }

        // 4. Remove Registry keys completely
        try
        {
            Registry.CurrentUser.DeleteSubKeyTree(UninstallRegistrySubKey, throwOnMissingSubKey: false);
            Registry.CurrentUser.DeleteSubKeyTree(@"Software\" + AppId, throwOnMissingSubKey: false);
        }
        catch
        {
            // Ignore
        }

        // 5. Remove installation directory and all files
        if (string.IsNullOrWhiteSpace(installDir) || !Directory.Exists(installDir))
            return;

        string fullInstallDir = Path.GetFullPath(installDir).TrimEnd(Path.DirectorySeparatorChar);
        string fullCurrentExe = Path.GetFullPath(currentExePath);

        bool runningInsideInstallDir = fullCurrentExe.StartsWith(fullInstallDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

        if (!runningInsideInstallDir)
        {
            // Running from external Setup.exe -> delete 100% of installDir synchronously right now
            ClearReadOnlyAttributes(fullInstallDir);
            TryDeleteDirectoryWithRetries(fullInstallDir);
        }
        else
        {
            // Running from <InstallDir>\Uninstall.exe -> delete every file & subfolder except self immediately,
            // then schedule zero-temp-file instant deletion of self + <InstallDir> as soon as this process exits.
            DeleteAllExceptSelf(fullInstallDir, fullCurrentExe);
            ScheduleInstantSelfAndFolderRemoval(fullCurrentExe, fullInstallDir);
            deferredSelfDelete = true;
        }
    }

    private static void StopRunningAppInstances()
    {
        try
        {
            var procs = Process.GetProcessesByName("DeezerMiniPlayer");
            foreach (var proc in procs)
            {
                try
                {
                    if (proc.Id == Environment.ProcessId)
                        continue;

                    if (proc.CloseMainWindow())
                    {
                        if (proc.WaitForExit(1000))
                            continue;
                    }

                    proc.Kill(entireProcessTree: true);
                    proc.WaitForExit(3000);
                }
                catch
                {
                    // Already exited
                }
                finally
                {
                    proc.Dispose();
                }
            }
        }
        catch
        {
            // Ignore
        }
    }

    private static void ClearReadOnlyAttributes(string dir)
    {
        if (!Directory.Exists(dir))
            return;

        try
        {
            foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            {
                try { File.SetAttributes(file, FileAttributes.Normal); } catch { }
            }
        }
        catch { }
    }

    private static void TryDeleteDirectoryWithRetries(string dir)
    {
        for (int i = 0; i < 10; i++)
        {
            try
            {
                if (!Directory.Exists(dir))
                    return;

                Directory.Delete(dir, recursive: true);
                return;
            }
            catch
            {
                Thread.Sleep(120);
            }
        }
    }

    private static void DeleteAllExceptSelf(string rootDir, string selfExeFull)
    {
        ClearReadOnlyAttributes(rootDir);

        foreach (var file in Directory.EnumerateFiles(rootDir, "*", SearchOption.AllDirectories).ToList())
        {
            if (string.Equals(Path.GetFullPath(file), selfExeFull, StringComparison.OrdinalIgnoreCase))
                continue;

            TryDeleteFile(file);
        }

        // Delete empty subdirectories bottom-up
        foreach (var subDir in Directory.EnumerateDirectories(rootDir, "*", SearchOption.AllDirectories)
                     .OrderByDescending(d => d.Length)
                     .ToList())
        {
            TryDeleteDirectory(subDir);
        }
    }

    private static void ScheduleInstantSelfAndFolderRemoval(string selfExeFull, string installDirFull)
    {
        try
        {
            // WorkingDirectory MUST be outside installDirFull (System32) so cmd.exe holds no directory handle on installDirFull!
            string sysDir = Environment.GetFolderPath(Environment.SpecialFolder.System);
            string cmdArgs = $"/c \"for /L %i in (1,1,60) do (del /f /q \"{selfExeFull}\" >nul 2>&1 & rmdir /s /q \"{installDirFull}\" >nul 2>&1 & if not exist \"{installDirFull}\" exit /b 0 & ping 127.0.0.1 -n 1 -w 50 >nul)\"";

            Process.Start(new ProcessStartInfo
            {
                FileName = Path.Combine(sysDir, "cmd.exe"),
                Arguments = cmdArgs,
                WorkingDirectory = sysDir,
                CreateNoWindow = true,
                UseShellExecute = false,
                WindowStyle = ProcessWindowStyle.Hidden
            });
        }
        catch
        {
            // Ignore
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.SetAttributes(path, FileAttributes.Normal);
                File.Delete(path);
            }
        }
        catch { }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch { }
    }

    private static void CreateShortcut(string shortcutPath, string targetExe, string workingDir, string description)
    {
        try
        {
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType is null)
                return;

            dynamic? shell = Activator.CreateInstance(shellType);
            if (shell is null)
                return;

            try
            {
                dynamic shortcut = shell.CreateShortcut(shortcutPath);
                try
                {
                    shortcut.TargetPath = targetExe;
                    shortcut.WorkingDirectory = workingDir;
                    shortcut.Description = description;
                    shortcut.IconLocation = $"{targetExe},0";
                    shortcut.Save();
                }
                finally
                {
                    Marshal.FinalReleaseComObject(shortcut);
                }
            }
            finally
            {
                Marshal.FinalReleaseComObject(shell);
            }
        }
        catch
        {
            // Ignore shortcut creation failure on restricted environments
        }
    }
}

internal sealed class SetupForm : Form
{
    private readonly CheckBox _desktopCheck;
    private readonly CheckBox _launchCheck;
    private readonly Button _installButton;
    private readonly Button? _uninstallButton;
    private readonly Label _statusLabel;
    private readonly Image? _logoImage;

    public SetupForm()
    {
        Text = SetupStrings.WindowTitle;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(440, 315);
        BackColor = Color.FromArgb(14, 15, 20);
        ForeColor = Color.White;
        Font = new Font("Segoe UI", 9.5f, FontStyle.Regular);

        try
        {
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        }
        catch { }

        using (var logoStream = Assembly.GetExecutingAssembly().GetManifestResourceStream("app_icon.png"))
        {
            if (logoStream is not null)
            {
                _logoImage = Image.FromStream(logoStream);
            }
        }

        var logoBox = new PictureBox
        {
            Image = _logoImage,
            SizeMode = PictureBoxSizeMode.Zoom,
            Bounds = new Rectangle(184, 22, 72, 72),
            BackColor = Color.Transparent
        };
        Controls.Add(logoBox);

        var titleLabel = new Label
        {
            Text = $"Deezer Mini Player v{Program.AppVersion}",
            Font = new Font("Segoe UI Semibold", 15f, FontStyle.Bold),
            ForeColor = Color.White,
            TextAlign = ContentAlignment.MiddleCenter,
            Bounds = new Rectangle(20, 100, 400, 28)
        };
        Controls.Add(titleLabel);

        bool alreadyInstalled = Program.IsAlreadyInstalled();

        _statusLabel = new Label
        {
            Text = alreadyInstalled
                ? SetupStrings.StatusAlreadyInstalled(Program.AppPublisher)
                : SetupStrings.StatusFreshInstall(Program.AppPublisher, Program.DefaultInstallDir),
            Font = new Font("Segoe UI", 8.5f, FontStyle.Regular),
            ForeColor = Color.FromArgb(165, 170, 185),
            TextAlign = ContentAlignment.MiddleCenter,
            Bounds = new Rectangle(24, 130, 392, 38)
        };
        Controls.Add(_statusLabel);

        _desktopCheck = new CheckBox
        {
            Text = SetupStrings.DesktopShortcutCheck,
            Checked = true,
            ForeColor = Color.FromArgb(225, 228, 236),
            Bounds = new Rectangle(105, 176, 280, 24)
        };
        Controls.Add(_desktopCheck);

        _launchCheck = new CheckBox
        {
            Text = SetupStrings.LaunchAfterCheck,
            Checked = true,
            ForeColor = Color.FromArgb(225, 228, 236),
            Bounds = new Rectangle(105, 204, 280, 24)
        };
        Controls.Add(_launchCheck);

        _installButton = new Button
        {
            Text = alreadyInstalled ? SetupStrings.UpdateBtn : SetupStrings.InstallBtn,
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(242, 244, 250),
            ForeColor = Color.FromArgb(14, 15, 20),
            Font = new Font("Segoe UI Semibold", 10f, FontStyle.Bold),
            Cursor = Cursors.Hand,
            Bounds = alreadyInstalled
                ? new Rectangle(64, 248, 150, 38)
                : new Rectangle(135, 248, 170, 38)
        };
        _installButton.FlatAppearance.BorderSize = 0;
        _installButton.Click += OnInstallClick;
        Controls.Add(_installButton);

        if (alreadyInstalled)
        {
            _uninstallButton = new Button
            {
                Text = SetupStrings.UninstallBtn,
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(38, 24, 28),
                ForeColor = Color.FromArgb(255, 120, 120),
                Font = new Font("Segoe UI Semibold", 10f, FontStyle.Bold),
                Cursor = Cursors.Hand,
                Bounds = new Rectangle(226, 248, 150, 38)
            };
            _uninstallButton.FlatAppearance.BorderColor = Color.FromArgb(90, 45, 50);
            _uninstallButton.FlatAppearance.BorderSize = 1;
            _uninstallButton.Click += OnUninstallClick;
            Controls.Add(_uninstallButton);
        }
    }

    private void OnInstallClick(object? sender, EventArgs e)
    {
        try
        {
            _installButton.Enabled = false;
            if (_uninstallButton is not null) _uninstallButton.Enabled = false;
            _statusLabel.Text = SetupStrings.InstallingStatus;
            Application.DoEvents();

            Program.InstallApplication(
                Program.DefaultInstallDir,
                _desktopCheck.Checked,
                _launchCheck.Checked);

            Close();
        }
        catch (Exception ex)
        {
            _installButton.Enabled = true;
            if (_uninstallButton is not null) _uninstallButton.Enabled = true;
            MessageBox.Show(
                ex.Message,
                SetupStrings.InstallErrorTitle,
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
    }

    private void OnUninstallClick(object? sender, EventArgs e)
    {
        string selfExe = Environment.ProcessPath ?? Application.ExecutablePath;
        Program.RunUninstallerFlow(selfExe, isQuiet: false);
        Close();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _logoImage?.Dispose();
        }
        base.Dispose(disposing);
    }
}
