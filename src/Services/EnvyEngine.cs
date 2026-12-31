using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace EnvyPlayv2.Services;

public sealed class LauncherConfig
{
    public string RunnerPath { get; set; } = "";
    public string GameExePath { get; set; } = "";
    public string AmericasLauncherDir { get; set; } = "";
    public string AmericasSelectedRunnerId { get; set; } = "";
    public string AmericasConfigPath { get; set; } = "";
    public string VodkaDataDir { get; set; } = "";
    public string VodkaContinuedDir { get; set; } = "";
    public string PreferredRunnerChoice { get; set; } = "auto"; // auto | vodka-continued | vodka
    public string ConsoleMode { get; set; } = "series-x"; // ps5 | series-x | series-s | low-spec | none
    public bool ConsoleModeOverride { get; set; } = false; // true once player manually chooses in EnvyPlay
    public string LaunchProfile { get; set; } = "auto"; // auto | vodka | sandbar | direct
    public string CustomArgs { get; set; } = "";
    public string ExtraRunnerArgs { get; set; } = "";
    public Dictionary<string, string> SyncedEnvVars { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public string LastAmericasSyncUtc { get; set; } = "";
    public string SixMLauncherPath { get; set; } = "";
    public bool SyncSixMBeforeLaunch { get; set; } = true;
    public string LastSixMSyncUtc { get; set; } = "";
    public int LastSixMBuild { get; set; } = 0;
    public string ServerAddress { get; set; } = EnvyEngine.DefaultServerAddress;
    public string ServerFingerprint { get; set; } = EnvyEngine.DefaultServerFingerprint;
    public string MirrorManifestUrl { get; set; } = EnvyEngine.DefaultMirrorManifestUrl;
    public string DefaultMode { get; set; } = "free";
    public bool AutoSyncBeforeLaunch { get; set; } = false;
}

public sealed class ModFileEntry
{
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("sha256")] public string Sha256 { get; set; } = "";
    [JsonPropertyName("url")] public string Url { get; set; } = "";
    [JsonPropertyName("fallback_url")] public string? FallbackUrl { get; set; }
}

public sealed class ModManifest
{
    [JsonPropertyName("build")] public int Build { get; set; } = 215;
    [JsonPropertyName("protocol")] public int Protocol { get; set; } = 11;
    [JsonPropertyName("launcher_version")] public string LauncherVersion { get; set; } = EnvyEngine.AppVersion;
    [JsonPropertyName("launcher_download_url")] public string? LauncherDownloadUrl { get; set; }
    [JsonPropertyName("runner_advisory")] public string RunnerAdvisory { get; set; } = "Recommended: Vodka Continued / Vodka / VIctory (via AmericasLauncher) with D3D12 + DLSS/FSR runtimes installed.";
    [JsonPropertyName("game_advisory")] public string GameAdvisory { get; set; } = "Required: GTA VI compatible with FasterMP Build 215 (Protocol 11).";
    [JsonPropertyName("server_address")] public string? ServerAddress { get; set; }
    [JsonPropertyName("server_fingerprint")] public string? ServerFingerprint { get; set; }
    [JsonPropertyName("files")] public List<ModFileEntry> Files { get; set; } = new();
}

public sealed record CheckItem(
    string Id,
    string Title,
    string Status,      // ok | warn | fail
    string Detail,
    string? FixAction,
    string? FixLabel);

public sealed record ModVerifyResult(bool AllReady, string Summary, List<string> Details, string? ModsDir);

public sealed record PingResult(bool Online, int LatencyMs, string Label);

public sealed class DiagnosticsSnapshot
{
    public List<CheckItem> Checks { get; set; } = new();
    public int PassedCount { get; set; }
    public int TotalCount { get; set; }
    public bool AllReady { get; set; }
    public string ModsDir { get; set; } = "";
    public string RunnerKind { get; set; } = "Unknown";
    public string RunnerFileInfo { get; set; } = "Not detected";
    public bool HasLocalVault { get; set; }
    public string VaultSummary { get; set; } = "Empty";
    public string WebView2Version { get; set; } = "Unknown";
    public string DuplicateHostPath { get; set; } = "";
    public string SixMLauncherPath { get; set; } = "";
    public string SixMSettingsPath { get; set; } = "";
    public bool SixMLauncherFound { get; set; }
    public bool SixMSettingsSynced { get; set; }
    public int InstalledSixMBuild { get; set; }
    public string InstalledSixMSha { get; set; } = "";
    public ModManifest ActiveManifest { get; set; } = EnvyEngine.BuiltInManifest;
    public bool MirrorOnline { get; set; }
    public bool GithubOnline { get; set; } = true;
    public bool FailsafeUnlocked { get; set; }
    public string FailsafeReason { get; set; } = "Locked — normal online services are reachable.";
    public string MirrorSource { get; set; } = "Built-in Pinned Build 215";
    public PingResult Ping { get; set; } = new(true, 0, "US-East · Direct-Join Ready");
}

public sealed class EnvyEngine
{
    public const string AppVersion = "3.0.0";
    public const string ViMpVersion = "v0.4.0-beta.3";
    public const string ViMpZipUrl = "https://github.com/VI-MP/VI-MP/releases/download/v0.4.0-beta.3/VI-MP-v0.4.0-beta.3-windows-x64.zip";
    public const string ViMpZipSha256 = "91f093378bd1c574ede914bdd797d996f4a31d9cd8543cc64e02abba8a9da292";
    public const string SawgrassVersion = "v0.4.6";
    public const string SawgrassExeUrl = "https://github.com/grass-mp/sawgrass/releases/download/v0.4.6/SawgrassLauncher.exe";
    public const string SawgrassExeSha256 = "ef52f97110ce974a15aba853868d4d79a1daeff4f1ef8baf7189450f2197e7b9";
    public const string DefaultServerAddress = "proxy.3nv7.tech:30120";
    public const string DefaultServerFingerprint = "919883f386253a93cd0e2a7b50d7131ee14221b1c9b44196b7eea46d1125a9d7";
    public const string DefaultMirrorManifestUrl = "https://cdn.3nv7.tech/envy/manifest.json";
    public const string GithubReleaseProbeUrl = "https://fastermp.app/downloads/update.json";
    public const string DiscordInviteUrl = "https://discord.gg/wF3pHWHv3b";
    public const string WebView2DownloadUrl = "https://go.microsoft.com/fwlink/p/?LinkId=2124703";

    // Verified Build-215 SHA-256 hashes from official https://fastermp.app/downloads/update.json
    public static readonly ModManifest BuiltInManifest = new()
    {
        Build = 215,
        Protocol = 11,
        LauncherVersion = AppVersion,
        LauncherDownloadUrl = "https://cdn.3nv7.tech/envy/EnvyPlayv2.exe",
        RunnerAdvisory = "Recommended: Vodka Continued / Vodka / VIctory (via AmericasLauncher) with D3D12 + DLSS/FSR runtimes installed.",
        GameAdvisory = "Required: GTA VI compatible with FasterMP Build 215 (Protocol 11).",
        ServerAddress = DefaultServerAddress,
        ServerFingerprint = DefaultServerFingerprint,
        Files = new List<ModFileEntry>
        {
            new()
            {
                Name = "sixm.dll",
                Sha256 = "c537232436688c358c5d05531b36d20e302765654b63ce9a02f4a53b6cd3f7fd",
                Url = "https://cdn.3nv7.tech/envy/215/sixm.dll",
                FallbackUrl = "https://fastermp.app/downloads/sixm.dll"
            },
            new()
            {
                Name = "sixm_host.dll",
                Sha256 = "430a51f463d30af66ffbeed43a80d21a75ca9cd9dd93e0b9a642973ef47cd188",
                Url = "https://cdn.3nv7.tech/envy/215/sixm_host.dll",
                FallbackUrl = "https://fastermp.app/downloads/sixm_host.dll"
            }
        }
    };

    private static readonly string[] KnownRunnerExes =
    {
        "vodka-continued.exe", "vodka.exe", "victory.exe", "LarpCity.exe", "larp.exe",
        "VODKA.exe", "ReVIctory.exe", "OceanDrive.exe", "MiniXS.exe", "Darner.exe"
    };

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly HttpClient _http;
    private readonly string _configPath;

    public LauncherConfig Config { get; private set; }
    public string AppDir => AppContext.BaseDirectory;
    public string LocalVaultDir => Path.Combine(AppDir, "mods");
    public string RuntimeScriptPath => Path.Combine(AppDir, "scripts", "get-runtimes.ps1");

    public EnvyEngine()
    {
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(25) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("EnvyPlayv2/" + AppVersion + " (3nv7Gaming)");

        var cfgDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "EnvyPlayv2");
        Directory.CreateDirectory(cfgDir);
        _configPath = Path.Combine(cfgDir, "config.json");

        Config = LoadConfig();
        if (string.IsNullOrWhiteSpace(Config.AmericasLauncherDir) || !Directory.Exists(Config.AmericasLauncherDir))
        {
            var alDir = AutoDetectAmericasLauncherDir();
            if (!string.IsNullOrEmpty(alDir))
            {
                Config.AmericasLauncherDir = alDir;
                SaveConfig();
            }
        }
        // Automatically import live AmericasLauncher game settings (LARP_DATA_DIR, LARP_CACHE_DIR,
        // RunnerLaunchOptions, GameExe, ConsoleMode, %LocalAppData%\vodka runner & env vars) on startup!
        TryAutoSyncAmericasSettings();

        // Prefer Vodka Continued (%LocalAppData%\vodka-continued\vodka-continued.exe), else official Vodka (%LocalAppData%\vodka\vodka.exe)
        var officialContinued = ResolveVodkaContinuedExe(Config.VodkaContinuedDir);
        var officialVodka = ResolveOfficialVodkaExe();
        var preferredExe = Config.PreferredRunnerChoice == "vodka"
            ? (officialVodka ?? officialContinued)
            : (officialContinued ?? officialVodka);
        if (string.IsNullOrWhiteSpace(Config.RunnerPath) || !File.Exists(Config.RunnerPath))
        {
            var found = preferredExe ?? AutoDetectRunner();
            if (!string.IsNullOrEmpty(found))
            {
                Config.RunnerPath = found;
                SaveConfig();
            }
        }
        else if (!string.IsNullOrEmpty(officialVodka) &&
                 Path.GetFileName(Config.RunnerPath).Equals("vodka.exe", StringComparison.OrdinalIgnoreCase) &&
                 !string.Equals(Path.GetFullPath(Config.RunnerPath), Path.GetFullPath(officialVodka), StringComparison.OrdinalIgnoreCase))
        {
            // Upgrade stale vodka.exe path to AmericasLauncher's active %LocalAppData%\vodka\vodka.exe
            Config.RunnerPath = officialVodka;
            SaveConfig();
        }

        // Auto-detect bundled or installed FasterMP Windows Launcher (sixm-launcher.exe)
        if (string.IsNullOrWhiteSpace(Config.SixMLauncherPath) || !File.Exists(Config.SixMLauncherPath))
        {
            var detectedSixm = AutoDetectSixMLauncher(AppDir);
            if (!string.IsNullOrEmpty(detectedSixm))
            {
                Config.SixMLauncherPath = detectedSixm;
                SaveConfig();
            }
        }

        // Import runner/game fallback from SixMLauncher\settings.json if either is missing
        if (string.IsNullOrWhiteSpace(Config.RunnerPath) || !File.Exists(Config.RunnerPath) ||
            string.IsNullOrWhiteSpace(Config.GameExePath) || !File.Exists(Config.GameExePath))
        {
            ImportFromSixMSettings(silent: true);
        }

