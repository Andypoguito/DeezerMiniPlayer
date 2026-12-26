using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace DeezerMiniPlayer.Services;

public sealed record UpdateCheckResult(
    bool IsUpdateAvailable,
    string LatestVersion,
    string? DownloadUrl,
    string? ReleasePageUrl,
    string? ErrorMessage);

public sealed class UpdateService
{
    private string _gitHubRepo = AppInfo.DefaultGitHubRepo;

    public string GitHubRepo
    {
        get => _gitHubRepo;
        set
        {
            var cleaned = NormalizeRepoInput(value);
            if (!string.IsNullOrWhiteSpace(cleaned))
            {
                _gitHubRepo = cleaned;
            }
        }
    }

    public async Task<UpdateCheckResult> CheckGitHubUpdateAsync(CancellationToken ct = default)
    {
        try
        {
            var apiUrl = $"https://api.github.com/repos/{_gitHubRepo}/releases/latest";
            using var req = new HttpRequestMessage(HttpMethod.Get, apiUrl);
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));

            using var resp = await AppInfo.SharedHttpClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            if (resp.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                return new UpdateCheckResult(false, AppInfo.VersionDisplay, null, $"https://github.com/{_gitHubRepo}", "Aucune release publiée sur ce dépôt GitHub.");
            }

            if (!resp.IsSuccessStatusCode)
            {
                return new UpdateCheckResult(false, AppInfo.VersionDisplay, null, null, $"GitHub a répondu {(int)resp.StatusCode}.");
            }

            await using var stream = await resp.Content.ReadAsStreamAsync(ct);
            var release = await JsonSerializer.DeserializeAsync<GitHubReleaseDto>(stream, cancellationToken: ct);
            if (release is null || string.IsNullOrWhiteSpace(release.TagName))
            {
                return new UpdateCheckResult(false, AppInfo.VersionDisplay, null, null, "Réponse GitHub invalide.");
            }

            var remoteVerStr = release.TagName.Trim().TrimStart('v', 'V');
            bool isNewer = TryParseFlexibleVersion(remoteVerStr, out var remoteVersion) &&
                           remoteVersion > AppInfo.CurrentVersion;

