using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Win32;

namespace ScrcpyClient.Installer;

public sealed record ReleaseAssetInfo(string TagName, string Version, string? ZipUrl, long ZipSize, string? ChecksumsUrl);

public static class InstallerEngine
{
    public const string AppName = "Scrcpy Clone .NET";
    public const string AppExeName = "ScrcpyClient.exe";
    public const string SetupExeName = "ScrcpyCloneSetup.exe";
    public const string ZipAssetName = "ScrcpyClient-win-x64.zip";
    public const string ChecksumsAssetName = "SHA256SUMS.txt";
    public const string RegistryKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\ScrcpyCloneNet";
    public const string LatestReleaseApiUrl = "https://api.github.com/repos/hamadakio/scrcpy-clone-net/releases/latest";
    public const string RepoUrl = "https://github.com/hamadakio/scrcpy-clone-net";

    private static readonly HttpClient Http = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        c.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("ScrcpyCloneSetup", GetInstallerVersion()));
        c.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return c;
    }

    public static string GetDefaultInstallDir()
        => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "ScrcpyCloneNet");

    public static string GetInstallerVersion()
    {
        var v = Assembly.GetExecutingAssembly().GetName().Version;
        return v is null ? "1.0.0" : $"{Math.Max(0, v.Major)}.{Math.Max(0, v.Minor)}.{Math.Max(0, v.Build)}";
    }

    public static string? GetExistingInstallDir()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RegistryKeyPath);
        return key?.GetValue("InstallLocation") as string;
    }

    public static string? FindSiblingZip()
    {
        var exeDir = AppContext.BaseDirectory;
        var candidate = Path.Combine(exeDir, ZipAssetName);
        return File.Exists(candidate) ? candidate : null;
    }

    public static async Task<ReleaseAssetInfo> FetchLatestReleaseAsync(CancellationToken ct = default)
    {
        using var resp = await Http.GetAsync(LatestReleaseApiUrl, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        string tag = root.TryGetProperty("tag_name", out var t) ? t.GetString() ?? "" : "";
        string ver = tag.TrimStart('v', 'V');
        string? zipUrl = null;
        long zipSize = 0;
        string? sumsUrl = null;

        if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in assets.EnumerateArray())
            {
                string name = asset.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                string? url = asset.TryGetProperty("browser_download_url", out var u) ? u.GetString() : null;
                long size = asset.TryGetProperty("size", out var s) && s.TryGetInt64(out long sv) ? sv : 0;

                if (string.Equals(name, ZipAssetName, StringComparison.OrdinalIgnoreCase))
                {
                    zipUrl = url;
                    zipSize = size;
                }
                else if (string.Equals(name, ChecksumsAssetName, StringComparison.OrdinalIgnoreCase))
                {
                    sumsUrl = url;
                }
            }
        }

        return new ReleaseAssetInfo(tag, ver, zipUrl, zipSize, sumsUrl);
    }

    public static async Task<string> DownloadLatestZipAsync(
        ReleaseAssetInfo release,
        IProgress<(double Percent, string Status)>? progress = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(release.ZipUrl))
            throw new InvalidOperationException($"A release {release.TagName} não contém {ZipAssetName}.");

        var tempDir = Path.Combine(Path.GetTempPath(), "ScrcpyCloneSetup");
        Directory.CreateDirectory(tempDir);
        var zipPath = Path.Combine(tempDir, ZipAssetName);
        var tempPath = zipPath + ".part";

        using (var resp = await Http.GetAsync(release.ZipUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
        {
            resp.EnsureSuccessStatusCode();
            long total = resp.Content.Headers.ContentLength ?? release.ZipSize;
            await using var remote = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using var local = File.Create(tempPath);

            var buf = new byte[81920];
            long received = 0;
            int read;
            while ((read = await remote.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
            {
                await local.WriteAsync(buf.AsMemory(0, read), ct).ConfigureAwait(false);
                received += read;
                if (total > 0)
                {
                    double pct = Math.Clamp(received * 70.0 / total, 0, 70);
                    double mb = received / (1024.0 * 1024.0);
                    double totalMb = total / (1024.0 * 1024.0);
                    progress?.Report((pct, $"Baixando {release.TagName}... {mb:0.0} / {totalMb:0.0} MB"));
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(release.ChecksumsUrl))
        {
            progress?.Report((72, "Verificando integridade SHA-256..."));
            var sums = await Http.GetStringAsync(release.ChecksumsUrl, ct).ConfigureAwait(false);
            var expected = ExtractSha256(sums, ZipAssetName);
            if (expected is not null)
            {
                await using var fs = File.OpenRead(tempPath);
                var actual = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct).ConfigureAwait(false)).ToLowerInvariant();
                if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
                {
                    File.Delete(tempPath);
                    throw new InvalidDataException("Falha na verificação SHA-256 do pacote baixado.");
                }
            }
        }

        File.Move(tempPath, zipPath, overwrite: true);
        return zipPath;
    }

    private static string? ExtractSha256(string content, string fileName)
    {
        foreach (var raw in content.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = raw.Trim().Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 && parts[0].Length == 64 &&
                string.Equals(Path.GetFileName(parts[^1].TrimStart('*')), fileName, StringComparison.OrdinalIgnoreCase))
            {
                return parts[0].ToLowerInvariant();
            }
        }
        return null;
    }

    public static async Task InstallFromZipAsync(
        string zipPath,
        string installDir,
        string version,
        bool createDesktopShortcut,
        int? waitForPid = null,
        IProgress<(double Percent, string Status)>? progress = null,
        CancellationToken ct = default)
    {
        if (!File.Exists(zipPath))
            throw new FileNotFoundException("Pacote .zip não encontrado.", zipPath);

        if (waitForPid is > 0)
        {
            progress?.Report((75, "Aguardando o aplicativo fechar..."));
            try
            {
                var p = Process.GetProcessById(waitForPid.Value);
                if (!p.HasExited)
                    await p.WaitForExitAsync(ct).WaitAsync(TimeSpan.FromSeconds(15), ct).ConfigureAwait(false);
            }
            catch { }
        }

        StopRunningInstances();
        await Task.Delay(300, ct).ConfigureAwait(false);

        Directory.CreateDirectory(installDir);
        progress?.Report((80, "Extraindo arquivos..."));

        await Task.Run(() =>
        {
            ZipFile.ExtractToDirectory(zipPath, installDir, overwriteFiles: true);
        }, ct).ConfigureAwait(false);

        progress?.Report((92, "Copiando instalador/atualizador..."));
        TryCopySelfToInstallDir(installDir);

        progress?.Report((96, "Criando atalhos e registrando no Windows..."));
        string exePath = Path.Combine(installDir, AppExeName);
        string startMenuDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs));
        CreateShortcut(Path.Combine(startMenuDir, $"{AppName}.lnk"), exePath, installDir);

        if (createDesktopShortcut)
        {
            string desktopDir = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            CreateShortcut(Path.Combine(desktopDir, $"{AppName}.lnk"), exePath, installDir);
        }

        RegisterUninstallEntry(installDir, exePath, version);
        progress?.Report((100, "Instalação concluída!"));
    }

    private static void TryCopySelfToInstallDir(string installDir)
    {
        try
        {
            string? selfPath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(selfPath) || !File.Exists(selfPath))
                return;

            string dest = Path.Combine(installDir, SetupExeName);
            if (string.Equals(Path.GetFullPath(selfPath), Path.GetFullPath(dest), StringComparison.OrdinalIgnoreCase))
                return;

            File.Copy(selfPath, dest, overwrite: true);
        }
        catch
        {
            // Non-fatal if currently locked
        }
    }

    private static void StopRunningInstances()
    {
        foreach (var proc in Process.GetProcessesByName("ScrcpyClient"))
        {
            try
            {
                if (!proc.HasExited)
                {
                    proc.Kill(entireProcessTree: true);
                    proc.WaitForExit(3000);
                }
            }
            catch { }
            finally { proc.Dispose(); }
        }
    }

    private static void CreateShortcut(string shortcutPath, string targetExePath, string workingDir)
    {
        var shellType = Type.GetTypeFromProgID("WScript.Shell");
        if (shellType is null)
            return;

        dynamic? shell = Activator.CreateInstance(shellType);
        if (shell is null)
            return;

        dynamic shortcut = shell.CreateShortcut(shortcutPath);
        shortcut.TargetPath = targetExePath;
        shortcut.WorkingDirectory = workingDir;
        shortcut.Description = "Cliente desktop .NET 8 / WPF para scrcpy";
        shortcut.IconLocation = targetExePath;
        shortcut.Save();
    }

    private static void RegisterUninstallEntry(string installDir, string exePath, string version)
    {
        string uninstallExe = Path.Combine(installDir, SetupExeName);
        using var key = Registry.CurrentUser.CreateSubKey(RegistryKeyPath);
        key.SetValue("DisplayName", AppName);
        key.SetValue("DisplayVersion", string.IsNullOrWhiteSpace(version) ? GetInstallerVersion() : version);
        key.SetValue("Publisher", "Akio Hamada");
        key.SetValue("InstallLocation", installDir);
        key.SetValue("DisplayIcon", exePath);
        key.SetValue("UninstallString", $"\"{uninstallExe}\" --uninstall");
        key.SetValue("URLInfoAbout", RepoUrl);
        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
    }

    public static void LaunchInstalledApp(string installDir)
    {
        string exe = Path.Combine(installDir, AppExeName);
        if (File.Exists(exe))
        {
            Process.Start(new ProcessStartInfo(exe)
            {
                WorkingDirectory = installDir,
                UseShellExecute = true,
            });
        }
    }

    public static void Uninstall(string? installDir = null)
    {
        StopRunningInstances();

        string targetDir = string.IsNullOrWhiteSpace(installDir)
            ? (GetExistingInstallDir() ?? GetDefaultInstallDir())
            : installDir;

        try
        {
            string startMenuLink = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), $"{AppName}.lnk");
            if (File.Exists(startMenuLink)) File.Delete(startMenuLink);

            string desktopLink = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), $"{AppName}.lnk");
            if (File.Exists(desktopLink)) File.Delete(desktopLink);
        }
        catch { }

        try
        {
            Registry.CurrentUser.DeleteSubKeyTree(RegistryKeyPath, throwOnMissingSubKey: false);
        }
        catch { }

        if (Directory.Exists(targetDir))
        {
            // Schedule deletion after this installer process exits.
            var psi = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c ping 127.0.0.1 -n 3 > nul & rmdir /s /q \"{targetDir}\"",
                CreateNoWindow = true,
                UseShellExecute = false,
            };
            Process.Start(psi);
        }
    }
}