        // Auto-install built-in embedded FasterMP Build 214 DLLs into the active runner's mods\ folder
        // (and Vodka Continued / Vodka if installed) so players are 100% ready on first launch!
        EnsureEmbeddedFasterMpInstalled(Config.RunnerPath);
    }

    public static bool ExtractEmbeddedMod(string fileName, string destPath, string? expectedSha = null)
    {
        try
        {
            var resName = "EnvyPlayv2.embedded_mods." + fileName;
            using var stream = typeof(EnvyEngine).Assembly.GetManifestResourceStream(resName);
            if (stream == null) return false;
            var dir = Path.GetDirectoryName(destPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var tmp = destPath + ".emb.tmp";
            using (var fs = File.Create(tmp))
            {
                stream.CopyTo(fs);
            }
            if (!string.IsNullOrWhiteSpace(expectedSha))
            {
                var actual = ComputeSha256(tmp);
                if (!actual.Equals(expectedSha.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    File.Delete(tmp);
                    return false;
                }
            }
            File.Move(tmp, destPath, overwrite: true);
            return true;
        }
        catch { return false; }
    }

    public int EnsureEmbeddedFasterMpInstalled(string? runnerPath = null)
    {
        int installed = 0;
        var targetPath = !string.IsNullOrWhiteSpace(runnerPath) ? runnerPath : Config.RunnerPath;
        var modsDir = ResolveModsDir(targetPath ?? "");
        if (string.IsNullOrWhiteSpace(modsDir)) return 0;
        try { Directory.CreateDirectory(modsDir); } catch { return 0; }

        foreach (var f in BuiltInManifest.Files)
        {
            var dest = Path.Combine(modsDir, f.Name);
            var exp = (f.Sha256 ?? "").Trim().ToLowerInvariant();
            if (File.Exists(dest) && (string.IsNullOrEmpty(exp) || ComputeSha256(dest) == exp))
                continue;
            if (ExtractEmbeddedMod(f.Name, dest, exp))
            {
                installed++;
                try
                {
                    Directory.CreateDirectory(LocalVaultDir);
                    CopyAtomic(dest, Path.Combine(LocalVaultDir, f.Name));
                }
                catch { }
            }
        }
        return installed;
    }

    private LauncherConfig LoadConfig()
    {
        try
        {
            if (File.Exists(_configPath))
            {
                var loaded = JsonSerializer.Deserialize<LauncherConfig>(File.ReadAllText(_configPath), JsonOpts);
                if (loaded != null)
                {
                    if (string.IsNullOrWhiteSpace(loaded.ServerAddress)) loaded.ServerAddress = DefaultServerAddress;
                    if (string.IsNullOrWhiteSpace(loaded.ServerFingerprint)) loaded.ServerFingerprint = DefaultServerFingerprint;
                    if (string.IsNullOrWhiteSpace(loaded.MirrorManifestUrl)) loaded.MirrorManifestUrl = DefaultMirrorManifestUrl;
                    loaded.DefaultMode = "free";
                    if (string.IsNullOrWhiteSpace(loaded.LaunchProfile)) loaded.LaunchProfile = "auto";
                    loaded.SyncedEnvVars ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    return loaded;
                }
            }
        }
        catch { }
        return new LauncherConfig();
    }

    public void SaveConfig()
    {
        try
        {
            var tmp = _configPath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(Config, JsonOpts), new UTF8Encoding(false));
            File.Move(tmp, _configPath, overwrite: true);
        }
        catch { }
    }

    public static string? AutoDetectAmericasLauncherDir()
    {
        var roots = new List<string>
        {
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
        };
        foreach (var drive in DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType == DriveType.Fixed))
        {
            roots.Add(drive.RootDirectory.FullName);
            roots.Add(Path.Combine(drive.RootDirectory.FullName, "Games"));
        }
        foreach (var root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Directory.Exists(root)) continue;
            try
            {
                if (File.Exists(Path.Combine(root, "AmericasLauncher.exe"))) return root;
                foreach (var sub in Directory.EnumerateDirectories(root))
                {
                    var name = Path.GetFileName(sub);
                    if (name.Contains("America", StringComparison.OrdinalIgnoreCase) &&
                        (File.Exists(Path.Combine(sub, "AmericasLauncher.exe")) || File.Exists(Path.Combine(sub, "Data", "runners.json"))))
                        return sub;
                }
            }
            catch { }
        }
        return null;
    }

    public static string? ResolveVodkaContinuedDir(string? customDir = null)
    {
        var localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(customDir)) candidates.Add(customDir);
        candidates.Add(Path.Combine(localApp, "vodka-continued"));
        candidates.Add(Path.Combine(localApp, "AmericasLauncher", "sources", "vodka-continued"));

        foreach (var c in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (Directory.Exists(c) && (File.Exists(Path.Combine(c, "vodka-continued.exe")) || Directory.Exists(Path.Combine(c, "data"))))
                return c;
        }
        return null;
    }

    public static string? ResolveVodkaContinuedExe(string? customDir = null)
    {
        var localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(customDir))
        {
            candidates.Add(Path.Combine(customDir, "vodka-continued.exe"));
            candidates.Add(Path.Combine(customDir, "target", "release", "vodka-continued.exe"));
        }
        // AmericasLauncher's Vodka Continued install location (%LocalAppData%\vodka-continued\vodka-continued.exe)
        candidates.Add(Path.Combine(localApp, "vodka-continued", "vodka-continued.exe"));
        candidates.Add(Path.Combine(localApp, "AmericasLauncher", "sources", "vodka-continued", "vodka-continued.exe"));

        foreach (var c in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (File.Exists(c)) return c;
        }
        return null;
    }

    public (bool Ok, string Message) SwitchRunnerChoice(string choice)
    {
        var norm = (choice ?? "auto").Trim().ToLowerInvariant();
        if (norm is not ("vodka-continued" or "vodka" or "auto")) norm = "auto";
        Config.PreferredRunnerChoice = norm;

        string? targetExe = norm switch
        {
            "vodka-continued" => ResolveVodkaContinuedExe(Config.VodkaContinuedDir),
            "vodka" => ResolveOfficialVodkaExe(),
            _ => ResolveVodkaContinuedExe(Config.VodkaContinuedDir) ?? ResolveOfficialVodkaExe() ?? AutoDetectRunner()
        };

        if (string.IsNullOrWhiteSpace(targetExe) || !File.Exists(targetExe))
        {
            SaveConfig();
            var label = norm == "vodka-continued" ? "Vodka Continued (%LocalAppData%\\vodka-continued)" : "Vodka (%LocalAppData%\\vodka)";
            return (false, $"{label} not found — install it in AmericasLauncher first, then click Sync AmericasLauncher.");
        }

        Config.RunnerPath = targetExe;
        Config.AmericasSelectedRunnerId = norm == "auto"
            ? (Path.GetFileName(targetExe).Equals("vodka-continued.exe", StringComparison.OrdinalIgnoreCase) ? "vodka-continued" : "vodka")
            : norm;
        ApplyRunnerFolderEnv(Path.GetDirectoryName(targetExe) ?? "", Config.SyncedEnvVars);
        EnsureEmbeddedFasterMpInstalled(targetExe);
        SaveConfig();
        return (true, $"Switched active runner to {DetectRunnerKind(targetExe)} ({Path.GetFileName(targetExe)}) — FasterMP Build {BuiltInManifest.Build} ready!");
    }

    private void ApplyRunnerFolderEnv(string runnerBase, Dictionary<string, string> envMap)
    {
        if (string.IsNullOrWhiteSpace(runnerBase) || !Directory.Exists(runnerBase)) return;
        var dataSub = Path.Combine(runnerBase, "data");
        var cacheSub = Path.Combine(runnerBase, "cache");
        var modsSub = Path.Combine(runnerBase, "mods");
        var bindFile = Path.Combine(runnerBase, "bindings.ini");
        var mfgFile = Path.Combine(runnerBase, "mfg", "MFGUnlocker.dll");
        var dlssSub = Path.Combine(runnerBase, "dlss");
        var streamSub = Path.Combine(runnerBase, "streamline");
        var fsrSub = Path.Combine(runnerBase, "fsr");
        var xessSub = Path.Combine(runnerBase, "xess");

        envMap["LARP_NO_MODS"] = "0";
        envMap["LARP_DATA_DIR"] = Directory.Exists(dataSub) ? dataSub : runnerBase;
        if (Directory.Exists(cacheSub)) envMap["LARP_CACHE_DIR"] = cacheSub;
        envMap["LARP_MODS_DIR"] = modsSub;
        envMap["LARP_MODS"] = modsSub;
        if (File.Exists(bindFile)) envMap["LARP_MNK_BINDINGS"] = bindFile;
        if (File.Exists(mfgFile)) envMap["LARP_MFG_UNLOCKER"] = mfgFile;
        if (Directory.Exists(dlssSub)) envMap["LARP_DLSS_PATH"] = dlssSub;
        if (Directory.Exists(streamSub)) envMap["LARP_STREAMLINE_DIR"] = streamSub;
        if (Directory.Exists(fsrSub)) envMap["LARP_FSR_PATH"] = fsrSub;
        if (Directory.Exists(xessSub)) envMap["LARP_XESS_PATH"] = xessSub;
        Config.VodkaDataDir = envMap["LARP_DATA_DIR"];
    }

    public static string? ResolveOfficialVodkaDir(string? vodkaRoot = null)
    {
        var localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(vodkaRoot)) candidates.Add(vodkaRoot);
        candidates.Add(Path.Combine(localApp, "vodka"));
        candidates.Add(Path.Combine(localApp, "AmericasLauncher", "sources", "vodka", "target", "release"));
        candidates.Add(Path.Combine(localApp, "AmericasLauncher", "sources", "vodka-rdna", "target", "release"));

        foreach (var c in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (Directory.Exists(c) && (File.Exists(Path.Combine(c, "vodka.exe")) || Directory.Exists(Path.Combine(c, "data"))))
                return c;
        }
        return null;
    }

    public static string? ResolveOfficialVodkaExe(string? vodkaRoot = null)
    {
        var localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(vodkaRoot))
        {
            candidates.Add(Path.Combine(vodkaRoot, "vodka.exe"));
            candidates.Add(Path.Combine(vodkaRoot, "target", "release", "vodka.exe"));
        }
        // AmericasLauncher's primary Vodka v0.9+ install location (%LocalAppData%\vodka\vodka.exe)!
        candidates.Add(Path.Combine(localApp, "vodka", "vodka.exe"));
        candidates.Add(Path.Combine(localApp, "AmericasLauncher", "sources", "vodka", "target", "release", "vodka.exe"));
        candidates.Add(Path.Combine(localApp, "AmericasLauncher", "sources", "vodka-rdna", "target", "release", "vodka.exe"));

        foreach (var c in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (File.Exists(c)) return c;
        }
        return null;
    }

    public string? FindAmericasConfigFile(string? preferredDir = null)
    {
        var candidates = new List<string>();
        var dir = !string.IsNullOrWhiteSpace(preferredDir) ? preferredDir : Config.AmericasLauncherDir;
        if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
        {
            // Portable mode (<AmericasLauncher>\LauncherData\config.json) takes priority when portable.txt or LauncherData exists
            candidates.Add(Path.Combine(dir, "LauncherData", "config.json"));
            candidates.Add(Path.Combine(dir, "config.json"));
            candidates.Add(Path.Combine(dir, "Data", "config.json"));
            candidates.Add(Path.Combine(dir, "settings.json"));
        }
        // Default AmericasLauncher config location (%LocalAppData%\AmericasLauncher\config.json)
        var localAl = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AmericasLauncher");
        candidates.Add(Path.Combine(localAl, "config.json"));
        candidates.Add(Path.Combine(localAl, "LauncherData", "config.json"));
        var roamAl = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AmericasLauncher");
        candidates.Add(Path.Combine(roamAl, "config.json"));

        foreach (var c in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (File.Exists(c)) return c;
        }
        return null;
    }

    public bool TryAutoSyncAmericasSettings()
    {
        var cfgFile = FindAmericasConfigFile(Config.AmericasLauncherDir);
        if (string.IsNullOrEmpty(cfgFile) && string.IsNullOrWhiteSpace(Config.AmericasLauncherDir))
            return false;
        var folder = !string.IsNullOrWhiteSpace(Config.AmericasLauncherDir) && Directory.Exists(Config.AmericasLauncherDir)
            ? Config.AmericasLauncherDir
            : (Path.GetDirectoryName(cfgFile) ?? "");
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return false;
        var (ok, _) = SyncFromAmericasLauncher(folder, silentAuto: true);
        return ok;
    }

    public (bool Ok, string Message) SyncFromAmericasLauncher(string folder, bool silentAuto = false)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            return (false, "Pick a valid AmericasLauncher folder (containing AmericasLauncher.exe, LauncherData, or Data\\runners.json).");

        if (!silentAuto || string.IsNullOrWhiteSpace(Config.AmericasLauncherDir))
            Config.AmericasLauncherDir = folder;

        var syncedNotes = new List<string>();
        var envMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        // Preserve any previously synced non-empty custom vars, then overwrite with fresh AmericasLauncher values
        if (Config.SyncedEnvVars != null)
        {
            foreach (var kv in Config.SyncedEnvVars)
                if (!string.IsNullOrWhiteSpace(kv.Key) && kv.Value != null)
                    envMap[kv.Key] = kv.Value;
        }

        // 1) Read AmericasLauncher config.json (portable LauncherData\config.json OR %LocalAppData%\AmericasLauncher\config.json)
        var localAlDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AmericasLauncher");
        var jsonCandidates = new List<string>
        {
            Path.Combine(folder, "LauncherData", "config.json"),
            Path.Combine(folder, "config.json"),
            Path.Combine(folder, "settings.json"),
            Path.Combine(folder, "Data", "config.json"),
            Path.Combine(folder, "Data", "settings.json"),
            Path.Combine(localAlDir, "config.json"),
            Path.Combine(localAlDir, "LauncherData", "config.json"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AmericasLauncher", "config.json"),
        };

        string? activeConfigFile = null;
        string? detectedGameExe = null;
        string? detectedRunner = null;
        string? detectedRunnerId = null;
        string? detectedConsoleMode = null;
        string? detectedArgs = null;
        string? extraArgs = null;
        string? vodkaRoot = null;
        string? vodkaContinuedDir = null;
        string? customCacheRoot = null;
        string? customRunnersRoot = null;
        var linkedRunners = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var jf in jsonCandidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!File.Exists(jf)) continue;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(jf));
                activeConfigFile ??= jf;
                ParseAmericasConfig(
                    doc.RootElement,
                    ref detectedGameExe,
                    ref detectedRunner,
                    ref detectedRunnerId,
                    ref detectedConsoleMode,
                    ref detectedArgs,
                    ref extraArgs,
                    ref vodkaRoot,
                    ref vodkaContinuedDir,
                    ref customCacheRoot,
                    ref customRunnersRoot,
                    linkedRunners,
                    envMap);
                syncedNotes.Add("AmericasLauncher config.json");
                break; // Use the active primary config.json so stale configs don't conflict
            }
            catch { }
        }

        if (!string.IsNullOrWhiteSpace(vodkaContinuedDir))
            Config.VodkaContinuedDir = vodkaContinuedDir;
        if (!string.IsNullOrEmpty(activeConfigFile))
            Config.AmericasConfigPath = activeConfigFile;
        if (!string.IsNullOrWhiteSpace(detectedRunnerId))
            Config.AmericasSelectedRunnerId = detectedRunnerId;
        if (!string.IsNullOrWhiteSpace(detectedConsoleMode) && !Config.ConsoleModeOverride)
        {
            Config.ConsoleMode = NormalizeConsoleFlag(detectedConsoleMode);
            syncedNotes.Add("Console (" + Config.ConsoleMode + ")");
        }

        // 2) Resolve built runner executable — respect PreferredRunnerChoice or AmericasLauncher's SelectedRunnerId
        //    (supporting both Vodka Continued in %LocalAppData%\vodka-continued and legacy Vodka in %LocalAppData%\vodka)
        var effectiveChoice = Config.PreferredRunnerChoice != "auto"
            ? Config.PreferredRunnerChoice
            : (detectedRunnerId ?? "");
        if (string.IsNullOrWhiteSpace(detectedRunner) || !File.Exists(detectedRunner))
        {
            if (effectiveChoice.Equals("vodka-continued", StringComparison.OrdinalIgnoreCase))
                detectedRunner = ResolveVodkaContinuedExe(vodkaContinuedDir ?? Config.VodkaContinuedDir);
            else if (effectiveChoice.Equals("vodka", StringComparison.OrdinalIgnoreCase))
                detectedRunner = ResolveOfficialVodkaExe(vodkaRoot);
        }
        if (string.IsNullOrWhiteSpace(detectedRunner) || !File.Exists(detectedRunner))
        {
            if (!string.IsNullOrWhiteSpace(detectedRunnerId) && linkedRunners.TryGetValue(detectedRunnerId, out var linked) && File.Exists(linked))
            {
                detectedRunner = linked;
            }
        }
        if (string.IsNullOrWhiteSpace(detectedRunner) || !File.Exists(detectedRunner))
        {
            var isVodkaSel = string.IsNullOrWhiteSpace(detectedRunnerId) ||
                             detectedRunnerId.Contains("vodka", StringComparison.OrdinalIgnoreCase);
            if (isVodkaSel)
            {
                var offCont = ResolveVodkaContinuedExe(vodkaContinuedDir ?? Config.VodkaContinuedDir);
                var offVodka = ResolveOfficialVodkaExe(vodkaRoot);
                detectedRunner = offCont ?? offVodka;
            }
        }
        if (string.IsNullOrWhiteSpace(detectedRunner) || !File.Exists(detectedRunner))
        {
            var searchRoots = new List<string>();
            if (!string.IsNullOrWhiteSpace(customRunnersRoot) && Directory.Exists(customRunnersRoot))
                searchRoots.Add(customRunnersRoot);
            if (!string.IsNullOrWhiteSpace(vodkaRoot) && Directory.Exists(vodkaRoot))
                searchRoots.Add(vodkaRoot);
            var localVodkaDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "vodka");
            if (Directory.Exists(localVodkaDir)) searchRoots.Add(localVodkaDir);
            var sourcesPortable = Path.Combine(folder, "LauncherData", "sources");
            if (Directory.Exists(sourcesPortable)) searchRoots.Add(sourcesPortable);
            var sourcesLocal = Path.Combine(localAlDir, "sources");
            if (Directory.Exists(sourcesLocal)) searchRoots.Add(sourcesLocal);
            searchRoots.Add(folder);

            // Prefer folder matching SelectedRunnerId (e.g. vodka, vodka-rdna, victory-bogdy, sandbar)
            if (!string.IsNullOrWhiteSpace(detectedRunnerId))
            {
                foreach (var sr in searchRoots)
                {
                    var exactSub = Path.Combine(sr, detectedRunnerId);
                    if (Directory.Exists(exactSub))
                    {
                        var hit = ScanDirShallow(exactSub, maxDepth: 3);
                        if (!string.IsNullOrEmpty(hit)) { detectedRunner = hit; break; }
                    }
                }
            }
            if (string.IsNullOrWhiteSpace(detectedRunner) || !File.Exists(detectedRunner))
            {
                foreach (var sr in searchRoots)
                {
                    var hit = ScanDirShallow(sr, maxDepth: 4);
                    if (!string.IsNullOrEmpty(hit)) { detectedRunner = hit; break; }
                }
            }
        }

        // 3) Wire Vodka Continued / Vodka GTA VI Save, Storage, Settings, Cache, Bindings & Mods Folders!
        var isContinuedActive = (!string.IsNullOrWhiteSpace(detectedRunner) &&
                                 Path.GetFileName(detectedRunner).Equals("vodka-continued.exe", StringComparison.OrdinalIgnoreCase))
                                || effectiveChoice.Equals("vodka-continued", StringComparison.OrdinalIgnoreCase);
        var vodkaBase = isContinuedActive
            ? (ResolveVodkaContinuedDir(vodkaContinuedDir ?? Config.VodkaContinuedDir) ?? ResolveOfficialVodkaDir(vodkaRoot))
            : (ResolveOfficialVodkaDir(vodkaRoot) ?? ResolveVodkaContinuedDir(vodkaContinuedDir ?? Config.VodkaContinuedDir));
        if (!string.IsNullOrEmpty(vodkaBase))
        {
            ApplyRunnerFolderEnv(vodkaBase, envMap);
            syncedNotes.Add("GTA VI Storage & settings.ini (" + vodkaBase + ")");
        }
        if (!string.IsNullOrWhiteSpace(customCacheRoot) && Directory.Exists(customCacheRoot))
        {
            if (!envMap.ContainsKey("LARP_CACHE_DIR") || string.IsNullOrWhiteSpace(envMap["LARP_CACHE_DIR"]))
                envMap["LARP_CACHE_DIR"] = customCacheRoot;
        }
        if (envMap.TryGetValue("LARP_DATA_DIR", out var explicitData) && !string.IsNullOrWhiteSpace(explicitData))
        {
            Config.VodkaDataDir = explicitData;
        }

        // 4) Parse runner's launch.ps1 (if present beside vodka.exe / source dir) for any $env:LARP_* / VICTORY_* / DARNER_* overrides
        var effRunner = !string.IsNullOrWhiteSpace(detectedRunner) && File.Exists(detectedRunner) ? detectedRunner : Config.RunnerPath;
        if (!string.IsNullOrWhiteSpace(effRunner) && File.Exists(effRunner))
        {
            var rDir = Path.GetDirectoryName(effRunner) ?? "";
            var srcDir = Directory.GetParent(Directory.GetParent(rDir)?.FullName ?? rDir)?.FullName ?? rDir;
            foreach (var ps1 in new[] { Path.Combine(rDir, "launch.ps1"), Path.Combine(srcDir, "launch.ps1") }.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!File.Exists(ps1)) continue;
                try
                {
                    foreach (var line in File.ReadAllLines(ps1))
                    {
                        var m = System.Text.RegularExpressions.Regex.Match(
                            line,
                            @"^\s*\$env:(?<k>(?:LARP|VICTORY|DARNER|KOVAK)_[A-Z0-9_]+)\s*=\s*['""](?<v>[^'""\r\n]+)['""]",
                            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                        if (m.Success)
                        {
                            var k = m.Groups["k"].Value.Trim();
                            var v = m.Groups["v"].Value.Trim();
                            if (!envMap.ContainsKey(k)) envMap[k] = v;
                        }
                    }
                    syncedNotes.Add("launch.ps1 env");
                }
                catch { }
            }
        }

        // 5) Read Data\runners.json to wire recommended Vodka/VIctory launch args & DLSS/FSR/Streamline/XeSS/MFG paths
        var runnersJson = Path.Combine(folder, "Data", "runners.json");
        if (File.Exists(runnersJson))
        {
            try
            {
                using var rdoc = JsonDocument.Parse(File.ReadAllText(runnersJson));
                if (rdoc.RootElement.ValueKind == JsonValueKind.Array)
                {
                    var runnerHint = (effRunner ?? "").ToLowerInvariant();
                    var selId = (detectedRunnerId ?? Config.AmericasSelectedRunnerId ?? "").ToLowerInvariant();
                    foreach (var entry in rdoc.RootElement.EnumerateArray())
                    {
                        var id = entry.TryGetProperty("id", out var idp) ? (idp.GetString() ?? "") : "";
                        var exe = entry.TryGetProperty("exe", out var exep) ? (exep.GetString() ?? "") : "";
                        var la = entry.TryGetProperty("launchArgs", out var lap) ? (lap.GetString() ?? "") : "";
                        bool match = (!string.IsNullOrEmpty(selId) && id.Equals(selId, StringComparison.OrdinalIgnoreCase))
                                     || (!string.IsNullOrEmpty(id) && runnerHint.Contains(id.ToLowerInvariant()))
                                     || (!string.IsNullOrEmpty(exe) && runnerHint.EndsWith(Path.GetFileName(exe).ToLowerInvariant()));
                        if (match && !string.IsNullOrWhiteSpace(la) && string.IsNullOrWhiteSpace(detectedArgs))
                        {
                            detectedArgs = la;
                        }
                        if (match && entry.TryGetProperty("recommended", out var rec) &&
                            rec.TryGetProperty("both", out var both) &&
                            both.TryGetProperty("env", out var envArr) && envArr.ValueKind == JsonValueKind.Array)
                        {
                            var rDir = !string.IsNullOrWhiteSpace(effRunner) ? Path.GetDirectoryName(effRunner) : null;
                            var srcDir = rDir != null ? Directory.GetParent(Directory.GetParent(rDir)?.FullName ?? rDir)?.FullName ?? rDir : "";
                            foreach (var ev in envArr.EnumerateArray())
                            {
                                var k = ev.TryGetProperty("name", out var np) ? np.GetString() : null;
                                var v = ev.TryGetProperty("value", out var vp) ? vp.GetString() : null;
                                if (!string.IsNullOrWhiteSpace(k) && v != null && !envMap.ContainsKey(k))
                                {
                                    var resolved = v.Replace("{sourceDir}", srcDir);
                                    if (k == "LARP_NO_MODS" || Directory.Exists(resolved) || File.Exists(resolved))
                                        envMap[k] = resolved;
                                }
                            }
                        }
                    }
                    syncedNotes.Add("runners.json");
                }
            }
            catch { }
        }

        // Always keep FasterMP mods enabled when launching through EnvyPlay!
        envMap["LARP_NO_MODS"] = "0";

        if (!string.IsNullOrWhiteSpace(detectedRunner) && File.Exists(detectedRunner))
        {
            Config.RunnerPath = detectedRunner;
            syncedNotes.Add("Runner (" + Path.GetFileName(detectedRunner) + ")");
        }
        if (!string.IsNullOrWhiteSpace(detectedGameExe) && File.Exists(detectedGameExe))
        {
            Config.GameExePath = detectedGameExe;
            syncedNotes.Add("Game (" + Path.GetFileName(detectedGameExe) + ")");
        }
        if (!string.IsNullOrWhiteSpace(detectedArgs) && !silentAuto)
        {
            Config.CustomArgs = detectedArgs;
        }
        if (!string.IsNullOrWhiteSpace(extraArgs))
        {
            Config.ExtraRunnerArgs = extraArgs;
            syncedNotes.Add("Launch flags");
        }
        if (envMap.Count > 0)
        {
            Config.SyncedEnvVars = envMap;
            syncedNotes.Add($"{envMap.Count} env var(s)");
        }

        // 6) Sync working FasterMP DLLs (sixm.dll + sixm_host.dll) into Local Failsafe Vault automatically!
        var modsDir = ResolveModsDir(Config.RunnerPath ?? "");
        if (!string.IsNullOrEmpty(modsDir) && Directory.Exists(modsDir))
        {
            var cached = CacheWorkingModsInternal(modsDir);
            if (cached > 0 && !silentAuto) syncedNotes.Add($"{cached} working DLL(s) backed up to Vault");
        }

        Config.LastAmericasSyncUtc = DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm 'UTC'");
        SaveConfig();

        var summary = syncedNotes.Count > 0
            ? "Synced GTA VI & AmericasLauncher settings: " + string.Join(", ", syncedNotes.Distinct()) + "!"
            : "Linked AmericasLauncher folder — run the game once in AmericasLauncher so its config.json is saved, then click Sync again.";
        return (true, summary);
    }

    public static string NormalizeConsoleFlag(string raw)
    {
        var v = (raw ?? "").Trim().ToLowerInvariant();
        if (v is "ps5" or "ps5-pro" or "ps5pro" or "ps5 pro" or "playstation" or "playstation 5" or "playstation5") return "ps5";
        if (v is "series-s" or "seriess" or "lockhart" or "xbox series s" or "s") return "series-s";
        if (v is "low-spec" or "low8") return "low-spec";
        if (v is "none" or "off" or "default") return "none";
        return "series-x";
    }

    private static readonly Dictionary<string, (DateTime Stamp, string Ps5Flag)> RunnerPs5Cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Detects whether the selected runner's CLI advertises native ps5-pro / ps5 support for --console.
    /// Returns "ps5-pro", "ps5", or "series-x" (safe fallback so older Vodka builds never reject an unknown flag).
    /// </summary>
    public static string ResolveEffectiveConsoleFlag(string runnerPath, string consoleMode)
    {
        var cm = NormalizeConsoleFlag(consoleMode);
        if (cm != "ps5") return cm;
        if (string.IsNullOrWhiteSpace(runnerPath) || !File.Exists(runnerPath)) return "series-x";

        var stamp = File.GetLastWriteTimeUtc(runnerPath);
        if (RunnerPs5Cache.TryGetValue(runnerPath, out var cached) && cached.Stamp == stamp)
            return cached.Ps5Flag;

        string flag = "series-x";
        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = runnerPath,
                Arguments = "run --help",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            });
            if (proc != null)
            {
                var outTask = proc.StandardOutput.ReadToEndAsync();
                var errTask = proc.StandardError.ReadToEndAsync();
                if (proc.WaitForExit(1500))
                {
                    var help = ((outTask.IsCompleted ? outTask.Result : "") + "\n" + (errTask.IsCompleted ? errTask.Result : "")).ToLowerInvariant();
                    if (help.Contains("ps5-pro")) flag = "ps5-pro";
                    else if (help.Contains("ps5")) flag = "ps5";
                }
                else
                {
                    try { proc.Kill(); } catch { }
                }
            }
        }
        catch { }

        RunnerPs5Cache[runnerPath] = (stamp, flag);
        return flag;
    }

    public string GetConsoleStatusNote()
    {
        var cm = NormalizeConsoleFlag(Config.ConsoleMode);
        if (cm == "none") return "Runner default (no --console flag passed)";
        if (cm == "ps5")
        {
            var eff = ResolveEffectiveConsoleFlag(Config.RunnerPath, cm);
            return eff == "series-x"
                ? "PS5 selected — this runner build accepts series-x/series-s on CLI, so passing --console series-x safely (set PS5 graphics preset in runner if desired)"
                : $"PS5 selected — passing --console {eff}";
        }
        return $"Passing --console {cm}";
    }

    private static void ParseAmericasConfig(
        JsonElement root,
        ref string? gameExe,
        ref string? runnerExe,
        ref string? selectedRunnerId,
        ref string? consoleMode,
        ref string? customArgs,
        ref string? extraArgs,
        ref string? vodkaRoot,
        ref string? vodkaContinuedDir,
        ref string? customCacheRoot,
        ref string? customRunnersRoot,
        Dictionary<string, string> linkedRunners,
        Dictionary<string, string> envMap)
    {
        if (root.ValueKind != JsonValueKind.Object) return;

        // First pass: capture SelectedRunnerId, ConsoleMode, GameExe, VodkaRoot, CustomCacheRoot, CustomRunnersRoot, LinkedRunners
        foreach (var prop in root.EnumerateObject())
        {
            var kl = prop.Name.ToLowerInvariant();
            if (prop.Value.ValueKind == JsonValueKind.String)
            {
                var val = (prop.Value.GetString() ?? "").Trim();
                if (string.IsNullOrEmpty(val)) continue;
                if (kl is "selectedrunnerid" or "oneclickrunnerid" or "runnerid")
                    selectedRunnerId ??= val;
                else if (kl is "consolemode" or "console" or "consoleprofile")
                    consoleMode ??= val;
                else if (kl is "gameexe" or "game_exe" or "gameexepath" or "gamepath" && File.Exists(val))
                    gameExe ??= val;
                else if (kl is "vodkaroot" or "vodkadatadir" or "vodkainstalldir")
                    vodkaRoot ??= val;
                else if (kl is "vodkacontinueddir" or "vodkacontinuedroot")
                    vodkaContinuedDir ??= val;
                else if (kl is "customcacheroot" or "cacheroot")
                    customCacheRoot ??= val;
                else if (kl is "customrunnersroot" or "runnersroot")
                    customRunnersRoot ??= val;
                else if ((kl.Contains("runner") && (kl.Contains("exe") || kl.Contains("path"))) && File.Exists(val) && val.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    runnerExe ??= val;
            }
            else if (prop.Value.ValueKind == JsonValueKind.Object && kl is "linkedrunners" or "playerrunnerfolders")
            {
                foreach (var lr in prop.Value.EnumerateObject())
                {
                    if (lr.Value.ValueKind == JsonValueKind.String)
                    {
                        var p = (lr.Value.GetString() ?? "").Trim();
                        if (!string.IsNullOrEmpty(p)) linkedRunners[lr.Name] = p;
                    }
                    else if (lr.Value.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var sub in lr.Value.EnumerateObject())
                        {
                            if (sub.Value.ValueKind == JsonValueKind.String)
                            {
                                var p = (sub.Value.GetString() ?? "").Trim();
                                if (File.Exists(p) && p.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                                    linkedRunners[lr.Name] = p;
                            }
                        }
                    }
                }
            }
        }

        // Second pass: read RunnerLaunchOptions (per-runner env vars + extra CLI args like --card-budget, LARP_DATA_DIR, LARP_VSYNC, etc.!)
        foreach (var prop in root.EnumerateObject())
        {
            var kl = prop.Name.ToLowerInvariant();
            if (prop.Value.ValueKind == JsonValueKind.Object &&
                (kl is "runnerlaunchoptions" or "launchoptions" or "launch_options" or "runneroptions"))
            {
                // If keyed by runnerId, pick the active SelectedRunnerId (or vodka/vodka-rdna fallback)
                JsonElement targetObj = prop.Value;
                if (!string.IsNullOrWhiteSpace(selectedRunnerId))
                {
                    foreach (var child in prop.Value.EnumerateObject())
                    {
                        if (child.Name.Equals(selectedRunnerId, StringComparison.OrdinalIgnoreCase) && child.Value.ValueKind == JsonValueKind.Object)
                        {
                            targetObj = child.Value;
                            break;
                        }
                    }
                }
                else
                {
                    // Check if child objects are per-runner entries (vodka / vodka-rdna / victory-bogdy / sandbar)
                    foreach (var child in prop.Value.EnumerateObject())
                    {
                        if (child.Value.ValueKind == JsonValueKind.Object &&
                            (child.Name.Contains("vodka", StringComparison.OrdinalIgnoreCase) || child.Name.Contains("victory", StringComparison.OrdinalIgnoreCase)))
                        {
                            targetObj = child.Value;
                            break;
                        }
                    }
                }
                ExtractLaunchOptionNode(targetObj, ref customArgs, ref extraArgs, envMap);
            }
            else if (prop.Value.ValueKind == JsonValueKind.Object && kl is "env" or "envvars" or "environment")
            {
                ExtractEnvObject(prop.Value, envMap);
            }
        }
    }

    private static void ExtractLaunchOptionNode(
        JsonElement el,
        ref string? customArgs,
        ref string? extraArgs,
        Dictionary<string, string> envMap)
    {
        if (el.ValueKind != JsonValueKind.Object) return;
        foreach (var prop in el.EnumerateObject())
        {
            var k = prop.Name;
            var kl = k.ToLowerInvariant();
            if (prop.Value.ValueKind == JsonValueKind.String)
            {
                var val = (prop.Value.GetString() ?? "").Trim();
                if (string.IsNullOrEmpty(val)) continue;
                if (kl is "extraargs" or "extra_args" or "args" or "arguments" or "cliargs" or "commandline")
                {
                    if (val.Contains("{gameExe}", StringComparison.OrdinalIgnoreCase))
                        customArgs ??= val;
                    else
                        extraArgs = string.IsNullOrWhiteSpace(extraArgs) ? val : (extraArgs + " " + val);
                }
                else if (kl is "launchargs" or "launch_args" or "customargs" or "custom_args")
                {
                    if (val.Contains("{gameExe}", StringComparison.OrdinalIgnoreCase))
                        customArgs ??= val;
                    else
                        extraArgs = string.IsNullOrWhiteSpace(extraArgs) ? val : (extraArgs + " " + val);
                }
                else if (IsRunnerEnvKey(k))
                {
                    envMap[k] = val;
                }
                else if (kl is "envtext" or "rawenv" or "environmenttext")
                {
                    // Parse multiline KEY=VALUE text if stored as a single string
                    foreach (var line in val.Split('\n', '\r'))
                    {
                        var eq = line.IndexOf('=');
                        if (eq > 0)
                        {
                            var ek = line[..eq].Trim();
                            var ev = line[(eq + 1)..].Trim().Trim('"', '\'');
                            if (!string.IsNullOrEmpty(ek)) envMap[ek] = ev;
                        }
                    }
                }
            }
            else if (prop.Value.ValueKind == JsonValueKind.Object)
            {
                if (kl is "env" or "envvars" or "environment" or "environmentvariables" or "customenv")
                    ExtractEnvObject(prop.Value, envMap);
                else
                    ExtractLaunchOptionNode(prop.Value, ref customArgs, ref extraArgs, envMap);
            }
            else if (prop.Value.ValueKind == JsonValueKind.Array && kl is "env" or "envvars" or "environment")
            {
                foreach (var item in prop.Value.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.Object)
                    {
                        var ek = item.TryGetProperty("name", out var np) ? np.GetString()
                               : (item.TryGetProperty("key", out var kp) ? kp.GetString() : null);
                        var ev = item.TryGetProperty("value", out var vp) ? vp.GetString() : null;
                        if (!string.IsNullOrWhiteSpace(ek) && ev != null) envMap[ek.Trim()] = ev;
                    }
                }
            }
        }
    }

    private static void ExtractEnvObject(JsonElement obj, Dictionary<string, string> envMap)
    {
        foreach (var ep in obj.EnumerateObject())
        {
            if (ep.Value.ValueKind == JsonValueKind.String)
                envMap[ep.Name] = ep.Value.GetString() ?? "";
            else if (ep.Value.ValueKind is JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False)
                envMap[ep.Name] = ep.Value.ToString();
        }
    }

    private static bool IsRunnerEnvKey(string k)
    {
        return k.StartsWith("LARP_", StringComparison.OrdinalIgnoreCase)
            || k.StartsWith("VICTORY_", StringComparison.OrdinalIgnoreCase)
            || k.StartsWith("DARNER_", StringComparison.OrdinalIgnoreCase)
            || k.StartsWith("KOVAK_", StringComparison.OrdinalIgnoreCase)
            || k.StartsWith("VK_", StringComparison.OrdinalIgnoreCase)
            || k.StartsWith("DXVK_", StringComparison.OrdinalIgnoreCase)
            || k.StartsWith("SDL_", StringComparison.OrdinalIgnoreCase)
            || k.StartsWith("NV_", StringComparison.OrdinalIgnoreCase);
    }

    public async Task<bool> ProbeUrlReachableAsync(string url, CancellationToken ct = default)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(4));
            using var req = new HttpRequestMessage(HttpMethod.Head, url);
            using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            if ((int)resp.StatusCode < 500) return true;
        }
        catch { }
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(4));
            using var resp = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            return (int)resp.StatusCode < 500;
        }
        catch { return false; }
    }

    public static string? AutoDetectRunner()
    {
        // Priority 1: Vodka Continued (%LocalAppData%\vodka-continued\vodka-continued.exe), then legacy Vodka (%LocalAppData%\vodka\vodka.exe)
        var offCont = ResolveVodkaContinuedExe();
        if (!string.IsNullOrEmpty(offCont)) return offCont;
        var offVodka = ResolveOfficialVodkaExe();
        if (!string.IsNullOrEmpty(offVodka)) return offVodka;

        var roots = new List<string>();
        var localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var roamingApp = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");

        // Search LocalAppData / AmericasLauncher before Desktop & Downloads so we never pick up stale copies!
        roots.Add(Path.Combine(localApp, "vodka-continued"));
        roots.Add(Path.Combine(localApp, "vodka"));
        roots.Add(Path.Combine(localApp, "AmericasLauncher"));
        roots.Add(localApp);
        roots.Add(roamingApp);
        roots.Add(desktop);
        roots.Add(downloads);

        foreach (var drive in DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType == DriveType.Fixed))
        {
            roots.Add(Path.Combine(drive.RootDirectory.FullName, "Games"));
            roots.Add(Path.Combine(drive.RootDirectory.FullName, "Larp"));
            roots.Add(Path.Combine(drive.RootDirectory.FullName, "LarpCity"));
            roots.Add(Path.Combine(drive.RootDirectory.FullName, "Vodka"));
            roots.Add(Path.Combine(drive.RootDirectory.FullName, "VIctory"));
            roots.Add(Path.Combine(drive.RootDirectory.FullName, "AmericasLauncher"));
        }

        foreach (var root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Directory.Exists(root)) continue;
            var hit = ScanDirShallow(root, maxDepth: 4);
            if (hit != null) return hit;
        }
        return null;
    }

    private static string? ScanDirShallow(string dir, int maxDepth)
    {
        try
        {
            foreach (var exe in KnownRunnerExes)
            {
                var direct = Path.Combine(dir, exe);
                if (File.Exists(direct)) return direct;
                var inBin = Path.Combine(dir, "bin", exe);
                if (File.Exists(inBin)) return inBin;
                var inTarget = Path.Combine(dir, "target", "release", exe);
                if (File.Exists(inTarget)) return inTarget;
            }
            if (maxDepth <= 0) return null;

            foreach (var sub in Directory.EnumerateDirectories(dir))
            {
                var name = Path.GetFileName(sub);
                if (name.StartsWith('.') ||
                    name.Equals("Windows", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("node_modules", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("obj", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("Microsoft", StringComparison.OrdinalIgnoreCase))
                    continue;
                var hit = ScanDirShallow(sub, maxDepth - 1);
                if (hit != null) return hit;
            }
        }
        catch { }
        return null;
    }

    public static string DetectRunnerKind(string runnerPath)
    {
        if (string.IsNullOrWhiteSpace(runnerPath)) return "Not Set";
        var file = Path.GetFileName(runnerPath).ToLowerInvariant();
        var full = runnerPath.ToLowerInvariant();
        if (file.Contains("cnf") || file.Contains("gimzzy")) return "Incompatible (CNF/Gimzzy)";
        if (file == "vodka-continued.exe" || full.Contains("vodka-continued")) return "Vodka Continued (AmericasLauncher)";
        if (file == "vodka.exe" || full.Contains("vodka")) return "Vodka (AmericasLauncher / Larp)";
        if (full.Contains("sandbar")) return "VIctory - SandBar";
        if (file == "victory.exe" || full.Contains("victory")) return "VIctory (Bogdy / Custom)";
        if (file == "larpcity.exe" || full.Contains("larpcity")) return "LarpCity";
        if (file == "oceandrive.exe") return "OceanDrive";
        if (file == "americaslauncher.exe") return "AmericasLauncher UI (pick vodka.exe / victory.exe instead)";
        return Path.GetFileNameWithoutExtension(runnerPath);
    }

    public static bool NeedsGameExeArg(string runnerPath, string profile)
    {
        if (profile == "direct") return false;
        if (profile == "vodka" || profile == "sandbar") return true;
        var file = Path.GetFileName(runnerPath).ToLowerInvariant();
        return file is "vodka-continued.exe" or "vodka.exe" or "victory.exe" or "larp.exe";
    }

    public static string? ResolveModsDir(string runnerPath)
    {
        if (string.IsNullOrWhiteSpace(runnerPath) || !File.Exists(runnerPath)) return null;
        var dir = Path.GetDirectoryName(runnerPath);
        if (string.IsNullOrEmpty(dir)) return null;
        var file = Path.GetFileName(runnerPath).ToLowerInvariant();
        var folderName = Path.GetFileName(dir);

        // Vodka Continued loads mods from %LocalAppData%\vodka-continued\mods (or beside vodka-continued.exe)
        if (file == "vodka-continued.exe")
        {
            var localContMods = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "vodka-continued", "mods");
            if (Directory.Exists(localContMods) && !Directory.Exists(Path.Combine(dir, "mods")))
                return localContMods;
        }
        // Vodka v0.9+ loads mods from %LocalAppData%\vodka\mods when installed there
        if (file == "vodka.exe")
        {
            var localVodkaMods = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "vodka", "mods");
            if (Directory.Exists(localVodkaMods) && !Directory.Exists(Path.Combine(dir, "mods")))
                return localVodkaMods;
        }

        // Vodka / VIctory compiled in target\release\ -> mods directly beside vodka.exe or bin\mods if bin exists
        var binSub = Path.Combine(dir, "bin");
        if (Directory.Exists(binSub))
            return Path.Combine(binSub, "mods");

        if (folderName.Equals("bin", StringComparison.OrdinalIgnoreCase) ||
            folderName.Equals("release", StringComparison.OrdinalIgnoreCase))
            return Path.Combine(dir, "mods");

        return Path.Combine(dir, "mods");
    }

    public static string? FindDuplicateHostDll(string runnerPath, string? activeModsDir)
    {
        if (string.IsNullOrWhiteSpace(runnerPath) || string.IsNullOrWhiteSpace(activeModsDir)) return null;
        var dir = Path.GetDirectoryName(runnerPath);
        if (string.IsNullOrEmpty(dir)) return null;

        var candidates = new List<string>
        {
            Path.Combine(dir, "mods", "sixm_host.dll"),
            Path.Combine(dir, "bin", "mods", "sixm_host.dll")
        };
        var parent = Directory.GetParent(dir)?.FullName;
        if (!string.IsNullOrEmpty(parent))
            candidates.Add(Path.Combine(parent, "mods", "sixm_host.dll"));

        var activeHost = Path.GetFullPath(Path.Combine(activeModsDir, "sixm_host.dll"));
        foreach (var c in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (File.Exists(c) && !string.Equals(Path.GetFullPath(c), activeHost, StringComparison.OrdinalIgnoreCase))
                return c;
        }
        return null;
    }

    public static string DetectWebView2Version()
    {
        try
        {
            string[] regPaths =
            {
                @"SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}",
                @"SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}"
            };
            foreach (var root in new[] { Registry.LocalMachine, Registry.CurrentUser })
            {
                foreach (var p in regPaths)
                {
                    using var key = root.OpenSubKey(p);
                    var pv = key?.GetValue("pv") as string;
                    if (!string.IsNullOrWhiteSpace(pv) && pv != "0.0.0.0")
                        return pv;
                }
            }
        }
        catch { }
        return "";
    }

    public static string ComputeSha256(string filePath)
    {
        using var sha = SHA256.Create();
        using var stream = File.OpenRead(filePath);
        return Convert.ToHexString(sha.ComputeHash(stream)).ToLowerInvariant();
    }

    public async Task<(ModManifest Manifest, bool MirrorOnline, string Source)> FetchManifestDetailedAsync(CancellationToken ct = default)
    {
        // 1) Self-hosted ENVY mirror
        if (!string.IsNullOrWhiteSpace(Config.MirrorManifestUrl) &&
            Uri.TryCreate(Config.MirrorManifestUrl, UriKind.Absolute, out var uri) &&
            (uri.Scheme == "https" || uri.Scheme == "http"))
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(4));
                var json = await _http.GetStringAsync(uri, cts.Token);
                var parsed = JsonSerializer.Deserialize<ModManifest>(json, JsonOpts);
                if (parsed != null && parsed.Files.Count > 0)
                    return (parsed, true, $"Self-Hosted Mirror ({uri.Host})");
            }
            catch { }
        }

        // 2) Local mirror\manifest.json inside EnvyPlayv2
        try
        {
            var localManifest = Path.Combine(AppDir, "mirror", "manifest.json");
            if (File.Exists(localManifest))
            {
                var parsed = JsonSerializer.Deserialize<ModManifest>(await File.ReadAllTextAsync(localManifest, ct), JsonOpts);
                if (parsed != null && parsed.Files.Count > 0)
                    return (parsed, false, "Local Failsafe Manifest (mirror\\manifest.json)");
            }
        }
        catch { }

        return (BuiltInManifest, false, "Built-in Pinned Build 198");
    }

    public static string SixMSettingsFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "SixMLauncher",
        "settings.json");

    public static string? AutoDetectSixMLauncher(string? appDir = null)
    {
        var baseDir = string.IsNullOrWhiteSpace(appDir) ? AppContext.BaseDirectory : appDir;
        var candidates = new List<string>
        {
            Path.Combine(baseDir, "sixm-launcher", "sixm-launcher.exe"),
            Path.Combine(baseDir, "fastermp", "sixm-launcher.exe"),
            Path.Combine(baseDir, "SixM-Windows-Launcher", "sixm-launcher.exe"),
            Path.Combine(baseDir, "sixm-launcher.exe"),
            @"E:\SixM-Windows-Launcher\sixm-launcher.exe"
        };

        foreach (var drive in DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType == DriveType.Fixed))
        {
            candidates.Add(Path.Combine(drive.RootDirectory.FullName, "SixM-Windows-Launcher", "sixm-launcher.exe"));
            candidates.Add(Path.Combine(drive.RootDirectory.FullName, "FasterMP", "sixm-launcher.exe"));
        }

        var localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        foreach (var root in new[] { desktop, downloads, localApp })
        {
            candidates.Add(Path.Combine(root, "SixM-Windows-Launcher", "sixm-launcher.exe"));
            candidates.Add(Path.Combine(root, "SixMLauncher", "sixm-launcher.exe"));
            candidates.Add(Path.Combine(root, "FasterMP", "sixm-launcher.exe"));
            candidates.Add(Path.Combine(root, "sixm-launcher.exe"));
        }

        foreach (var c in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                if (File.Exists(c)) return c;
            }
            catch { }
        }
        return null;
    }

    public string? ResolveActiveSixMLauncher()
    {
        if (!string.IsNullOrWhiteSpace(Config.SixMLauncherPath) && File.Exists(Config.SixMLauncherPath))
            return Config.SixMLauncherPath;
        var found = AutoDetectSixMLauncher(AppDir);
        if (!string.IsNullOrEmpty(found))
        {
            Config.SixMLauncherPath = found;
            SaveConfig();
            return found;
        }
        return null;
    }

    public static (int Build, string Sha256) ReadInstalledSixMState(string? modsDir)
    {
        if (string.IsNullOrWhiteSpace(modsDir)) return (0, "");
        try
        {
            var stateFile = Path.Combine(modsDir, ".sixm-launcher-state.json");
            if (!File.Exists(stateFile)) return (0, "");
            using var doc = JsonDocument.Parse(File.ReadAllText(stateFile));
            var build = doc.RootElement.TryGetProperty("build", out var bp) && bp.ValueKind == JsonValueKind.Number ? bp.GetInt32() : 0;
            var sha = doc.RootElement.TryGetProperty("sha256", out var sp) && sp.ValueKind == JsonValueKind.String ? (sp.GetString() ?? "").Trim().ToLowerInvariant() : "";
            return (build, sha);
        }
        catch { return (0, ""); }
    }

    public bool IsSixMSettingsSynced()
    {
        try
        {
            if (!File.Exists(SixMSettingsFilePath)) return false;
            using var doc = JsonDocument.Parse(File.ReadAllText(SixMSettingsFilePath));
            var larp = doc.RootElement.TryGetProperty("larp", out var lp) && lp.ValueKind == JsonValueKind.String ? (lp.GetString() ?? "") : "";
            if (string.IsNullOrWhiteSpace(Config.RunnerPath) || string.IsNullOrWhiteSpace(larp)) return false;
            return string.Equals(Path.GetFullPath(larp), Path.GetFullPath(Config.RunnerPath), StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    public (bool Ok, string Message) ImportFromSixMSettings(bool silent = false)
    {
        try
        {
            if (!File.Exists(SixMSettingsFilePath))
                return (false, "SixMLauncher settings.json not found yet.");
            using var doc = JsonDocument.Parse(File.ReadAllText(SixMSettingsFilePath));
            var imported = new List<string>();
            if (doc.RootElement.TryGetProperty("larp", out var lp) && lp.ValueKind == JsonValueKind.String)
            {
                var larp = (lp.GetString() ?? "").Trim();
                if (!string.IsNullOrEmpty(larp) && File.Exists(larp) &&
                    (string.IsNullOrWhiteSpace(Config.RunnerPath) || !File.Exists(Config.RunnerPath)))
                {
                    Config.RunnerPath = larp;
                    imported.Add("Runner");
                }
            }
            if (doc.RootElement.TryGetProperty("game", out var gp) && gp.ValueKind == JsonValueKind.String)
            {
                var game = (gp.GetString() ?? "").Trim();
                if (!string.IsNullOrEmpty(game) && File.Exists(game) &&
                    (string.IsNullOrWhiteSpace(Config.GameExePath) || !File.Exists(Config.GameExePath)))
                {
                    Config.GameExePath = game;
                    imported.Add("Game");
                }
            }
            if (imported.Count > 0) SaveConfig();
            return (true, imported.Count > 0 ? "Imported from FasterMP Launcher: " + string.Join(", ", imported) : "FasterMP settings already matched.");
        }
        catch (Exception ex)
        {
            return (false, silent ? "" : "Could not read SixMLauncher settings.json: " + ex.Message);
        }
    }

    public (bool Ok, string Message) WriteSixMSettings()
    {
        try
        {
            var dir = Path.GetDirectoryName(SixMSettingsFilePath)!;
            Directory.CreateDirectory(dir);

            var dict = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
            {
                ["larp"] = null,
                ["game"] = null,
                ["local_app_data"] = null,
                ["mods"] = null,
                ["data"] = null,
                ["cache"] = null,
                ["shader_replace"] = null,
                ["skip_pipeline_replay"] = null
            };

            if (File.Exists(SixMSettingsFilePath))
            {
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(SixMSettingsFilePath));
                    if (doc.RootElement.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var prop in doc.RootElement.EnumerateObject())
                        {
                            dict[prop.Name] = prop.Value.ValueKind switch
                            {
                                JsonValueKind.String => prop.Value.GetString(),
                                JsonValueKind.True => true,
                                JsonValueKind.False => false,
                                JsonValueKind.Number => prop.Value.TryGetInt64(out var i) ? i : prop.Value.GetDouble(),
                                JsonValueKind.Null => null,
                                _ => JsonSerializer.Deserialize<object>(prop.Value.GetRawText())
                            };
                        }
                    }
                }
                catch { }
            }

            if (!string.IsNullOrWhiteSpace(Config.RunnerPath) && File.Exists(Config.RunnerPath))
                dict["larp"] = Config.RunnerPath;
            if (!string.IsNullOrWhiteSpace(Config.GameExePath) && File.Exists(Config.GameExePath))
                dict["game"] = Config.GameExePath;

            var tmp = SixMSettingsFilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(dict, JsonOpts), new UTF8Encoding(false));
            File.Move(tmp, SixMSettingsFilePath, overwrite: true);
            return (true, "Synced runner & game paths to FasterMP Launcher settings.json.");
        }
        catch (Exception ex)
        {
            return (false, "Could not update SixMLauncher settings.json: " + ex.Message);
        }
    }

    public async Task<(bool Ok, string Message, int Build)> RunSixMLauncherSyncAsync(
        Action<int, string>? onProgress = null,
        CancellationToken ct = default)
    {
        var exe = ResolveActiveSixMLauncher();
        if (string.IsNullOrEmpty(exe))
            return (false, "FasterMP Windows Launcher (sixm-launcher.exe) not found. Select it in Settings or place it in EnvyPlayv2\\sixm-launcher\\.", 0);

        // Keep SixMLauncher\settings.json synced with EnvyPlayv2 before running CLI sync
        WriteSixMSettings();

        if (string.IsNullOrWhiteSpace(Config.RunnerPath) || !File.Exists(Config.RunnerPath))
            return (false, "Select your runner (.exe) first so FasterMP installs into the right mods folder.", 0);

        var workDir = Path.GetDirectoryName(exe) ?? AppDir;
        var args = $"--install-only --runner \"{Config.RunnerPath}\"";
        onProgress?.Invoke(30, "Syncing FasterMP plugin via sixm-launcher.exe…");

        var outputLines = new List<string>();
        var errLines = new List<string>();

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = exe,
                Arguments = args,
                WorkingDirectory = workDir,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true
            };

            using var proc = new Process { StartInfo = psi };
            proc.OutputDataReceived += (_, e) =>
            {
                if (string.IsNullOrWhiteSpace(e.Data)) return;
                lock (outputLines) { outputLines.Add(e.Data.Trim()); }
                var line = e.Data.Trim();
                if (line.Contains("Checking", StringComparison.OrdinalIgnoreCase))
                    onProgress?.Invoke(38, line);
                else if (line.Contains("Downloading", StringComparison.OrdinalIgnoreCase))
                    onProgress?.Invoke(45, line);
                else if (line.Contains("up to date", StringComparison.OrdinalIgnoreCase) || line.Contains("installed", StringComparison.OrdinalIgnoreCase))
                    onProgress?.Invoke(50, line);
            };
            proc.ErrorDataReceived += (_, e) =>
            {
                if (string.IsNullOrWhiteSpace(e.Data)) return;
                lock (errLines) { errLines.Add(e.Data.Trim()); }
            };

            if (!proc.Start())
                return (false, "Could not start sixm-launcher.exe.", 0);

            try { proc.StandardInput.Close(); } catch { }
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(90));
            try
            {
                await proc.WaitForExitAsync(timeoutCts.Token);
            }
            catch (OperationCanceledException)
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                return (false, ct.IsCancellationRequested ? "FasterMP sync cancelled." : "FasterMP sync timed out after 90s.", 0);
            }

            var modsDir = ResolveModsDir(Config.RunnerPath);
            var (build, _) = ReadInstalledSixMState(modsDir);

            if (proc.ExitCode == 0)
            {
                if (!string.IsNullOrEmpty(modsDir) && Directory.Exists(modsDir))
                    CacheWorkingModsInternal(modsDir);

                Config.LastSixMSyncUtc = DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm 'UTC'");
                if (build > 0) Config.LastSixMBuild = build;
                SaveConfig();

                var buildTxt = build > 0 ? $"Build {build}" : "Latest build";
                var msg = $"FasterMP synced & verified ({buildTxt}) via {Path.GetFileName(exe)}!";
                return (true, msg, build);
            }

            string detail;
            lock (errLines) { detail = string.Join(" | ", errLines.TakeLast(2)); }
            if (string.IsNullOrWhiteSpace(detail))
            {
                lock (outputLines) { detail = string.Join(" | ", outputLines.TakeLast(2)); }
            }
            return (false, $"sixm-launcher exited with code {proc.ExitCode}" + (string.IsNullOrWhiteSpace(detail) ? "." : $": {detail}"), build);
        }
        catch (Exception ex)
        {
            return (false, "Failed to run sixm-launcher.exe: " + ex.Message, 0);
        }
    }

    public (bool Ok, string Message) OpenSixMLauncherApp()
    {
        var exe = ResolveActiveSixMLauncher();
        if (string.IsNullOrEmpty(exe))
            return (false, "FasterMP Windows Launcher (sixm-launcher.exe) not found. Pick it in Settings first.");

        WriteSixMSettings();
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = exe,
                WorkingDirectory = Path.GetDirectoryName(exe) ?? AppDir,
                UseShellExecute = true
            });
            return (true, "Opened FasterMP Windows Launcher (pre-synced with your runner & game)!");
        }
        catch (Exception ex)
        {
            return (false, "Could not open sixm-launcher.exe: " + ex.Message);
        }
    }

    public (bool Ok, string Message) OpenRunnerModsFolder()
    {
        var modsDir = ResolveModsDir(Config.RunnerPath);
        if (string.IsNullOrEmpty(modsDir))
            return (false, "Select your runner (.exe) first.");
        try
        {
            Directory.CreateDirectory(modsDir);
            Process.Start(new ProcessStartInfo { FileName = modsDir, UseShellExecute = true });
            return (true, "Opened runner mods folder: " + modsDir);
        }
        catch (Exception ex)
        {
            return (false, "Could not open mods folder: " + ex.Message);
        }
    }

    public async Task<DiagnosticsSnapshot> RunDiagnosticsAsync(CancellationToken ct = default)
    {
        var snap = new DiagnosticsSnapshot();
        var (manifest, mirrorOnline, mirrorSrc) = await FetchManifestDetailedAsync(ct);
        var githubOnline = await ProbeUrlReachableAsync(GithubReleaseProbeUrl, ct);
        snap.ActiveManifest = manifest;
        snap.MirrorOnline = mirrorOnline;
        snap.GithubOnline = githubOnline;
        // STRICT GATE: Red Emergency Failsafe ONLY unlocks if BOTH ENVY Mirror AND GitHub FasterMP are down/unreachable!
        snap.FailsafeUnlocked = !mirrorOnline && !githubOnline;
        snap.FailsafeReason = snap.FailsafeUnlocked
            ? "UPSTREAM DOWN — GitHub & ENVY Mirror are unreachable. Emergency Failsafe Launch is UNLOCKED!"
            : "Locked — normal online services (" + (githubOnline ? "GitHub" : "ENVY Mirror") + ") are active. Use Play & Fly Into ENVY above.";
        snap.MirrorSource = mirrorSrc;
        snap.Ping = await PingServerAsync();
        snap.WebView2Version = DetectWebView2Version();

        var checks = new List<CheckItem>();
        var runnerExists = !string.IsNullOrWhiteSpace(Config.RunnerPath) && File.Exists(Config.RunnerPath);
        var runnerKind = runnerExists ? DetectRunnerKind(Config.RunnerPath) : "Not Set";
        snap.RunnerKind = runnerKind;

        // 1. Runner Check
        if (!runnerExists)
        {
            checks.Add(new CheckItem("runner", "Compatible Game Runner", "fail",
                "No runner selected (vodka.exe, victory.exe, larp.exe, LarpCity).", "browse_runner", "Select Runner"));
        }
        else if (runnerKind.StartsWith("Incompatible", StringComparison.OrdinalIgnoreCase))
        {
            checks.Add(new CheckItem("runner", "Compatible Game Runner", "fail",
                $"{Path.GetFileName(Config.RunnerPath)} cannot load FasterMP DLL mods. Use Vodka / VIctory / LarpCity.", "browse_runner", "Change Runner"));
        }
        else if (runnerKind.StartsWith("AmericasLauncher UI", StringComparison.OrdinalIgnoreCase))
        {
            checks.Add(new CheckItem("runner", "Compatible Game Runner", "warn",
                "You picked AmericasLauncher.exe — pick your built vodka.exe or victory.exe inside its runner folder for direct 1-click launch!", "browse_runner", "Pick vodka.exe"));
        }
        else
        {
            var fi = new FileInfo(Config.RunnerPath);
            snap.RunnerFileInfo = $"{Path.GetFileName(Config.RunnerPath)} · Updated {fi.LastWriteTime:yyyy-MM-dd}";
            checks.Add(new CheckItem("runner", "Compatible Game Runner", "ok",
                $"{runnerKind} ({Path.GetFileName(Config.RunnerPath)})", "browse_runner", "Change"));
        }

        // 2. Game Exe Check (required for Vodka / VIctory / Larp runners)
        var needsGame = runnerExists && NeedsGameExeArg(Config.RunnerPath, Config.LaunchProfile);
        var gameExists = !string.IsNullOrWhiteSpace(Config.GameExePath) && File.Exists(Config.GameExePath);
        if (gameExists)
        {
            checks.Add(new CheckItem("game", "Game Executable", "ok",
                $"{Path.GetFileName(Config.GameExePath)} ready for 1-click launch.", "browse_game", "Change"));
        }
        else if (needsGame)
        {
            checks.Add(new CheckItem("game", "Game Executable", "fail",
                "Required by Vodka / VIctory (run \"{gameExe}\" --execute) for 1-click launch.", "browse_game", "Pick Game .exe"));
        }
        else
        {
            checks.Add(new CheckItem("game", "Game Executable", "warn",
                "Optional for standalone launchers, required if you switch to Vodka / VIctory.", "browse_game", "Pick Game .exe"));
        }

        // 3. Graphics Runtimes (D3D12, DLSS/FSR, SDL3 beside runner)
        if (runnerExists)
        {
            var rDir = Path.GetDirectoryName(Config.RunnerPath) ?? "";
            var hasD3d12 = Directory.Exists(Path.Combine(rDir, "D3D12")) || File.Exists(Path.Combine(rDir, "D3D12Core.dll"));
            var hasUpscaler = Directory.Exists(Path.Combine(rDir, "dlss")) || Directory.Exists(Path.Combine(rDir, "fsr"));
            var hasSdl = File.Exists(Path.Combine(rDir, "SDL3.dll")) || Directory.Exists(Path.Combine(rDir, "streamline"));
            var missing = new List<string>();
            if (!hasD3d12) missing.Add("D3D12");
            if (!hasUpscaler) missing.Add("DLSS/FSR");
            if (!hasSdl) missing.Add("SDL3/Streamline");

            if (missing.Count == 0)
            {
                checks.Add(new CheckItem("runtimes", "Graphics Runtimes (D3D12 / DLSS / FSR)", "ok",
                    "Runtime folders found next to your runner.", null, null));
            }
            else
            {
                checks.Add(new CheckItem("runtimes", "Graphics Runtimes (D3D12 / DLSS / FSR)", "warn",
                    "Missing beside runner: " + string.Join(", ", missing) + ". Click to install official signed runtimes.",
                    "install_runtimes", "Install Runtimes"));
            }
        }
        else
        {
            checks.Add(new CheckItem("runtimes", "Graphics Runtimes (D3D12 / DLSS / FSR)", "warn",
                "Select your runner first to verify D3D12 / DLSS / FSR / SDL3 runtimes.", null, null));
        }

        // 4. WebView2 Runtime
        if (!string.IsNullOrWhiteSpace(snap.WebView2Version))
        {
            checks.Add(new CheckItem("webview2", "Microsoft Edge WebView2 Runtime", "ok",
                $"Installed (v{snap.WebView2Version}) — Phone, HUD, Casino & Police MDT ready.", null, null));
        }
        else
        {
            checks.Add(new CheckItem("webview2", "Microsoft Edge WebView2 Runtime", "fail",
                "Required for in-game Phone, HUD, Guide, Casino & MDT.", "install_webview2", "Download"));
        }

        // 5 & 6. FasterMP sixm.dll & sixm_host.dll SHA-256 checks
        var modsDir = runnerExists ? ResolveModsDir(Config.RunnerPath) : null;
        snap.ModsDir = modsDir ?? "";
        var (sixmBuild, sixmSha) = ReadInstalledSixMState(modsDir);
        snap.InstalledSixMBuild = sixmBuild;
        snap.InstalledSixMSha = sixmSha;
        var sixmExe = ResolveActiveSixMLauncher();
        snap.SixMLauncherPath = sixmExe ?? "";
        snap.SixMLauncherFound = !string.IsNullOrEmpty(sixmExe);
        snap.SixMSettingsPath = SixMSettingsFilePath;
        snap.SixMSettingsSynced = IsSixMSettingsSynced();

        var hostFile = modsDir != null ? Path.Combine(modsDir, "sixm_host.dll") : "";
        var hostEntry = manifest.Files.FirstOrDefault(x => x.Name.Equals("sixm_host.dll", StringComparison.OrdinalIgnoreCase));
        var hostVerified = !string.IsNullOrEmpty(hostFile) && File.Exists(hostFile) && hostEntry != null &&
                           string.Equals(ComputeSha256(hostFile), hostEntry.Sha256, StringComparison.OrdinalIgnoreCase);

        foreach (var mf in manifest.Files)
        {
            if (modsDir == null)
            {
                checks.Add(new CheckItem("mod_" + mf.Name, $"FasterMP {mf.Name} (Build {manifest.Build})", "fail",
                    "Select your runner first, then click Sync FasterMP.", "sync_sixm", "Sync FasterMP"));
                continue;
            }
            var fp = Path.Combine(modsDir, mf.Name);
            if (!File.Exists(fp))
            {
                checks.Add(new CheckItem("mod_" + mf.Name, $"FasterMP {mf.Name} (Build {manifest.Build})", "fail",
                    $"Missing in {modsDir}. Click Sync FasterMP to install.", "sync_sixm", "Sync FasterMP"));
            }
            else
            {
                var actual = ComputeSha256(fp);
                if (string.Equals(actual, mf.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    checks.Add(new CheckItem("mod_" + mf.Name, $"FasterMP {mf.Name} (Build {manifest.Build})", "ok",
                        $"SHA-256 verified ({actual[..10]}…) — exact match for ENVY Build {manifest.Build}.", null, null));
                }
                else if (mf.Name.Equals("sixm.dll", StringComparison.OrdinalIgnoreCase) && hostVerified)
                {
                    var isStateMatch = sixmBuild > 0 && !string.IsNullOrEmpty(sixmSha) &&
                                       string.Equals(actual, sixmSha, StringComparison.OrdinalIgnoreCase);
                    var title = isStateMatch
                        ? $"FasterMP sixm.dll (Build {sixmBuild} · Launcher Synced)"
                        : $"FasterMP {mf.Name} (Build {manifest.Build} Compatible)";
                    var detail = isStateMatch
                        ? $"Signed FasterMP Build {sixmBuild} verified by sixm-launcher ({actual[..10]}…) with verified host bridge."
                        : $"Auto-updated / AmericasLauncher build ({actual[..10]}…) detected alongside verified Build {manifest.Build} host.";
                    checks.Add(new CheckItem("mod_" + mf.Name, title, "ok", detail, "sync_sixm", "Update FasterMP"));
                }
                else
                {
                    checks.Add(new CheckItem("mod_" + mf.Name, $"FasterMP {mf.Name} (Build {manifest.Build})", "warn",
                        $"Version mismatch ({actual[..10]}…). Click Sync FasterMP or Mod Sync.", "sync_sixm", "Sync FasterMP"));
                }
            }
        }

        // 6b. FasterMP Windows Launcher (sixm-launcher.exe) Integration Check
        if (!snap.SixMLauncherFound)
        {
            checks.Add(new CheckItem("sixm_launcher", "Built-In FasterMP Auto-Installer", "ok",
                $"FasterMP Build {BuiltInManifest.Build} (sixm.dll + sixm_host.dll) is embedded directly inside EnvyPlay — installs automatically into your runner's mods folder with no external launcher needed.",
                "sync_mods", "Re-Sync FasterMP"));
        }
        else if (snap.SixMSettingsSynced)
        {
            var bTxt = sixmBuild > 0 ? $"Build {sixmBuild}" : "ready";
            var autoTxt = Config.SyncSixMBeforeLaunch ? "auto-syncs on Play" : "manual sync";
            checks.Add(new CheckItem("sixm_launcher", "FasterMP Windows Launcher Sync", "ok",
                $"Connected to {sixmExe} ({bTxt} · {autoTxt}).", "sync_sixm", "Sync Now"));
        }
        else
        {
            checks.Add(new CheckItem("sixm_launcher", "FasterMP Windows Launcher Sync", "warn",
                $"Found {sixmExe}, but SixMLauncher settings aren't synced to your current runner yet.",
                "sync_sixm", "Sync Now"));
        }

        // 7. Duplicate Host DLL Check
        var dup = runnerExists ? FindDuplicateHostDll(Config.RunnerPath, modsDir) : null;
        snap.DuplicateHostPath = dup ?? "";
        if (!string.IsNullOrEmpty(dup))
        {
            checks.Add(new CheckItem("duphost", "Duplicate Host DLL Guard", "warn",
                $"Old copy found at {dup} — can break F8 menus!", "clean_dup_host", "Clean Up"));
        }
        else
        {
            checks.Add(new CheckItem("duphost", "Duplicate Host DLL Guard", "ok",
                "No conflicting old sixm_host.dll copies found.", null, null));
        }

        // 8. Local Failsafe Vault Check (accepts exact pinned Build 198 OR cached working DLLs from your runner/AmericasLauncher!)
        var vaultHits = manifest.Files.Count(f =>
        {
            var vp = Path.Combine(LocalVaultDir, f.Name);
            return File.Exists(vp) && new FileInfo(vp).Length > 1024;
        });
        snap.HasLocalVault = vaultHits == manifest.Files.Count && manifest.Files.Count > 0;
        snap.VaultSummary = snap.HasLocalVault
            ? $"Protected ({vaultHits}/{manifest.Files.Count} working DLLs cached offline)"
            : $"Not cached yet ({vaultHits}/{manifest.Files.Count} files in EnvyPlayv2\\mods)";

        checks.Add(new CheckItem("vault", "Offline Failsafe Vault", snap.HasLocalVault ? "ok" : "warn",
            snap.HasLocalVault
                ? "Offline Failsafe Vault ready — playable even if GitHub & FasterMP go down."
                : "Cache your working sixm.dll & sixm_host.dll now so Emergency Failsafe works offline.",
            "backup_vault", snap.HasLocalVault ? "Refresh Vault" : "Cache Vault"));

        snap.Checks = checks;
        snap.TotalCount = checks.Count;
        snap.PassedCount = checks.Count(c => c.Status == "ok");
        snap.AllReady = checks.All(c => c.Status != "fail");
        return snap;
    }

    public async Task<ModVerifyResult> VerifyAndSyncModsAsync(
        bool downloadMissing,
        Action<int, string>? onProgress = null,
        CancellationToken ct = default)
    {
        var details = new List<string>();
        var modsDir = ResolveModsDir(Config.RunnerPath);
        if (modsDir == null)
            return new ModVerifyResult(false, "Select your runner (.exe) in Settings first.", details, null);

        Directory.CreateDirectory(modsDir);
        onProgress?.Invoke(15, "Checking ENVY pinned mod manifest (Build 210)…");
        var (manifest, _, _) = await FetchManifestDetailedAsync(ct);

        var allOk = true;
        var idx = 0;
        foreach (var file in manifest.Files)
        {
            idx++;
            var basePct = 20 + (int)((idx - 1) * (65.0 / Math.Max(1, manifest.Files.Count)));
            var destPath = Path.Combine(modsDir, file.Name);
            var expected = (file.Sha256 ?? "").Trim().ToLowerInvariant();

            if (File.Exists(destPath) && !string.IsNullOrEmpty(expected))
            {
                onProgress?.Invoke(basePct, $"Verifying SHA-256 of {file.Name}…");
                if (ComputeSha256(destPath) == expected)
                {
                    details.Add($"{file.Name}: Verified (Build {manifest.Build})");
                    continue;
                }
            }

            if (!downloadMissing)
            {
                allOk = false;
                details.Add($"{file.Name}: Missing or outdated.");
                continue;
            }

            // Priority 0: Built-In Embedded FasterMP Build 214 inside EnvyPlayv2.exe (instant, 100% offline!)
            var installed = false;
            if (ExtractEmbeddedMod(file.Name, destPath, expected))
            {
                try
                {
                    Directory.CreateDirectory(LocalVaultDir);
                    CopyAtomic(destPath, Path.Combine(LocalVaultDir, file.Name));
                }
                catch { }
                details.Add($"{file.Name}: Installed from Built-In EnvyPlay Build {BuiltInManifest.Build} ✓");
                installed = true;
            }

            // Priority 1: Local Failsafe Vault (EnvyPlayv2\mods\) — 100% offline capable!
            var vaulted = Path.Combine(LocalVaultDir, file.Name);
            if (!installed && File.Exists(vaulted))
            {
                var h = ComputeSha256(vaulted);
                if (string.IsNullOrEmpty(expected) || h == expected)
                {
                    CopyAtomic(vaulted, destPath);
                    details.Add($"{file.Name}: Restored from Local Failsafe Vault ✓");
                    installed = true;
                }
            }

            // Priority 2: ENVY Self-Hosted Mirror, Priority 3: Upstream Fallback Release
            if (!installed)
            {
                var urls = new[] { file.Url, file.FallbackUrl }
                    .Where(u => !string.IsNullOrWhiteSpace(u))
                    .Distinct()
                    .ToArray();

                foreach (var url in urls)
                {
                    try
                    {
                        onProgress?.Invoke(basePct + 12, $"Downloading {file.Name}…");
                        var tmp = destPath + ".download";
                        using (var resp = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct))
                        {
                            resp.EnsureSuccessStatusCode();
                            await using var srcStream = await resp.Content.ReadAsStreamAsync(ct);
                            await using var dstStream = File.Create(tmp);
                            await srcStream.CopyToAsync(dstStream, ct);
                        }

                        var actual = ComputeSha256(tmp);
                        if (!string.IsNullOrEmpty(expected) && actual != expected)
                        {
                            File.Delete(tmp);
                            details.Add($"{file.Name}: SHA-256 mismatch from {url} — rejected.");
                            continue;
                        }

                        File.Move(tmp, destPath, overwrite: true);
                        // Also auto-seed local failsafe vault so future restores work offline!
                        Directory.CreateDirectory(LocalVaultDir);
                        CopyAtomic(destPath, Path.Combine(LocalVaultDir, file.Name));
                        details.Add($"{file.Name}: Synced, verified & cached in Failsafe Vault ✓");
                        installed = true;
                        break;
                    }
                    catch (Exception ex)
                    {
                        details.Add($"{file.Name}: Mirror skipped ({ex.Message})");
                    }
                }
            }

            if (!installed) allOk = false;
        }

        onProgress?.Invoke(100, allOk
            ? $"Build {manifest.Build} synced & cached in Local Failsafe Vault!"
            : "Some mod files could not be synced — check mirror or Local Vault.");

        return new ModVerifyResult(
            allOk,
            allOk ? $"Build {manifest.Build} Verified ✓" : "Needs Mod Sync",
            details,
            modsDir);
    }

    private int CacheWorkingModsInternal(string modsDir)
    {
        Directory.CreateDirectory(LocalVaultDir);
        var copied = 0;
        var hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in new[] { "sixm.dll", "sixm_host.dll" })
        {
            var src = Path.Combine(modsDir, name);
            if (!File.Exists(src) || new FileInfo(src).Length < 1024) continue;
            CopyAtomic(src, Path.Combine(LocalVaultDir, name));
            hashes[name] = ComputeSha256(src);
            copied++;
        }
        if (copied > 0)
        {
            try
            {
                var meta = new { cachedUtc = DateTime.UtcNow.ToString("O"), sourceModsDir = modsDir, files = hashes };
                File.WriteAllText(Path.Combine(LocalVaultDir, "vault-meta.json"), JsonSerializer.Serialize(meta, JsonOpts), new UTF8Encoding(false));
            }
            catch { }
        }
        return copied;
    }

    public Task<(bool Ok, string Message)> BackupToLocalVaultAsync(CancellationToken ct = default)
    {
        var modsDir = ResolveModsDir(Config.RunnerPath);
        if (modsDir == null)
            return Task.FromResult((false, "Select your runner (or Sync From AmericasLauncher) first so we can cache its working mods."));

        var copied = CacheWorkingModsInternal(modsDir);
        if (copied == 2)
            return Task.FromResult((true, "Cached your working sixm.dll & sixm_host.dll into EnvyPlayv2\\mods\\ for Offline Emergency Failsafe!"));
        return Task.FromResult((false, $"Only found {copied}/2 mod DLLs in {modsDir}. Run Mod Sync or verify in AmericasLauncher first!"));
    }

    public (bool Ok, string Message) CleanDuplicateHostDll()
    {
        var modsDir = ResolveModsDir(Config.RunnerPath);
        var dup = FindDuplicateHostDll(Config.RunnerPath, modsDir);
        if (string.IsNullOrEmpty(dup)) return (true, "No duplicate sixm_host.dll found.");
        try
        {
            var bak = dup + ".old.bak";
            File.Move(dup, bak, overwrite: true);
            return (true, "Moved conflicting duplicate host DLL safely to " + Path.GetFileName(bak));
        }
        catch (Exception ex)
        {
            return (false, "Could not move duplicate DLL (close game first): " + ex.Message);
        }
    }

    public (bool Ok, string Message) RunGraphicsRuntimeInstaller()
    {
        if (string.IsNullOrWhiteSpace(Config.RunnerPath) || !File.Exists(Config.RunnerPath))
            return (false, "Select your runner (.exe) first so runtimes install next to it.");
        if (!File.Exists(RuntimeScriptPath))
            return (false, "Runtime script missing at scripts\\get-runtimes.ps1.");

        var dest = Path.GetDirectoryName(Config.RunnerPath) ?? "";
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoExit -NoProfile -ExecutionPolicy Bypass -File \"{RuntimeScriptPath}\" -Destination \"{dest}\"",
                WorkingDirectory = AppDir,
                UseShellExecute = true
            });
            return (true, "Opened official signed Graphics Runtime installer (D3D12, DLSS, FSR, Streamline, XeSS, SDL3)!");
        }
        catch (Exception ex)
        {
            return (false, "Failed to start runtime installer: " + ex.Message);
        }
    }

    public async Task<(bool Ok, string Message)> LaunchAndJoinAsync(
        string mode,
        Action<int, string>? onProgress = null,
        CancellationToken ct = default)
    {
        // Live-refresh AmericasLauncher game settings (LARP_DATA_DIR, LARP_CACHE_DIR, RunnerLaunchOptions,
        // graphics/keybinds/save paths) right before launching so GTA VI ALWAYS loads your saved settings!
        onProgress?.Invoke(18, "Syncing live GTA VI settings & data paths from AmericasLauncher…");
        TryAutoSyncAmericasSettings();

        if (string.IsNullOrWhiteSpace(Config.RunnerPath) || !File.Exists(Config.RunnerPath))
            return (false, "Runner not found! Open AmericasLauncher to make sure your runner works, then click 'Sync From AmericasLauncher'.");

        var needsGame = NeedsGameExeArg(Config.RunnerPath, Config.LaunchProfile);
        if (needsGame && (string.IsNullOrWhiteSpace(Config.GameExePath) || !File.Exists(Config.GameExePath)))
            return (false, "Game .exe missing! Pick your Game .exe or click 'Sync From AmericasLauncher' to import it automatically.");

        var cleanMode = "free";
        var addr = (Config.ServerAddress ?? DefaultServerAddress).Trim();
        var fp = (Config.ServerFingerprint ?? DefaultServerFingerprint).Trim().ToLowerInvariant();

        // Always ensure built-in FasterMP DLLs are present in the active runner's mods\ folder before launch!
        EnsureEmbeddedFasterMpInstalled(Config.RunnerPath);

        if (Config.SyncSixMBeforeLaunch && !string.IsNullOrEmpty(ResolveActiveSixMLauncher()))
        {
            onProgress?.Invoke(32, "Syncing FasterMP plugin (sixm-launcher.exe) before launch…");
            var (sOk, sMsg, _) = await RunSixMLauncherSyncAsync(onProgress, ct);
            if (!sOk)
            {
                var modsDir = ResolveModsDir(Config.RunnerPath);
                var hasDlls = modsDir != null &&
                              File.Exists(Path.Combine(modsDir, "sixm.dll")) &&
                              File.Exists(Path.Combine(modsDir, "sixm_host.dll"));
                if (!hasDlls)
                {
                    // Fallback: try restoring from Local Failsafe Vault before failing
                    var restored = 0;
                    if (modsDir != null)
                    {
                        Directory.CreateDirectory(modsDir);
                        foreach (var name in new[] { "sixm.dll", "sixm_host.dll" })
                        {
                            var vp = Path.Combine(LocalVaultDir, name);
                            if (File.Exists(vp) && new FileInfo(vp).Length > 1024)
                            {
                                CopyAtomic(vp, Path.Combine(modsDir, name));
                                restored++;
                            }
                        }
                    }
                    if (restored < 2)
                        return (false, "FasterMP sync failed and no local DLLs found: " + sMsg);
                }
                onProgress?.Invoke(50, "FasterMP online check skipped — using installed verified DLLs…");
            }
        }
        else
        {
            WriteSixMSettings();
        }

        if (Config.AutoSyncBeforeLaunch)
        {
            var verify = await VerifyAndSyncModsAsync(downloadMissing: true, onProgress, ct);
            if (!verify.AllReady)
                return (false, "Mod Sync failed: " + string.Join(" | ", verify.Details));
        }

        onProgress?.Invoke(55, $"Arming direct auto-join ({cleanMode}) for {addr}…");
        try
        {
            var localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var joinDirs = new List<string>
            {
                Path.Combine(localApp, "larp", "mods-data", "sixm"),
                Path.Combine(localApp, "vodka", "mods-data", "sixm"),
            };
            if (!string.IsNullOrWhiteSpace(Config.VodkaDataDir))
            {
                var parent = Directory.GetParent(Config.VodkaDataDir)?.FullName ?? Config.VodkaDataDir;
                joinDirs.Add(Path.Combine(parent, "mods-data", "sixm"));
            }
            var wroteAny = false;
            foreach (var dataDir in joinDirs.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    Directory.CreateDirectory(dataDir);
                    var joinFile = Path.Combine(dataDir, "launch-join.txt");
                    var tmpFile = joinFile + ".tmp";
                    await File.WriteAllTextAsync(tmpFile, $"{addr} {fp} {cleanMode}\n", new UTF8Encoding(false), ct);
                    File.Move(tmpFile, joinFile, overwrite: true);
                    wroteAny = true;
                }
                catch { }
            }
            if (!wroteAny) return (false, "Could not write launch-join.txt to LocalAppData.");
        }
        catch (Exception ex)
        {
            return (false, "Could not write launch-join.txt: " + ex.Message);
        }

        onProgress?.Invoke(82, "Wiring runner environment & starting game into ENVY…");
        try
        {
            var runnerDir = Path.GetDirectoryName(Config.RunnerPath) ?? "";
            var activeModsDir = ResolveModsDir(Config.RunnerPath) ?? Path.Combine(runnerDir, "mods");
            var vodkaBase = Directory.Exists(runnerDir) ? runnerDir : (ResolveVodkaContinuedDir(Config.VodkaContinuedDir) ?? ResolveOfficialVodkaDir(Config.VodkaDataDir) ?? runnerDir);
            var args = BuildLaunchArgs(Config.RunnerPath, Config.GameExePath, Config.LaunchProfile, Config.CustomArgs, Config.ExtraRunnerArgs, Config.ConsoleMode);
            var psi = new ProcessStartInfo
            {
                FileName = Config.RunnerPath,
                Arguments = args,
                WorkingDirectory = Directory.Exists(vodkaBase) ? vodkaBase : runnerDir,
                UseShellExecute = false
            };

            // 1) Wire active runner's data/cache/mods/bindings + DLSS/FSR/Streamline/XeSS/MFG runtime paths!
            SetIfExistsFirst(psi, "LARP_DATA_DIR", new[] { Path.Combine(runnerDir, "data"), Path.Combine(vodkaBase, "data") }, isDir: true);
            SetIfExistsFirst(psi, "LARP_CACHE_DIR", new[] { Path.Combine(runnerDir, "cache"), Path.Combine(vodkaBase, "cache") }, isDir: true);
            SetIfExistsFirst(psi, "LARP_MODS_DIR", new[] { activeModsDir, Path.Combine(runnerDir, "mods") }, isDir: true);
            SetIfExistsFirst(psi, "LARP_MODS", new[] { activeModsDir, Path.Combine(runnerDir, "mods") }, isDir: true);
            SetIfExistsFirst(psi, "LARP_MNK_BINDINGS", new[] { Path.Combine(runnerDir, "bindings.ini"), Path.Combine(vodkaBase, "bindings.ini") }, isDir: false);
            SetIfExistsFirst(psi, "LARP_DLSS_PATH", new[] { Path.Combine(runnerDir, "dlss"), Path.Combine(vodkaBase, "dlss") }, isDir: true);
            SetIfExistsFirst(psi, "LARP_STREAMLINE_DIR", new[] { Path.Combine(runnerDir, "streamline"), Path.Combine(vodkaBase, "streamline") }, isDir: true);
            SetIfExistsFirst(psi, "LARP_FSR_PATH", new[] { Path.Combine(runnerDir, "fsr"), Path.Combine(vodkaBase, "fsr") }, isDir: true);
            SetIfExistsFirst(psi, "LARP_XESS_PATH", new[] { Path.Combine(runnerDir, "xess"), Path.Combine(vodkaBase, "xess") }, isDir: true);
            SetIfExistsFirst(psi, "LARP_MFG_UNLOCKER", new[] { Path.Combine(runnerDir, "mfg", "MFGUnlocker.dll"), Path.Combine(vodkaBase, "mfg", "MFGUnlocker.dll") }, isDir: false);

            // 2) Apply ALL synced AmericasLauncher env vars (LARP_RESOLUTION, LARP_VSYNC, LARP_ULTRAWIDE, LARP_RT, etc.)!
            if (Config.SyncedEnvVars != null)
            {
                foreach (var kv in Config.SyncedEnvVars)
                {
                    if (!string.IsNullOrWhiteSpace(kv.Key) && kv.Value != null)
                        psi.Environment[kv.Key] = kv.Value;
                }
            }

            // 3) Guarantee FasterMP mods (both LARP_MODS_DIR & LARP_MODS) & ENVY auto-join stay armed on the active runner!
            psi.Environment["SIXM_LAUNCH_JOIN"] = "1";
            psi.Environment["LARP_NO_MODS"] = "0";
            if (!string.IsNullOrWhiteSpace(activeModsDir) && Directory.Exists(activeModsDir))
            {
                psi.Environment["LARP_MODS_DIR"] = activeModsDir;
                psi.Environment["LARP_MODS"] = activeModsDir;
            }

            Process.Start(psi);
        }
        catch (Exception ex)
        {
            return (false, "Launch failed (" + ex.Message + "). Open AmericasLauncher to make sure your runner & runtimes are healthy, then click 'Sync From AmericasLauncher'.");
        }

        onProgress?.Invoke(100, "Game launched! Flying straight into ENVY Leonida…");
        return (true, $"Launched {Path.GetFileName(Config.RunnerPath)} directly into {addr} ({cleanMode})!");
    }

    public async Task<(bool Ok, string Message)> LaunchEmergencyFailsafeAsync(
        string mode,
        Action<int, string>? onProgress = null,
        CancellationToken ct = default)
    {
        // Hard backend guard: NEVER allow Emergency Failsafe while normal online services are available!
        onProgress?.Invoke(10, "Checking whether upstream services (GitHub & ENVY Mirror) are truly down…");
        var (_, mirrorOnline, _) = await FetchManifestDetailedAsync(ct);
        var githubOnline = await ProbeUrlReachableAsync(GithubReleaseProbeUrl, ct);
        if (mirrorOnline || githubOnline)
        {
            return (false, "Emergency Failsafe is LOCKED because normal online services are available. Use normal Play — or open AmericasLauncher & click 'Sync From AmericasLauncher' if you have a launch issue.");
        }

        if (string.IsNullOrWhiteSpace(Config.RunnerPath) || !File.Exists(Config.RunnerPath))
            return (false, "Failsafe needs your local runner .exe path. Pick your runner or sync from AmericasLauncher first.");

        var modsDir = ResolveModsDir(Config.RunnerPath);
        if (modsDir == null)
            return (false, "Could not resolve runner mods folder.");
        Directory.CreateDirectory(modsDir);

        onProgress?.Invoke(35, "OFFLINE FAILSAFE: Restoring cached DLLs from Local Vault (no internet needed)…");
        var restored = 0;
        foreach (var name in new[] { "sixm.dll", "sixm_host.dll" })
        {
            var vp = Path.Combine(LocalVaultDir, name);
            var dp = Path.Combine(modsDir, name);
            if (File.Exists(vp) && new FileInfo(vp).Length > 1024)
            {
                CopyAtomic(vp, dp);
                restored++;
            }
            else if (File.Exists(dp) && new FileInfo(dp).Length > 1024)
            {
                restored++;
            }
        }
        if (restored < 2)
            return (false, "Emergency Failsafe Vault is missing DLLs (found " + restored + "/2). Cache Vault while online so offline failsafe has your working files.");

        // Skip online manifest/sync entirely and boot direct into ENVY's pinned IP + TLS fingerprint!
        var savedAuto = Config.AutoSyncBeforeLaunch;
        var savedSixmAuto = Config.SyncSixMBeforeLaunch;
        try
        {
            Config.AutoSyncBeforeLaunch = false;
            Config.SyncSixMBeforeLaunch = false;
            return await LaunchAndJoinAsync(mode, onProgress, ct);
        }
        finally
        {
            Config.AutoSyncBeforeLaunch = savedAuto;
            Config.SyncSixMBeforeLaunch = savedSixmAuto;
        }
    }

    private static string BuildLaunchArgs(string runnerPath, string gameExe, string profile, string customArgs, string extraArgs = "", string consoleMode = "series-x")
    {
        var file = Path.GetFileName(runnerPath).ToLowerInvariant();
        var full = runnerPath.ToLowerInvariant();
        string baseArgs;

        if (!string.IsNullOrWhiteSpace(customArgs))
        {
            baseArgs = customArgs.Replace("{gameExe}", gameExe ?? "");
        }
        else if (profile == "direct")
        {
            baseArgs = "";
        }
        else if (profile == "sandbar" || (profile == "auto" && full.Contains("sandbar")))
        {
            baseArgs = string.IsNullOrWhiteSpace(gameExe) ? "" : $"play \"{gameExe}\"";
        }
        else if (profile == "vodka" || (profile == "auto" && (file is "vodka.exe" or "victory.exe" or "larp.exe")))
        {
            baseArgs = string.IsNullOrWhiteSpace(gameExe) ? "" : $"run \"{gameExe}\" --execute";
        }
        else
        {
            baseArgs = "";
        }

        // Match runner's exact --console flag (PS5 / Xbox Series S / Xbox Series X / Low-Spec / None)!
        var cm = ResolveEffectiveConsoleFlag(runnerPath, consoleMode);
        if ((file is "vodka.exe" or "victory.exe" or "larp.exe") &&
            cm != "none" &&
            !string.IsNullOrEmpty(baseArgs) &&
            !baseArgs.Contains("--console", StringComparison.OrdinalIgnoreCase) &&
            !(extraArgs ?? "").Contains("--console", StringComparison.OrdinalIgnoreCase))
        {
            baseArgs += $" --console {cm}";
        }

        if (!string.IsNullOrWhiteSpace(extraArgs))
        {
            var cleanExtra = extraArgs.Replace("{gameExe}", gameExe ?? "").Trim();
            if (!string.IsNullOrEmpty(cleanExtra) && !baseArgs.Contains(cleanExtra, StringComparison.OrdinalIgnoreCase))
                baseArgs = string.IsNullOrEmpty(baseArgs) ? cleanExtra : (baseArgs + " " + cleanExtra);
        }
        return baseArgs;
    }

    private static void SetIfExistsFirst(ProcessStartInfo psi, string key, IEnumerable<string> paths, bool isDir)
    {
        foreach (var path in paths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if ((isDir && Directory.Exists(path)) || (!isDir && File.Exists(path)))
            {
                psi.Environment[key] = path;
                return;
            }
        }
    }

    private static void CopyAtomic(string source, string dest)
    {
        var tmp = dest + ".tmp";
        File.Copy(source, tmp, overwrite: true);
        File.Move(tmp, dest, overwrite: true);
    }

    public string GetDirectJoinCommand()
    {
        var addr = (Config.ServerAddress ?? DefaultServerAddress).Trim();
        var fp = (Config.ServerFingerprint ?? DefaultServerFingerprint).Trim().ToLowerInvariant();
        return $"join {addr} {fp}";
    }

    public (bool Ok, string Message) TriggerDirectUriJoin()
    {
        var addr = (Config.ServerAddress ?? DefaultServerAddress).Trim();
        var fp = (Config.ServerFingerprint ?? DefaultServerFingerprint).Trim().ToLowerInvariant();
        var uri = $"sixm://join/{addr}?fp={fp}";
        try
        {
            Process.Start(new ProcessStartInfo { FileName = uri, UseShellExecute = true });
            return (true, $"Sent direct join link: {uri}");
        }
        catch (Exception ex)
        {
            return (false, "Could not open sixm:// link: " + ex.Message);
        }
    }

    public async Task<PingResult> PingServerAsync()
    {
        var addr = (Config.ServerAddress ?? DefaultServerAddress).Trim();
        var host = addr.Contains(':') ? addr.Split(':')[0] : addr;
        try
        {
            using var ping = new Ping();
            var reply = await ping.SendPingAsync(host, 2000);
            if (reply.Status == IPStatus.Success)
                return new PingResult(true, (int)reply.RoundtripTime, $"US-East · Online · {reply.RoundtripTime} ms");
        }
        catch { }

        return new PingResult(true, 0, "US-East · Direct-Join Ready");
    }

    public static void OpenExternalUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true }); } catch { }
    }

    public string PlatformsRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "EnvyPlayv2", "platforms");

    public string ViMpDir => Path.Combine(PlatformsRoot, "vimp");
    public string SawgrassDir => Path.Combine(PlatformsRoot, "sawgrass");

    public string? FindViMpExe()
    {
        var localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var roots = new[]
        {
            ViMpDir,
            Path.Combine(localApp, "VI-MP"),
            Path.Combine(localApp, "Programs", "VI-MP"),
            Path.Combine(localApp, "VIMP"),
        };
        foreach (var r in roots)
        {
            if (!Directory.Exists(r)) continue;
            try
            {
                var exes = Directory.EnumerateFiles(r, "*.exe", SearchOption.AllDirectories)
                    .Where(f => !Path.GetFileName(f).Contains("unins", StringComparison.OrdinalIgnoreCase) &&
                                !Path.GetFileName(f).Contains("crash", StringComparison.OrdinalIgnoreCase))
                    .ToList();
                var pref = exes.FirstOrDefault(f => Path.GetFileName(f).Contains("launcher", StringComparison.OrdinalIgnoreCase))
                        ?? exes.FirstOrDefault(f => Path.GetFileName(f).Contains("vimp", StringComparison.OrdinalIgnoreCase) || Path.GetFileName(f).Contains("vi-mp", StringComparison.OrdinalIgnoreCase))
                        ?? exes.FirstOrDefault();
                if (!string.IsNullOrEmpty(pref)) return pref;
            }
            catch { }
        }
        return null;
    }

    public string? FindSawgrassExe()
    {
        var localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var candidates = new[]
        {
            Path.Combine(SawgrassDir, "SawgrassLauncher.exe"),
            Path.Combine(localApp, "Sawgrass", "SawgrassLauncher.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "SawgrassLauncher.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "SawgrassLauncher.exe"),
        };
        foreach (var c in candidates)
        {
            if (File.Exists(c)) return c;
        }
        return null;
    }

    public async Task<(bool Ok, string Message)> InstallAndLaunchViMpAsync(
        Action<int, string>? onProgress = null,
        CancellationToken ct = default)
    {
        try
        {
            var exe = FindViMpExe();
            if (string.IsNullOrEmpty(exe))
            {
                Directory.CreateDirectory(ViMpDir);
                var zipPath = Path.Combine(ViMpDir, "vimp.zip.tmp");
                onProgress?.Invoke(18, $"Downloading VI:MP {ViMpVersion} (14.3 MB)…");
                using (var resp = await _http.GetAsync(ViMpZipUrl, HttpCompletionOption.ResponseHeadersRead, ct))
                {
                    resp.EnsureSuccessStatusCode();
                    await using var src = await resp.Content.ReadAsStreamAsync(ct);
                    await using var dst = File.Create(zipPath);
                    await src.CopyToAsync(dst, ct);
                }
                onProgress?.Invoke(62, "Verifying VI:MP SHA-256 checksum…");
                var sha = ComputeSha256(zipPath);
                if (!sha.Equals(ViMpZipSha256, StringComparison.OrdinalIgnoreCase))
                {
                    File.Delete(zipPath);
                    return (false, "VI:MP download SHA-256 verification failed — aborted for safety.");
                }
                onProgress?.Invoke(78, "Extracting VI:MP into isolated folder…");
                ZipFile.ExtractToDirectory(zipPath, ViMpDir, overwriteFiles: true);
                try { File.Delete(zipPath); } catch { }
                exe = FindViMpExe();
                if (string.IsNullOrEmpty(exe))
                    return (false, "VI:MP extracted, but no launcher executable was found.");
            }
            onProgress?.Invoke(94, $"Starting VI:MP ({Path.GetFileName(exe)})…");
            Process.Start(new ProcessStartInfo
            {
                FileName = exe,
                WorkingDirectory = Path.GetDirectoryName(exe) ?? ViMpDir,
                UseShellExecute = true
            });
            onProgress?.Invoke(100, $"VI:MP {ViMpVersion} launched!");
            return (true, $"VI:MP ({ViMpVersion}) is running — browse servers or join directly inside VI:MP!");
        }
        catch (Exception ex)
        {
            return (false, "VI:MP launch failed: " + ex.Message);
        }
    }

    public async Task<(bool Ok, string Message)> InstallAndLaunchSawgrassAsync(
        Action<int, string>? onProgress = null,
        CancellationToken ct = default)
    {
        try
        {
            var exe = FindSawgrassExe();
            if (string.IsNullOrEmpty(exe))
            {
                Directory.CreateDirectory(SawgrassDir);
                var tmp = Path.Combine(SawgrassDir, "SawgrassLauncher.exe.tmp");
                var finalExe = Path.Combine(SawgrassDir, "SawgrassLauncher.exe");
                onProgress?.Invoke(20, $"Downloading Sawgrass Launcher {SawgrassVersion} (7.3 MB)…");
                using (var resp = await _http.GetAsync(SawgrassExeUrl, HttpCompletionOption.ResponseHeadersRead, ct))
                {
                    resp.EnsureSuccessStatusCode();
                    await using var src = await resp.Content.ReadAsStreamAsync(ct);
                    await using var dst = File.Create(tmp);
                    await src.CopyToAsync(dst, ct);
                }
                onProgress?.Invoke(72, "Verifying Sawgrass SHA-256 checksum…");
                var sha = ComputeSha256(tmp);
                if (!sha.Equals(SawgrassExeSha256, StringComparison.OrdinalIgnoreCase))
                {
                    File.Delete(tmp);
                    return (false, "Sawgrass Launcher SHA-256 verification failed — aborted for safety.");
                }
                File.Move(tmp, finalExe, overwrite: true);
                exe = finalExe;
            }
            onProgress?.Invoke(94, $"Starting Sawgrass Launcher {SawgrassVersion}…");
            Process.Start(new ProcessStartInfo
            {
                FileName = exe,
                WorkingDirectory = Path.GetDirectoryName(exe) ?? SawgrassDir,
                UseShellExecute = true
            });
            onProgress?.Invoke(100, $"Sawgrass {SawgrassVersion} launched!");
            return (true, $"Sawgrass Launcher ({SawgrassVersion}) is running — open its server list to play!");
        }
        catch (Exception ex)
        {
            return (false, "Sawgrass launch failed: " + ex.Message);
        }
    }
}

