using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace LiteBrowser;

public sealed record UpdateInfo(string Version, string PackageLocation, string? Sha256, string Notes, string? InstallerLocation);

/// <summary>
/// In-app updater. Reads update.json from a feed (a folder or an http(s) URL), downloads the
/// zip package it points to, swaps the program files in place and restarts.
///
/// update.json:
///   { "version": "1.1.1", "package": "WhiteTide-1.1.1.zip", "sha256": "...", "notes": "...",
///     "installer": "WhiteTide-Setup-1.1.1.exe" }   // installer optional, used if the app folder is read-only
/// Relative "package" / "installer" paths are resolved against the feed location.
/// </summary>
public static class Updater
{
    private const string StagingFolder = ".update";

    public static string CurrentVersion
    {
        get
        {
            var v = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(1, 0, 0);
            return $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}";
        }
    }

    /// <summary>Feed baked in at build time (UpdateFeed property in the .csproj).</summary>
    public static string DefaultFeed =>
        Assembly.GetExecutingAssembly().GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "UpdateFeed")?.Value ?? "";

    private static string AppDir => AppContext.BaseDirectory;

    public static bool IsNewer(string latest, string current)
    {
        static Version? Parse(string s)
        {
            s = (s ?? "").Trim().TrimStart('v', 'V');
            return Version.TryParse(s, out var v) ? v : null;
        }
        var l = Parse(latest);
        var c = Parse(current);
        return l != null && c != null && l > c;
    }

    private static bool IsWeb(string s) =>
        s.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || s.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    private static string ManifestLocation(string feed)
    {
        feed = feed.Trim().Trim('"');
        if (IsWeb(feed))
            return feed.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? feed : feed.TrimEnd('/') + "/update.json";
        return Directory.Exists(feed) ? Path.Combine(feed, "update.json") : feed;
    }

    private static string Resolve(string manifestLocation, string relative)
    {
        if (IsWeb(relative) || Path.IsPathRooted(relative)) return relative;
        if (IsWeb(manifestLocation)) return new Uri(new Uri(manifestLocation), relative).AbsoluteUri;
        return Path.Combine(Path.GetDirectoryName(manifestLocation) ?? "", relative);
    }

    private static HttpClient NewHttp()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("WhiteTide/" + CurrentVersion);
        return http;
    }

    /// <summary>Returns update info if a newer version exists, null if up to date. Throws if the feed can't be read.</summary>
    public static async Task<UpdateInfo?> CheckAsync(string feed)
    {
        if (string.IsNullOrWhiteSpace(feed))
            throw new InvalidOperationException("No update source is set. Add one in Settings > Updates.");

        var manifestLoc = ManifestLocation(feed);
        string text;
        if (IsWeb(manifestLoc))
        {
            using var http = NewHttp();
            http.Timeout = TimeSpan.FromSeconds(15);
            text = await http.GetStringAsync(manifestLoc);
        }
        else
        {
            if (!File.Exists(manifestLoc))
                throw new FileNotFoundException("Update file not found: " + manifestLoc);
            text = await File.ReadAllTextAsync(manifestLoc);
        }

        var root = JsonDocument.Parse(text).RootElement;
        string Str(string name) => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

        var version = Str("version");
        if (!IsNewer(version, CurrentVersion)) return null;

        var package = Str("package");
        var installer = Str("installer");
        if (string.IsNullOrEmpty(package) && string.IsNullOrEmpty(installer))
            throw new InvalidDataException("update.json has no \"package\" or \"installer\" entry.");

        return new UpdateInfo(
            version,
            string.IsNullOrEmpty(package) ? "" : Resolve(manifestLoc, package),
            string.IsNullOrEmpty(Str("sha256")) ? null : Str("sha256"),
            Str("notes"),
            string.IsNullOrEmpty(installer) ? null : Resolve(manifestLoc, installer));
    }

    /// <summary>True if we can replace our own files (per-user install or portable folder).</summary>
    public static bool CanSelfUpdate()
    {
        try
        {
            var probe = Path.Combine(AppDir, ".write-test-" + Environment.ProcessId);
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return true;
        }
        catch { return false; }
    }

    private static async Task CopyToFileAsync(string location, string dest, IProgress<int>? progress)
    {
        if (IsWeb(location))
        {
            using var http = NewHttp();
            using var resp = await http.GetAsync(location, HttpCompletionOption.ResponseHeadersRead);
            resp.EnsureSuccessStatusCode();
            long total = resp.Content.Headers.ContentLength ?? -1;
            await using var src = await resp.Content.ReadAsStreamAsync();
            await using var dst = File.Create(dest);
            var buf = new byte[81920];
            long done = 0;
            int n;
            while ((n = await src.ReadAsync(buf)) > 0)
            {
                await dst.WriteAsync(buf.AsMemory(0, n));
                done += n;
                if (total > 0) progress?.Report((int)(done * 100 / total));
            }
        }
        else
        {
            if (!File.Exists(location)) throw new FileNotFoundException("Update package not found: " + location);
            await using var src = File.OpenRead(location);
            await using var dst = File.Create(dest);
            await src.CopyToAsync(dst);
            progress?.Report(100);
        }
    }

    private static void VerifyHash(string file, string? expected)
    {
        if (string.IsNullOrWhiteSpace(expected)) return;
        using var fs = File.OpenRead(file);
        var actual = Convert.ToHexString(SHA256.HashData(fs));
        if (!actual.Equals(expected.Trim(), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The update package failed its checksum. It was not installed.");
    }

    /// <summary>Downloads, verifies and unpacks the update next to the app. Returns the staging folder.</summary>
    public static async Task<string> StageAsync(UpdateInfo info, IProgress<int>? progress)
    {
        var staging = Path.Combine(AppDir, StagingFolder);
        if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        Directory.CreateDirectory(staging);

        var zip = Path.Combine(Path.GetTempPath(), $"WhiteTide-{info.Version}-{Guid.NewGuid():N}.zip");
        try
        {
            await CopyToFileAsync(info.PackageLocation, zip, progress);
            VerifyHash(zip, info.Sha256);
            var files = Path.Combine(staging, "files");
            ZipFile.ExtractToDirectory(zip, files, overwriteFiles: true);
            var exeName = Path.GetFileName(Environment.ProcessPath ?? "WhiteTide.exe");
            if (!File.Exists(Path.Combine(files, exeName)))
                throw new InvalidDataException($"The update package does not contain {exeName}.");
            return files;
        }
        finally
        {
            try { File.Delete(zip); } catch { }
        }
    }

    /// <summary>
    /// Swaps staged files into the app folder. Running files (the exe) are renamed to *.old first,
    /// which Windows allows. Rolls back if anything fails. Then starts the new version.
    /// </summary>
    public static void ApplyAndRestart(string stagedFiles)
    {
        var moved = new List<(string dest, string? backup)>();
        try
        {
            foreach (var file in Directory.GetFiles(stagedFiles, "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(stagedFiles, file);
                var dest = Path.Combine(AppDir, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                string? backup = null;
                if (File.Exists(dest))
                {
                    backup = dest + ".old";
                    try { if (File.Exists(backup)) File.Delete(backup); } catch { backup = $"{dest}.{Guid.NewGuid():N}.old"; }
                    File.Move(dest, backup);
                }
                File.Move(file, dest);
                moved.Add((dest, backup));
            }
        }
        catch
        {
            for (int i = moved.Count - 1; i >= 0; i--)
            {
                var (dest, backup) = moved[i];
                try
                {
                    if (File.Exists(dest)) File.Delete(dest);
                    if (backup != null) File.Move(backup, dest);
                }
                catch { }
            }
            throw;
        }

        var exe = Environment.ProcessPath ?? Path.Combine(AppDir, "WhiteTide.exe");
        Process.Start(new ProcessStartInfo
        {
            FileName = exe,
            Arguments = $"--wait-pid {Environment.ProcessId} --updated",
            UseShellExecute = false,
            WorkingDirectory = AppDir
        });
    }

    /// <summary>Fallback for read-only installs (e.g. Program Files): download and launch the installer.</summary>
    public static async Task RunInstallerAsync(UpdateInfo info, IProgress<int>? progress)
    {
        if (info.InstallerLocation == null)
            throw new InvalidOperationException(
                "White Tide is installed in a folder it can't write to, and this update has no installer.\n" +
                "Reinstall White Tide for the current user only to get one-click updates.");
        var exe = Path.Combine(Path.GetTempPath(), $"WhiteTide-Setup-{info.Version}.exe");
        await CopyToFileAsync(info.InstallerLocation, exe, progress);
        Process.Start(new ProcessStartInfo { FileName = exe, Arguments = "/SILENT /CLOSEAPPLICATIONS", UseShellExecute = true });
    }

    /// <summary>Remove leftovers from a previous update. Safe to call on every start.</summary>
    public static void CleanupOldFiles()
    {
        try
        {
            foreach (var f in Directory.GetFiles(AppDir, "*.old", SearchOption.AllDirectories))
                try { File.Delete(f); } catch { }
            var staging = Path.Combine(AppDir, StagingFolder);
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        }
        catch { }
    }
}
