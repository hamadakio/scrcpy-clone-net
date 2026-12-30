using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace ScrcpyClient.Updates;

public sealed record UpdateReleaseInfo(
    string TagName,
    string Version,
    string Title,
    string Notes,
    string HtmlUrl,
    string? ZipDownloadUrl,
    long ZipSizeBytes,
    string? ChecksumsUrl);

public sealed record UpdateCheckResult(
    bool IsUpdateAvailable,
    string CurrentVersion,
    UpdateReleaseInfo? Latest,
    string? ErrorMessage);

public static class GitHubUpdateService
{
    public const string RepoOwner = "hamadakio";
    public const string RepoName = "scrcpy-clone-net";
    public const string ReleasesPageUrl = $"https://github.com/{RepoOwner}/{RepoName}/releases";
    public const string LatestReleaseApiUrl = $"https://api.github.com/repos/{RepoOwner}/{RepoName}/releases/latest";
    public const string ZipAssetName = "ScrcpyClient-win-x64.zip";
    public const string InstallerAssetName = "ScrcpyCloneSetup.exe";
    public const string ChecksumsAssetName = "SHA256SUMS.txt";

    private static readonly HttpClient Http = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("ScrcpyCloneNet", GetCurrentVersionString()));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }

    public static string GetCurrentVersionString()
    {
        var v = Assembly.GetExecutingAssembly().GetName().Version;
        if (v is null)
            return "1.0.0";
        return $"{Math.Max(0, v.Major)}.{Math.Max(0, v.Minor)}.{Math.Max(0, v.Build)}";
    }

    public static Version ParseVersion(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return new Version(0, 0, 0);

        var cleaned = raw.Trim();
        if (cleaned.StartsWith('v') || cleaned.StartsWith('V'))
            cleaned = cleaned[1..];

        int dash = cleaned.IndexOf('-');
        if (dash >= 0)
            cleaned = cleaned[..dash];

        int plus = cleaned.IndexOf('+');
        if (plus >= 0)
            cleaned = cleaned[..plus];

        var parts = cleaned.Split('.');
        int major = parts.Length > 0 && int.TryParse(parts[0], out int ma) ? ma : 0;
        int minor = parts.Length > 1 && int.TryParse(parts[1], out int mi) ? mi : 0;
        int patch = parts.Length > 2 && int.TryParse(parts[2], out int pa) ? pa : 0;
        return new Version(major, minor, patch);
    }

    public static bool IsNewerVersion(string currentVersion, string candidateVersion)
    {
        return ParseVersion(candidateVersion) > ParseVersion(currentVersion);
    }

    public static UpdateReleaseInfo ParseReleaseJson(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        string tagName = root.TryGetProperty("tag_name", out var tagEl) ? tagEl.GetString() ?? "" : "";
        string title = root.TryGetProperty("name", out var nameEl) ? nameEl.GetString() ?? tagName : tagName;
        string notes = root.TryGetProperty("body", out var bodyEl) ? bodyEl.GetString() ?? "" : "";
        string htmlUrl = root.TryGetProperty("html_url", out var urlEl) ? urlEl.GetString() ?? ReleasesPageUrl : ReleasesPageUrl;

        string? zipUrl = null;
        long zipSize = 0;
        string? checksumsUrl = null;

        if (root.TryGetProperty("assets", out var assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in assetsEl.EnumerateArray())
            {
                var assetName = asset.TryGetProperty("name", out var an) ? an.GetString() ?? "" : "";
                var downloadUrl = asset.TryGetProperty("browser_download_url", out var du) ? du.GetString() : null;
                long size = asset.TryGetProperty("size", out var sz) && sz.TryGetInt64(out long s) ? s : 0;

                if (string.Equals(assetName, ZipAssetName, StringComparison.OrdinalIgnoreCase) ||
                    (zipUrl is null && assetName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)))
                {
                    zipUrl = downloadUrl;
                    zipSize = size;
                }
                else if (string.Equals(assetName, ChecksumsAssetName, StringComparison.OrdinalIgnoreCase))
                {
                    checksumsUrl = downloadUrl;
                }
            }
        }

        var version = ParseVersion(tagName).ToString(3);
        return new UpdateReleaseInfo(tagName, version, title, notes, htmlUrl, zipUrl, zipSize, checksumsUrl);
    }

    public static string? ParseSha256Sum(string sumsContent, string fileName)
    {
        if (string.IsNullOrWhiteSpace(sumsContent) || string.IsNullOrWhiteSpace(fileName))
            return null;

        foreach (var rawLine in sumsContent.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            var parts = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2)
                continue;

            var hash = parts[0].Trim().ToLowerInvariant();
            var name = parts[^1].TrimStart('*').Trim();
            if (hash.Length == 64 &&
                (string.Equals(name, fileName, StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(Path.GetFileName(name), fileName, StringComparison.OrdinalIgnoreCase)))
            {
                return hash;
            }
        }

        return null;
    }

    public static async Task<UpdateCheckResult> CheckForUpdateAsync(CancellationToken ct = default)
    {
        string current = GetCurrentVersionString();
        try
        {
            using var response = await Http.GetAsync(LatestReleaseApiUrl, ct).ConfigureAwait(false);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
                return new UpdateCheckResult(false, current, null, "Nenhuma release publicada ainda no GitHub.");

            response.EnsureSuccessStatusCode();
            var json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var release = ParseReleaseJson(json);
            bool newer = IsNewerVersion(current, release.TagName);
            return new UpdateCheckResult(newer, current, release, null);
        }
        catch (Exception ex)
        {
            return new UpdateCheckResult(false, current, null, $"Não foi possível verificar atualizações: {ex.Message}");
        }
    }

    public static async Task<string> DownloadReleaseZipAsync(
        UpdateReleaseInfo release,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(release.ZipDownloadUrl))
            throw new InvalidOperationException($"A release {release.TagName} não possui pacote {ZipAssetName}.");

        var tempDir = Path.Combine(Path.GetTempPath(), "ScrcpyCloneNetUpdate");
        Directory.CreateDirectory(tempDir);
        var zipPath = Path.Combine(tempDir, $"ScrcpyClient-{release.Version}.zip");
        var tempZip = zipPath + ".download";

        using (var response = await Http.GetAsync(release.ZipDownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
        {
            response.EnsureSuccessStatusCode();
            long total = response.Content.Headers.ContentLength ?? release.ZipSizeBytes;

            await using var remote = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using var local = File.Create(tempZip);

            var buffer = new byte[81920];
            long received = 0;
            int read;
            while ((read = await remote.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                await local.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                received += read;
                if (total > 0)
                    progress?.Report(Math.Clamp(received * 100.0 / total, 0, 100));
            }
        }

        if (!string.IsNullOrWhiteSpace(release.ChecksumsUrl))
        {
            var sums = await Http.GetStringAsync(release.ChecksumsUrl, ct).ConfigureAwait(false);
            var expected = ParseSha256Sum(sums, ZipAssetName);
            if (!string.IsNullOrWhiteSpace(expected))
            {
                await using var fs = File.OpenRead(tempZip);
                var actual = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct).ConfigureAwait(false)).ToLowerInvariant();
                if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
                {
                    File.Delete(tempZip);
                    throw new InvalidDataException("Falha na verificação SHA-256 do pacote baixado.");
                }
            }
        }

        File.Move(tempZip, zipPath, overwrite: true);
        progress?.Report(100);
        return zipPath;
    }

    public static bool ValidateUpdateZip(string zipPath)
    {
        if (string.IsNullOrWhiteSpace(zipPath) || !File.Exists(zipPath))
            return false;

        try
        {
            using var archive = ZipFile.OpenRead(zipPath);
            return archive.Entries.Any(e =>
                string.Equals(e.FullName.Replace('\\', '/'), "ScrcpyClient.exe", StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return false;
        }
    }

    public static void LaunchUpdateAndExit(string localZipPath)
    {
        if (!ValidateUpdateZip(localZipPath))
            throw new InvalidDataException("O arquivo .zip selecionado não contém ScrcpyClient.exe na raiz.");

        string installDir = AppContext.BaseDirectory.TrimEnd('\\', '/');
        int currentPid = Environment.ProcessId;
        string installerPath = Path.Combine(installDir, InstallerAssetName);

        if (File.Exists(installerPath))
        {
            var psi = new ProcessStartInfo
            {
                FileName = installerPath,
                UseShellExecute = false,
            };
            psi.ArgumentList.Add("--update");
            psi.ArgumentList.Add("--pid");
            psi.ArgumentList.Add(currentPid.ToString());
            psi.ArgumentList.Add("--source");
            psi.ArgumentList.Add(localZipPath);
            psi.ArgumentList.Add("--target");
            psi.ArgumentList.Add(installDir);
            psi.ArgumentList.Add("--relaunch");
            Process.Start(psi);
        }
        else
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "ScrcpyCloneNetUpdate");
            Directory.CreateDirectory(tempDir);
            var scriptPath = Path.Combine(tempDir, "apply-update.ps1");

            string safeZip = localZipPath.Replace("'", "''");
            string safeDir = installDir.Replace("'", "''");

            var script = $$"""
                $ErrorActionPreference = 'Stop'
                try { Wait-Process -Id {{currentPid}} -Timeout 20 -ErrorAction SilentlyContinue } catch {}
                Start-Sleep -Milliseconds 400
                Expand-Archive -Path '{{safeZip}}' -DestinationPath '{{safeDir}}' -Force
                $exe = Join-Path '{{safeDir}}' 'ScrcpyClient.exe'
                if (Test-Path $exe) { Start-Process -FilePath $exe }
                """;
            File.WriteAllText(scriptPath, script);

            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("-NoProfile");
            psi.ArgumentList.Add("-ExecutionPolicy");
            psi.ArgumentList.Add("Bypass");
            psi.ArgumentList.Add("-WindowStyle");
            psi.ArgumentList.Add("Hidden");
            psi.ArgumentList.Add("-File");
            psi.ArgumentList.Add(scriptPath);
            Process.Start(psi);
        }
    }

    public static void OpenReleasesPage(string? url = null)
    {
        Process.Start(new ProcessStartInfo(string.IsNullOrWhiteSpace(url) ? ReleasesPageUrl : url)
        {
            UseShellExecute = true,
        });
    }
}
