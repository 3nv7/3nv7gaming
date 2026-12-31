using System;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Forms;
using EnvyPlayv2.Services;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace EnvyPlayv2;

public sealed class MainForm : Form
{
    private const int WM_NCLBUTTONDOWN = 0xA1;
    private const int WM_NCHITTEST = 0x84;
    private const int HTCAPTION = 0x2;
    private const int HTLEFT = 10, HTRIGHT = 11, HTTOP = 12, HTTOPLEFT = 13, HTTOPRIGHT = 14, HTBOTTOM = 15, HTBOTTOMLEFT = 16, HTBOTTOMRIGHT = 17;
    private const int BaseLogicalWidth = 1180;
    private const int BaseLogicalHeight = 720;

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, int wParam, int lParam);

    private readonly EnvyEngine _engine = new();
    private readonly WebView2 _web = new() { Dock = DockStyle.Fill };
    private bool _busy;

    public MainForm()
    {
        Text = "EnvyPlay v3 — ENVY Multi-Platform Hub (FasterMP · VI:MP · Sawgrass)";
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.FromArgb(6, 7, 20);
        Padding = new Padding(1);
        Controls.Add(_web);

        ApplyAdaptiveWindowBounds(centerOnScreen: true);

        DpiChanged += (_, _) => ApplyAdaptiveWindowBounds(centerOnScreen: false);
        Shown += async (_, _) => await InitWebViewAsync();
    }

    private void ApplyAdaptiveWindowBounds(bool centerOnScreen)
    {
        var screen = Screen.FromPoint(Cursor.Position) ?? Screen.PrimaryScreen;
        var work = screen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1080);

        var dpiScale = Math.Max(1.0, DeviceDpi / 96.0);
        var targetW = (int)Math.Round(BaseLogicalWidth * dpiScale);
        var targetH = (int)Math.Round(BaseLogicalHeight * dpiScale);

        var maxW = (int)Math.Round(work.Width * 0.90);
        var maxH = (int)Math.Round(work.Height * 0.90);

        var finalW = Math.Min(targetW, maxW);
        var finalH = Math.Min(targetH, maxH);

        var minW = Math.Min((int)Math.Round(860 * dpiScale), maxW);
        var minH = Math.Min((int)Math.Round(560 * dpiScale), maxH);
        MinimumSize = new Size(Math.Max(640, minW), Math.Max(460, minH));

        if (WindowState == FormWindowState.Normal)
        {
            Size = new Size(finalW, finalH);
            if (centerOnScreen)
            {
                Location = new Point(
                    work.Left + (work.Width - finalW) / 2,
                    work.Top + (work.Height - finalH) / 2);
            }
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_NCHITTEST && WindowState == FormWindowState.Normal)
        {
            var pt = PointToClient(new Point(m.LParam.ToInt32()));
            const int grip = 7;
            var left = pt.X < grip;
            var right = pt.X >= ClientSize.Width - grip;
            var top = pt.Y < grip;
            var bottom = pt.Y >= ClientSize.Height - grip;

            if (top && left) { m.Result = (IntPtr)HTTOPLEFT; return; }
            if (top && right) { m.Result = (IntPtr)HTTOPRIGHT; return; }
            if (bottom && left) { m.Result = (IntPtr)HTBOTTOMLEFT; return; }
            if (bottom && right) { m.Result = (IntPtr)HTBOTTOMRIGHT; return; }
            if (left) { m.Result = (IntPtr)HTLEFT; return; }
            if (right) { m.Result = (IntPtr)HTRIGHT; return; }
            if (top) { m.Result = (IntPtr)HTTOP; return; }
            if (bottom) { m.Result = (IntPtr)HTBOTTOM; return; }
        }
        base.WndProc(ref m);
    }

    private async Task InitWebViewAsync()
    {
        try
        {
            var userDataDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "EnvyPlayv2", "WebView2");
            var env = await CoreWebView2Environment.CreateAsync(null, userDataDir);
            await _web.EnsureCoreWebView2Async(env);

            _web.DefaultBackgroundColor = Color.FromArgb(6, 7, 20);
            _web.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
            _web.CoreWebView2.Settings.AreDevToolsEnabled = false;
            _web.CoreWebView2.Settings.IsStatusBarEnabled = false;
            _web.CoreWebView2.Settings.IsZoomControlEnabled = false;
            _web.CoreWebView2.WebMessageReceived += OnWebMessage;

            _web.NavigateToString(LoadEmbeddedUi());
            _web.NavigationCompleted += async (_, _) => await PushStateAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                "Microsoft Edge WebView2 Runtime is required to display EnvyPlay v2.\n\nDetails: " + ex.Message,
                "EnvyPlay v2", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private static string LoadEmbeddedUi()
    {
        var asm = Assembly.GetExecutingAssembly();
        using var stream = asm.GetManifestResourceStream("EnvyPlayv2.ui.index.html");
        if (stream != null)
        {
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
        return "<html><body style='background:#060714;color:#fff;font-family:sans-serif;padding:40px'>UI missing.</body></html>";
    }

    private void PostToUi(object payload)
    {
        if (InvokeRequired)
        {
            BeginInvoke(() => PostToUi(payload));
            return;
        }
        if (_web.CoreWebView2 == null) return;
        _web.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(payload));
    }

    private async Task PushStateAsync()
    {
        var cfg = _engine.Config;
        var diag = await _engine.RunDiagnosticsAsync();

        PostToUi(new
        {
            type = "init",
            appVersion = EnvyEngine.AppVersion,
            runnerPath = cfg.RunnerPath,
            runnerName = string.IsNullOrWhiteSpace(cfg.RunnerPath) ? "Not Set" : Path.GetFileNameWithoutExtension(cfg.RunnerPath),
            runnerKind = diag.RunnerKind,
            hasVodkaContinued = !string.IsNullOrEmpty(EnvyEngine.ResolveVodkaContinuedExe(cfg.VodkaContinuedDir)),
            hasLegacyVodka = !string.IsNullOrEmpty(EnvyEngine.ResolveOfficialVodkaExe()),
            activeRunnerChoice = !string.IsNullOrWhiteSpace(cfg.RunnerPath) && Path.GetFileName(cfg.RunnerPath).Equals("vodka-continued.exe", StringComparison.OrdinalIgnoreCase)
                ? "vodka-continued"
                : (!string.IsNullOrWhiteSpace(cfg.RunnerPath) && Path.GetFileName(cfg.RunnerPath).Equals("vodka.exe", StringComparison.OrdinalIgnoreCase) ? "vodka" : "other"),
            runnerFileInfo = diag.RunnerFileInfo,
            gameExePath = cfg.GameExePath,
            gameName = string.IsNullOrWhiteSpace(cfg.GameExePath) ? "Not Set" : Path.GetFileName(cfg.GameExePath),
            americasDir = cfg.AmericasLauncherDir,
            americasConfigPath = cfg.AmericasConfigPath,
            vodkaDataDir = cfg.VodkaDataDir,
            lastAmericasSync = cfg.LastAmericasSyncUtc,
            sixmLauncherPath = diag.SixMLauncherPath,
            sixmLauncherFound = diag.SixMLauncherFound,
            sixmSettingsSynced = diag.SixMSettingsSynced,
            sixmBuild = diag.InstalledSixMBuild > 0 ? diag.InstalledSixMBuild : EnvyEngine.BuiltInManifest.Build,
            modsReady = !string.IsNullOrEmpty(diag.ModsDir) && File.Exists(Path.Combine(diag.ModsDir, "sixm.dll")) && File.Exists(Path.Combine(diag.ModsDir, "sixm_host.dll")),
            syncSixMBeforeLaunch = cfg.SyncSixMBeforeLaunch,
            lastSixMSync = cfg.LastSixMSyncUtc,
            syncedEnvCount = cfg.SyncedEnvVars?.Count ?? 0,
            launchProfile = cfg.LaunchProfile,
            consoleMode = EnvyEngine.NormalizeConsoleFlag(cfg.ConsoleMode),
            consoleModeOverride = cfg.ConsoleModeOverride,
            consoleFlagNote = _engine.GetConsoleStatusNote(),
            customArgs = cfg.CustomArgs,
            serverAddress = cfg.ServerAddress,
            serverFingerprint = cfg.ServerFingerprint,
            directJoinCmd = _engine.GetDirectJoinCommand(),
            mirrorUrl = cfg.MirrorManifestUrl,
            mirrorOnline = diag.MirrorOnline,
            githubOnline = diag.GithubOnline,
            failsafeUnlocked = diag.FailsafeUnlocked,
            failsafeReason = diag.FailsafeReason,
            mirrorSource = diag.MirrorSource,
            mode = cfg.DefaultMode,
            autoSync = cfg.AutoSyncBeforeLaunch,
            pingLabel = diag.Ping.Label,
            modsDir = diag.ModsDir,
            hasLocalVault = diag.HasLocalVault,
            vaultSummary = diag.VaultSummary,
            webview2Version = diag.WebView2Version,
            passedCount = diag.PassedCount,
            totalCount = diag.TotalCount,
            allReady = diag.AllReady,
            manifestBuild = diag.ActiveManifest.Build,
            manifestLauncherVer = diag.ActiveManifest.LauncherVersion,
            manifestLauncherUrl = diag.ActiveManifest.LauncherDownloadUrl ?? "",
            runnerAdvisory = diag.ActiveManifest.RunnerAdvisory,
            gameAdvisory = diag.ActiveManifest.GameAdvisory,
            vimpInstalled = _engine.FindViMpExe() != null,
            sawgrassInstalled = _engine.FindSawgrassExe() != null,
            vimpVersion = EnvyEngine.ViMpVersion,
            sawgrassVersion = EnvyEngine.SawgrassVersion,
            checks = diag.Checks
        });
    }

    private async void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            var root = doc.RootElement;
            var action = root.TryGetProperty("action", out var a) ? a.GetString() : "";

            switch (action)
            {
                case "drag":
                    ReleaseCapture();
                    SendMessage(Handle, WM_NCLBUTTONDOWN, HTCAPTION, 0);
                    break;
                case "minimize":
                    WindowState = FormWindowState.Minimized;
                    break;
                case "maximize":
                    WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized;
                    break;
                case "close":
                    Close();
                    break;
                case "discord":
                    EnvyEngine.OpenExternalUrl(EnvyEngine.DiscordInviteUrl);
                    break;
                case "install_webview2":
                    EnvyEngine.OpenExternalUrl(EnvyEngine.WebView2DownloadUrl);
                    PostToUi(new { type = "toast", text = "Opened official Microsoft Edge WebView2 installer!" });
                    break;
                case "open_url":
                    if (root.TryGetProperty("url", out var u) && !string.IsNullOrWhiteSpace(u.GetString()))
                    {
                        var url = u.GetString()!.Trim();
                        string[] allowed =
                        {
                            "https://fastermp.app",
                            "https://vimp.app",
                            "https://sawgrass.online",
                            "https://discord.gg/",
                            "https://github.com/3nv7/",
                            "https://github.com/VI-MP/",
                            "https://github.com/grass-mp/",
                            "https://cdn.3nv7.tech/"
                        };
                        if (Array.Exists(allowed, p => url.StartsWith(p, StringComparison.OrdinalIgnoreCase)))
                            EnvyEngine.OpenExternalUrl(url);
                    }
                    break;
                case "launch_vimp":
                    if (_busy) return;
                    _busy = true;
                    try
                    {
                        var (vOk, vMsg) = await _engine.InstallAndLaunchViMpAsync(
                            (pct, txt) => PostToUi(new { type = "progress", pct, text = txt }));
                        PostToUi(new { type = "done", ok = vOk, text = vMsg });
                        await PushStateAsync();
                    }
                    finally { _busy = false; }
                    break;
                case "launch_sawgrass":
                    if (_busy) return;
                    _busy = true;
                    try
                    {
                        var (sgOk, sgMsg) = await _engine.InstallAndLaunchSawgrassAsync(
                            (pct, txt) => PostToUi(new { type = "progress", pct, text = txt }));
                        PostToUi(new { type = "done", ok = sgOk, text = sgMsg });
                        await PushStateAsync();
                    }
                    finally { _busy = false; }
                    break;
                case "refresh":
                    await PushStateAsync();
                    PostToUi(new { type = "toast", text = "Diagnostics & update check refreshed!" });
                    break;
                case "autodetect":
                    var found = EnvyEngine.AutoDetectRunner();
                    if (!string.IsNullOrEmpty(found))
                    {
                        _engine.Config.RunnerPath = found;
                        _engine.SaveConfig();
                        PostToUi(new { type = "toast", text = "Detected runner: " + Path.GetFileName(found) });
                    }
                    else
                    {
                        PostToUi(new { type = "toast", text = "No runner auto-detected — click Select Runner to browse." });
                    }
                    await PushStateAsync();
                    break;
                case "browse_runner":
                    BrowseFile("Select Your Runner Executable (vodka.exe, victory.exe, larp.exe)", true);
                    await PushStateAsync();
                    break;
                case "browse_game":
                    BrowseFile("Select Your Game Executable", false);
                    await PushStateAsync();
                    break;
                case "sync_americas":
                    BrowseAndSyncAmericasLauncher();
                    await PushStateAsync();
                    break;
                case "sync_americas_quick":
                    if (!string.IsNullOrWhiteSpace(_engine.Config.AmericasLauncherDir) && Directory.Exists(_engine.Config.AmericasLauncherDir))
                    {
                        var (aOk, aMsg) = _engine.SyncFromAmericasLauncher(_engine.Config.AmericasLauncherDir);
                        PostToUi(new { type = "toast", text = aMsg, ok = aOk });
                        await PushStateAsync();
                    }
                    else
                    {
                        BrowseAndSyncAmericasLauncher();
                        await PushStateAsync();
                    }
                    break;
                case "open_americas":
                    var alExe = !string.IsNullOrWhiteSpace(_engine.Config.AmericasLauncherDir)
                        ? Path.Combine(_engine.Config.AmericasLauncherDir, "AmericasLauncher.exe")
                        : "";
                    if (!string.IsNullOrEmpty(alExe) && File.Exists(alExe))
                    {
                        try
                        {
                            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                            {
                                FileName = alExe,
                                WorkingDirectory = _engine.Config.AmericasLauncherDir,
                                UseShellExecute = true
                            });
                            PostToUi(new { type = "toast", text = "Opened AmericasLauncher — check your runner & runtimes, then click Sync From AmericasLauncher!" });
                        }
                        catch (Exception ex) { PostToUi(new { type = "toast", text = "Could not open AmericasLauncher: " + ex.Message, ok = false }); }
                    }
                    else
                    {
                        PostToUi(new { type = "toast", text = "Point to your AmericasLauncher folder first using Sync From AmericasLauncher!" });
                    }
                    break;
                case "browse_sixm":
                    BrowseSixMLauncher();
                    await PushStateAsync();
                    break;
                case "sync_sixm":
                    if (_busy) return;
                    _busy = true;
                    try
                    {
                        if (!string.IsNullOrEmpty(_engine.ResolveActiveSixMLauncher()))
                        {
                            var (sOk, sMsg, _) = await _engine.RunSixMLauncherSyncAsync(
                                (pct, txt) => PostToUi(new { type = "progress", pct, text = txt }));
                            PostToUi(new { type = "done", ok = sOk, text = sMsg });
                        }
                        else
                        {
                            var vr = await _engine.VerifyAndSyncModsAsync(
                                downloadMissing: true,
                                (pct, txt) => PostToUi(new { type = "progress", pct, text = txt }));
                            PostToUi(new { type = "done", ok = vr.AllReady, text = vr.Summary + " — " + string.Join(" | ", vr.Details) });
                        }
                        await PushStateAsync();
                    }
                    finally { _busy = false; }
                    break;
                case "open_sixm":
                    var (osOk, osMsg) = _engine.OpenSixMLauncherApp();
                    PostToUi(new { type = "toast", text = osMsg, ok = osOk });
                    break;
                case "open_mods":
                    var (omOk, omMsg) = _engine.OpenRunnerModsFolder();
                    PostToUi(new { type = "toast", text = omMsg, ok = omOk });
                    break;
                case "failsafe_launch":
                    if (_busy) return;
                    _busy = true;
                    try
                    {
                        var (fOk, fMsg) = await _engine.LaunchEmergencyFailsafeAsync(
                            "free",
                            (pct, txt) => PostToUi(new { type = "progress", pct, text = txt }));
                        PostToUi(new { type = "done", ok = fOk, text = fMsg });
                        await PushStateAsync();
                    }
                    finally { _busy = false; }
                    break;
                case "install_runtimes":
                    var (rOk, rMsg) = _engine.RunGraphicsRuntimeInstaller();
                    PostToUi(new { type = "toast", text = rMsg, ok = rOk });
                    break;
                case "clean_dup_host":
                    var (cOk, cMsg) = _engine.CleanDuplicateHostDll();
                    PostToUi(new { type = "toast", text = cMsg, ok = cOk });
                    await PushStateAsync();
                    break;
                case "backup_vault":
                    var (bOk, bMsg) = await _engine.BackupToLocalVaultAsync();
                    PostToUi(new { type = "toast", text = bMsg, ok = bOk });
                    await PushStateAsync();
                    break;
                case "copy_join":
                    Clipboard.SetText(_engine.GetDirectJoinCommand());
                    PostToUi(new { type = "toast", text = "Copied F9 direct join command to clipboard!" });
                    break;
                case "direct_uri":
                    var (uOk, uMsg) = _engine.TriggerDirectUriJoin();
                    PostToUi(new { type = "toast", text = uMsg, ok = uOk });
                    break;
                case "set_runner":
                    if (root.TryGetProperty("choice", out var rcProp))
                    {
                        var (swOk, swMsg) = _engine.SwitchRunnerChoice(rcProp.GetString() ?? "auto");
                        PostToUi(new { type = "toast", text = swMsg, ok = swOk });
                        await PushStateAsync();
                    }
                    break;
                case "set_console":
                    if (root.TryGetProperty("consoleMode", out var cmProp))
                    {
                        var norm = EnvyEngine.NormalizeConsoleFlag(cmProp.GetString() ?? "series-x");
                        _engine.Config.ConsoleMode = norm;
                        _engine.Config.ConsoleModeOverride = true;
                        _engine.SaveConfig();
                        var label = norm switch
                        {
                            "ps5" => "PS5",
                            "series-s" => "Xbox Series S",
                            "low-spec" => "Low-Spec",
                            "none" => "Runner Default",
                            _ => "Xbox Series X"
                        };
                        PostToUi(new { type = "toast", text = $"Console profile set to {label} ({_engine.GetConsoleStatusNote()})" });
                        await PushStateAsync();
                    }
                    break;
                case "save_settings":
                    if (root.TryGetProperty("runnerPath", out var rp)) _engine.Config.RunnerPath = (rp.GetString() ?? "").Trim();
                    if (root.TryGetProperty("gameExePath", out var gp)) _engine.Config.GameExePath = (gp.GetString() ?? "").Trim();
                    if (root.TryGetProperty("launchProfile", out var lp) && !string.IsNullOrWhiteSpace(lp.GetString()))
                        _engine.Config.LaunchProfile = lp.GetString()!.Trim();
                    if (root.TryGetProperty("consoleMode", out var cmSave) && !string.IsNullOrWhiteSpace(cmSave.GetString()))
                    {
                        _engine.Config.ConsoleMode = EnvyEngine.NormalizeConsoleFlag(cmSave.GetString()!);
                        _engine.Config.ConsoleModeOverride = true;
                    }
                    if (root.TryGetProperty("customArgs", out var ca)) _engine.Config.CustomArgs = (ca.GetString() ?? "").Trim();
                    if (root.TryGetProperty("serverAddress", out var sa) && !string.IsNullOrWhiteSpace(sa.GetString()))
                        _engine.Config.ServerAddress = sa.GetString()!.Trim();
                    if (root.TryGetProperty("mirrorUrl", out var mu) && !string.IsNullOrWhiteSpace(mu.GetString()))
                        _engine.Config.MirrorManifestUrl = mu.GetString()!.Trim();
                    if (root.TryGetProperty("autoSync", out var av) && (av.ValueKind == JsonValueKind.True || av.ValueKind == JsonValueKind.False))
                        _engine.Config.AutoSyncBeforeLaunch = av.GetBoolean();
                    if (root.TryGetProperty("sixmLauncherPath", out var sp))
                        _engine.Config.SixMLauncherPath = (sp.GetString() ?? "").Trim();
                    if (root.TryGetProperty("syncSixMBeforeLaunch", out var ss) && (ss.ValueKind == JsonValueKind.True || ss.ValueKind == JsonValueKind.False))
                        _engine.Config.SyncSixMBeforeLaunch = ss.GetBoolean();
                    _engine.SaveConfig();
                    _engine.WriteSixMSettings();
                    PostToUi(new { type = "toast", text = "Settings saved & synced with FasterMP Launcher!" });
                    await PushStateAsync();
                    break;
                case "verify":
                    if (_busy) return;
                    _busy = true;
                    try
                    {
                        var res = await _engine.VerifyAndSyncModsAsync(
                            downloadMissing: true,
                            (pct, msg) => PostToUi(new { type = "progress", pct, text = msg }));
                        PostToUi(new { type = "done", ok = res.AllReady, text = res.Summary });
                        await PushStateAsync();
                    }
                    finally { _busy = false; }
                    break;
                case "launch":
                    if (_busy) return;
                    _busy = true;
                    try
                    {
                        _engine.Config.DefaultMode = "free";
                        _engine.SaveConfig();

                        var (ok, msg) = await _engine.LaunchAndJoinAsync(
                            "free",
                            (pct, txt) => PostToUi(new { type = "progress", pct, text = txt }));
                        PostToUi(new { type = "done", ok, text = msg });
                    }
                    finally { _busy = false; }
                    break;
            }
        }
        catch (Exception ex)
        {
            PostToUi(new { type = "toast", text = "Error: " + ex.Message, ok = false });
        }
    }

    private void BrowseAndSyncAmericasLauncher()
    {
        using var dlg = new FolderBrowserDialog
        {
            Description = "Select your AmericasLauncher directory (e.g. AmericasLauncher-v3.4.7-win-x64)",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = false
        };
        if (!string.IsNullOrWhiteSpace(_engine.Config.AmericasLauncherDir) && Directory.Exists(_engine.Config.AmericasLauncherDir))
            dlg.InitialDirectory = _engine.Config.AmericasLauncherDir;

        if (dlg.ShowDialog(this) == DialogResult.OK)
        {
            var (ok, msg) = _engine.SyncFromAmericasLauncher(dlg.SelectedPath);
            PostToUi(new { type = "toast", text = msg, ok });
        }
    }

    private void BrowseFile(string title, bool isRunner)
    {
        using var dlg = new OpenFileDialog
        {
            Title = title,
            Filter = "Executables (*.exe)|*.exe|All Files (*.*)|*.*",
            CheckFileExists = true
        };
        var current = isRunner ? _engine.Config.RunnerPath : _engine.Config.GameExePath;
        if (!string.IsNullOrWhiteSpace(current) && File.Exists(current))
            dlg.InitialDirectory = Path.GetDirectoryName(current);

        if (dlg.ShowDialog(this) == DialogResult.OK)
        {
            if (isRunner) _engine.Config.RunnerPath = dlg.FileName;
            else _engine.Config.GameExePath = dlg.FileName;
            _engine.SaveConfig();
            _engine.WriteSixMSettings();
            PostToUi(new { type = "toast", text = (isRunner ? "Runner" : "Game") + " selected: " + Path.GetFileName(dlg.FileName) });
        }
    }

    private void BrowseSixMLauncher()
    {
        using var dlg = new OpenFileDialog
        {
            Title = "Select FasterMP Windows Launcher (sixm-launcher.exe)",
            Filter = "FasterMP Launcher (sixm-launcher.exe)|sixm-launcher.exe|Executables (*.exe)|*.exe|All Files (*.*)|*.*",
            CheckFileExists = true
        };
        if (!string.IsNullOrWhiteSpace(_engine.Config.SixMLauncherPath) && File.Exists(_engine.Config.SixMLauncherPath))
            dlg.InitialDirectory = Path.GetDirectoryName(_engine.Config.SixMLauncherPath);
        else if (Directory.Exists(@"E:\SixM-Windows-Launcher"))
            dlg.InitialDirectory = @"E:\SixM-Windows-Launcher";

        if (dlg.ShowDialog(this) == DialogResult.OK)
        {
            _engine.Config.SixMLauncherPath = dlg.FileName;
            _engine.SaveConfig();
            _engine.WriteSixMSettings();
            PostToUi(new { type = "toast", text = "Linked FasterMP Launcher: " + dlg.FileName });
        }
    }
}