            // Prefer Setup.exe asset, fallback to any .exe asset
            var exeAsset = release.Assets?
                .Where(a => !string.IsNullOrWhiteSpace(a.BrowserDownloadUrl) &&
                            a.Name?.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) == true)
                .OrderByDescending(a => a.Name!.Contains("Setup", StringComparison.OrdinalIgnoreCase))
                .FirstOrDefault();

            return new UpdateCheckResult(
                isNewer,
                remoteVerStr,
                exeAsset?.BrowserDownloadUrl,
                release.HtmlUrl ?? $"https://github.com/{_gitHubRepo}/releases",
                null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return new UpdateCheckResult(false, AppInfo.VersionDisplay, null, null, "Impossible de contacter GitHub.");
        }
    }

    public async Task<(bool Success, string? ErrorMessage)> DownloadAndApplyGitHubUpdateAsync(
        string downloadUrl,
        CancellationToken ct = default)
    {
        try
        {
            var tempExePath = Path.Combine(Path.GetTempPath(), "DeezerMiniPlayer-Update.exe");
            TryDeleteFile(tempExePath);

            using (var resp = await AppInfo.SharedHttpClient.GetAsync(downloadUrl, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                if (!resp.IsSuccessStatusCode)
                    return (false, $"Échec du téléchargement ({(int)resp.StatusCode}).");

                await using var netStream = await resp.Content.ReadAsStreamAsync(ct);
                await using var fileStream = new FileStream(tempExePath, FileMode.Create, FileAccess.Write, FileShare.None, 32768, useAsync: true);
                await netStream.CopyToAsync(fileStream, ct);
            }

            if (!IsValidWindowsExecutable(tempExePath))
            {
                TryDeleteFile(tempExePath);
                return (false, "Le fichier téléchargé n'est pas un exécutable Windows valide.");
            }

            return ApplyUpdateFromLocalExe(tempExePath, isTempDownload: true);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return (false, $"Erreur de mise à jour : {ex.Message}");
        }
    }

    public (bool Success, string? ErrorMessage) ApplyUpdateFromLocalExe(string exePath, bool isTempDownload = false)
    {
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
            return (false, "Fichier .exe introuvable.");

        if (!IsValidWindowsExecutable(exePath))
            return (false, "Ce fichier n'est pas un exécutable Windows (.exe) valide.");

        var currentAppExe = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(currentAppExe) &&
            string.Equals(Path.GetFullPath(exePath), Path.GetFullPath(currentAppExe), StringComparison.OrdinalIgnoreCase))
        {
            return (false, "Ce fichier est déjà l'exécutable en cours d'exécution.");
        }

        try
        {
            var fvi = FileVersionInfo.GetVersionInfo(exePath);
            bool looksLikeSetupInstaller =
                Path.GetFileName(exePath).Contains("Setup", StringComparison.OrdinalIgnoreCase) ||
                Path.GetFileName(exePath).Contains("Update", StringComparison.OrdinalIgnoreCase) ||
                (fvi.ProductName?.Contains("Setup", StringComparison.OrdinalIgnoreCase) == true);

            if (looksLikeSetupInstaller)
            {
                // Launch installer silently with auto-relaunch flag; installer closes current instance & updates cleanly
                Process.Start(new ProcessStartInfo
                {
                    FileName = exePath,
                    Arguments = "--quiet --relaunch",
                    UseShellExecute = true
                });
                return (true, null);
            }

            // Otherwise, user selected a standalone DeezerMiniPlayer.exe directly -> hot-swap current exe & relaunch!
            if (string.IsNullOrWhiteSpace(currentAppExe))
                return (false, "Impossible de déterminer l'emplacement actuel de l'application.");

            string targetExe = Path.GetFullPath(currentAppExe);
            string targetDir = Path.GetDirectoryName(targetExe) ?? AppContext.BaseDirectory;
            string sourceExe = Path.GetFullPath(exePath);
            string sysDir = Environment.GetFolderPath(Environment.SpecialFolder.System);

            string cleanupSourceCmd = isTempDownload ? $" & del /f /q \"{sourceExe}\" >nul 2>&1" : string.Empty;
            string cmdArgs = $"/c \"timeout /t 1 /nobreak >nul & copy /y \"{sourceExe}\" \"{targetExe}\" >nul{cleanupSourceCmd} & start \"\" \"{targetExe}\"\"";

            Process.Start(new ProcessStartInfo
            {
                FileName = Path.Combine(sysDir, "cmd.exe"),
                Arguments = cmdArgs,
                WorkingDirectory = targetDir,
                CreateNoWindow = true,
                UseShellExecute = false,
                WindowStyle = ProcessWindowStyle.Hidden
            });

            return (true, null);
        }
        catch (Exception ex)
        {
            return (false, $"Impossible de lancer la mise à jour : {ex.Message}");
        }
    }

    public static string NormalizeRepoInput(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
            return string.Empty;

        var s = input.Trim();

        // Accept full GitHub URLs like https://github.com/Andypoguito/MyNewRepo or owner/repo
        const string ghPrefix = "https://github.com/";
        const string ghHttpPrefix = "http://github.com/";

        if (s.StartsWith(ghPrefix, StringComparison.OrdinalIgnoreCase))
            s = s[ghPrefix.Length..];
        else if (s.StartsWith(ghHttpPrefix, StringComparison.OrdinalIgnoreCase))
            s = s[ghHttpPrefix.Length..];

        if (s.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
            s = s[..^4];

        s = s.Trim('/');
        var parts = s.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2 ? $"{parts[0]}/{parts[1]}" : string.Empty;
    }

    private static bool TryParseFlexibleVersion(string raw, out Version version)
    {
        version = new Version(0, 0);
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        // Strip pre-release suffix like 0.2-beta1 -> 0.2
        var core = raw.Split('-', '+')[0].Trim();
        if (!core.Contains('.'))
        {
            core += ".0";
        }

        if (Version.TryParse(core, out var parsed) && parsed is not null)
        {
            version = new Version(
                Math.Max(0, parsed.Major),
                Math.Max(0, parsed.Minor),
                Math.Max(0, parsed.Build),
                Math.Max(0, parsed.Revision));
            return true;
        }

        return false;
    }

    private static bool IsValidWindowsExecutable(string filePath)
    {
        try
        {
            var info = new FileInfo(filePath);
            if (!info.Exists || info.Length < 4096)
                return false;

            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            int b0 = fs.ReadByte();
            int b1 = fs.ReadByte();
            return b0 == 'M' && b1 == 'Z';
        }
        catch
        {
            return false;
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch { }
    }

    private sealed class GitHubReleaseDto
    {
        [JsonPropertyName("tag_name")]
        public string? TagName { get; set; }

        [JsonPropertyName("html_url")]
        public string? HtmlUrl { get; set; }

        [JsonPropertyName("assets")]
        public List<GitHubAssetDto>? Assets { get; set; }
    }

    private sealed class GitHubAssetDto
    {
        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("browser_download_url")]
        public string? BrowserDownloadUrl { get; set; }
    }
}
