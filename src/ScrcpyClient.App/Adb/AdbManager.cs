using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using ScrcpyClient.Protocol;

namespace ScrcpyClient.Adb;

public sealed class AdbCommandResult
{
    public int ExitCode { get; init; }
    public string StdOut { get; init; } = string.Empty;
    public string StdErr { get; init; } = string.Empty;
    public bool Success => ExitCode == 0;
}

public sealed class AdbManager
{
    public const string ServerVersion = "5.2";
    public const string DeviceServerPath = "/data/local/tmp/scrcpy-server.jar";
    public const string ServerDownloadUrl = "https://github.com/Genymobile/scrcpy/releases/download/v5.2/scrcpy-server-v5.2";
    public const string ExpectedServerSha256 = "24c077cb675b72adfa759e9d46a561585201a999fba172e196de85c71aae7e56";

    private static readonly HttpClient HttpClient = new() { Timeout = TimeSpan.FromSeconds(60) };

    public string AdbPath { get; }

    public AdbManager(string? explicitAdbPath = null)
    {
        AdbPath = !string.IsNullOrWhiteSpace(explicitAdbPath) && File.Exists(explicitAdbPath)
            ? explicitAdbPath
            : LocateAdbExecutable();
    }

    public static string LocateAdbExecutable()
    {
        var candidates = new List<string>();

        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrEmpty(pathEnv))
        {
            foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                candidates.Add(Path.Combine(dir.Trim(), "adb.exe"));
            }
        }

        var androidHome = Environment.GetEnvironmentVariable("ANDROID_HOME");
        if (!string.IsNullOrWhiteSpace(androidHome))
            candidates.Add(Path.Combine(androidHome, "platform-tools", "adb.exe"));

        var androidSdkRoot = Environment.GetEnvironmentVariable("ANDROID_SDK_ROOT");
        if (!string.IsNullOrWhiteSpace(androidSdkRoot))
            candidates.Add(Path.Combine(androidSdkRoot, "platform-tools", "adb.exe"));

        candidates.Add(@"C:\Program Files (x86)\Android\android-sdk\platform-tools\adb.exe");

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(localAppData))
            candidates.Add(Path.Combine(localAppData, "Android", "Sdk", "platform-tools", "adb.exe"));

        foreach (var candidate in candidates)
        {
            if (File.Exists(candidate))
                return candidate;
        }

        return "adb";
    }

    public async Task<AdbCommandResult> RunAdbAsync(IEnumerable<string> args, CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo
        {
            FileName = AdbPath,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        foreach (var arg in args)
        {
            psi.ArgumentList.Add(arg);
        }

        using var process = Process.Start(psi)
            ?? throw new InvalidOperationException($"Não foi possível iniciar o ADB em '{AdbPath}'.");

        var stdoutTask = process.StandardOutput.ReadToEndAsync(ct);
        var stderrTask = process.StandardError.ReadToEndAsync(ct);

        await process.WaitForExitAsync(ct).ConfigureAwait(false);
        var stdout = await stdoutTask.ConfigureAwait(false);
        var stderr = await stderrTask.ConfigureAwait(false);

        return new AdbCommandResult
        {
            ExitCode = process.ExitCode,
            StdOut = stdout,
            StdErr = stderr,
        };
    }

    public async Task<List<AdbDevice>> ListDevicesAsync(CancellationToken ct = default)
    {
        var result = await RunAdbAsync(["devices", "-l"], ct).ConfigureAwait(false);
        if (!result.Success)
            throw new InvalidOperationException($"Erro ao listar dispositivos ADB: {result.StdErr.Trim()}");

        var devices = AdbParser.ParseDevicesOutput(result.StdOut);

        foreach (var device in devices.Where(d => d.IsOnline))
        {
            var model = await GetPropAsync(device.Serial, "ro.product.model", ct).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(model))
                device.Model = model;

            var release = await GetPropAsync(device.Serial, "ro.build.version.release", ct).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(release))
                device.AndroidVersion = release;

            var sdkStr = await GetPropAsync(device.Serial, "ro.build.version.sdk", ct).ConfigureAwait(false);
            if (int.TryParse(sdkStr, out int apiLevel))
                device.ApiLevel = apiLevel;
        }

        return devices;
    }

    public async Task<string> GetPropAsync(string serial, string prop, CancellationToken ct = default)
    {
        var res = await RunAdbAsync(["-s", serial, "shell", "getprop", prop], ct).ConfigureAwait(false);
        return res.Success ? res.StdOut.Trim() : string.Empty;
    }

    public async Task<string> EnsureServerBinaryAsync(Action<string>? onStatus = null, CancellationToken ct = default)
    {
        var baseDir = AppContext.BaseDirectory;
        var candidatePaths = new[]
        {
            Path.Combine(baseDir, "assets", "scrcpy-server"),
            Path.Combine(Directory.GetCurrentDirectory(), "assets", "scrcpy-server"),
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "assets", "scrcpy-server")),
        };

        foreach (var path in candidatePaths)
        {
            if (File.Exists(path) && await VerifySha256Async(path, ExpectedServerSha256, ct).ConfigureAwait(false))
                return path;
        }

        var downloadTarget = candidatePaths[0];
        Directory.CreateDirectory(Path.GetDirectoryName(downloadTarget)!);

        onStatus?.Invoke("Baixando scrcpy-server v5.2...");
        var tempPath = downloadTarget + ".tmp";
        var bytes = await HttpClient.GetByteArrayAsync(ServerDownloadUrl, ct).ConfigureAwait(false);
        await File.WriteAllBytesAsync(tempPath, bytes, ct).ConfigureAwait(false);

        if (!await VerifySha256Async(tempPath, ExpectedServerSha256, ct).ConfigureAwait(false))
        {
            File.Delete(tempPath);
            throw new InvalidOperationException("Falha na verificação SHA-256 do scrcpy-server baixado.");
        }

        File.Move(tempPath, downloadTarget, overwrite: true);
        return downloadTarget;
    }

    private static async Task<bool> VerifySha256Async(string filePath, string expectedHex, CancellationToken ct)
    {
        await using var fs = File.OpenRead(filePath);
        var hash = await SHA256.HashDataAsync(fs, ct).ConfigureAwait(false);
        var actualHex = Convert.ToHexString(hash).ToLowerInvariant();
        return string.Equals(actualHex, expectedHex, StringComparison.OrdinalIgnoreCase);
    }

    public async Task PushServerAsync(string serial, string localServerPath, CancellationToken ct = default)
    {
        var res = await RunAdbAsync(["-s", serial, "push", localServerPath, DeviceServerPath], ct).ConfigureAwait(false);
        if (!res.Success)
            throw new InvalidOperationException($"Falha ao enviar scrcpy-server: {res.StdErr} {res.StdOut}".Trim());
    }

    public Task<AdbCommandResult> SetupReverseTunnelAsync(string serial, string socketName, int localPort, CancellationToken ct = default)
        => RunAdbAsync(["-s", serial, "reverse", $"localabstract:{socketName}", $"tcp:{localPort}"], ct);

    public Task<AdbCommandResult> RemoveReverseTunnelAsync(string serial, string socketName, CancellationToken ct = default)
        => RunAdbAsync(["-s", serial, "reverse", "--remove", $"localabstract:{socketName}"], ct);

    public Task<AdbCommandResult> SetupForwardTunnelAsync(string serial, int localPort, string socketName, CancellationToken ct = default)
        => RunAdbAsync(["-s", serial, "forward", $"tcp:{localPort}", $"localabstract:{socketName}"], ct);

    public Task<AdbCommandResult> RemoveForwardTunnelAsync(string serial, int localPort, CancellationToken ct = default)
        => RunAdbAsync(["-s", serial, "forward", "--remove", $"tcp:{localPort}"], ct);

    public Process StartServerProcess(
        string serial,
        uint scid,
        ScrcpyOptions options,
        bool tunnelForward,
        Action<string>? onLog = null)
    {
        var psi = new ProcessStartInfo
        {
            FileName = AdbPath,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        psi.ArgumentList.Add("-s");
        psi.ArgumentList.Add(serial);
        psi.ArgumentList.Add("shell");
        psi.ArgumentList.Add($"CLASSPATH={DeviceServerPath}");
        psi.ArgumentList.Add("app_process");
        psi.ArgumentList.Add("/");
        psi.ArgumentList.Add("com.genymobile.scrcpy.Server");
        psi.ArgumentList.Add(ServerVersion);
        psi.ArgumentList.Add($"scid={scid:x8}");
        psi.ArgumentList.Add("log_level=info");

        if (!options.Video)
            psi.ArgumentList.Add("video=false");

        if (!options.Audio)
            psi.ArgumentList.Add("audio=false");
        else
            psi.ArgumentList.Add("audio_source=output");

        if (!options.Control)
            psi.ArgumentList.Add("control=false");

        if (options.Video && !string.Equals(options.VideoCodec, "h264", StringComparison.OrdinalIgnoreCase))
            psi.ArgumentList.Add($"video_codec={options.VideoCodec}");

        if (options.Audio && !string.Equals(options.AudioCodec, "opus", StringComparison.OrdinalIgnoreCase))
            psi.ArgumentList.Add($"audio_codec={options.AudioCodec}");

        if (options.Video && options.VideoBitRate > 0)
            psi.ArgumentList.Add($"video_bit_rate={options.VideoBitRate}");

        if (options.Audio && options.AudioBitRate > 0 && !string.Equals(options.AudioCodec, "raw", StringComparison.OrdinalIgnoreCase))
            psi.ArgumentList.Add($"audio_bit_rate={options.AudioBitRate}");

        if (options.Video && options.MaxSize > 0)
            psi.ArgumentList.Add($"max_size={options.MaxSize}");

        if (options.Video && options.MaxFps > 0)
            psi.ArgumentList.Add($"max_fps={options.MaxFps}");

        if (tunnelForward)
            psi.ArgumentList.Add("tunnel_forward=true");

        if (options.StayAwake)
            psi.ArgumentList.Add("stay_awake=true");

        if (options.PowerOffOnClose)
            psi.ArgumentList.Add("power_off_on_close=true");

        if (!options.ClipboardAutosync)
            psi.ArgumentList.Add("clipboard_autosync=false");

        psi.ArgumentList.Add("cleanup=true");

        var process = new Process
        {
            StartInfo = psi,
            EnableRaisingEvents = true,
        };

        process.OutputDataReceived += (_, e) =>
        {
            if (!string.IsNullOrEmpty(e.Data))
                onLog?.Invoke(e.Data);
        };
        process.ErrorDataReceived += (_, e) =>
        {
            if (!string.IsNullOrEmpty(e.Data))
                onLog?.Invoke(e.Data);
        };

        if (!process.Start())
            throw new InvalidOperationException("Não foi possível iniciar o processo do scrcpy-server.");

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return process;
    }

    /// <summary>
    /// Rotates the Android device deterministically in 90-degree increments.
    /// Android Surface rotation: 0=0°, 1=90° CCW, 2=180°, 3=270° CCW (90° CW).
    /// Pass +1 to rotate left (CCW) or -1 (equivalent to +3) to rotate right (CW).
    /// </summary>
    public async Task<int> RotateDeviceStepAsync(string serial, int deltaSteps, CancellationToken ct = default)
    {
        var currentRes = await RunAdbAsync(["-s", serial, "shell", "settings", "get", "system", "user_rotation"], ct).ConfigureAwait(false);
        int current = 0;
        if (currentRes.Success && int.TryParse(currentRes.StdOut.Trim(), out int parsed))
            current = parsed;

        int next = ((current + deltaSteps) % 4 + 4) % 4;
        await RunAdbAsync(["-s", serial, "shell", "settings", "put", "system", "accelerometer_rotation", "0"], ct).ConfigureAwait(false);
        await RunAdbAsync(["-s", serial, "shell", "settings", "put", "system", "user_rotation", next.ToString()], ct).ConfigureAwait(false);
        return next;
    }

    public async Task<AdbCommandResult> ConnectTcpIpAsync(string hostPort, CancellationToken ct = default)
    {
        return await RunAdbAsync(["connect", hostPort.Trim()], ct).ConfigureAwait(false);
    }

    public async Task<AdbCommandResult> EnableTcpIpAsync(string serial, int port = 5555, CancellationToken ct = default)
    {
        return await RunAdbAsync(["-s", serial, "tcpip", port.ToString()], ct).ConfigureAwait(false);
    }

    private static string EscapeShellSingleQuote(string value)
        => $"'{value.Replace("'", "'\\''")}'";

    public async Task<AdbCommandResult> InstallApkAsync(
        string serial,
        string localPath,
        bool replaceExisting = true,
        bool allowDowngrade = false,
        bool grantPermissions = false,
        CancellationToken ct = default)
    {
        var args = new List<string> { "-s", serial, "install" };
        if (replaceExisting) args.Add("-r");
        if (allowDowngrade) args.Add("-d");
        if (grantPermissions) args.Add("-g");
        args.Add(localPath);
        return await RunAdbAsync(args, ct).ConfigureAwait(false);
    }

    public async Task<AdbCommandResult> InstallMultipleApksAsync(
        string serial,
        IReadOnlyList<string> localPaths,
        bool replaceExisting = true,
        bool allowDowngrade = false,
        bool grantPermissions = false,
        CancellationToken ct = default)
    {
        var args = new List<string> { "-s", serial, "install-multiple" };
        if (replaceExisting) args.Add("-r");
        if (allowDowngrade) args.Add("-d");
        if (grantPermissions) args.Add("-g");
        args.AddRange(localPaths);
        return await RunAdbAsync(args, ct).ConfigureAwait(false);
    }

    public async Task<AdbCommandResult> PushFileAsync(string serial, string localPath, string remoteDir = "/sdcard/Download/", CancellationToken ct = default)
    {
        return await RunAdbAsync(["-s", serial, "push", localPath, remoteDir], ct).ConfigureAwait(false);
    }

    public async Task<AdbCommandResult> PullFileAsync(string serial, string remotePath, string localDestPath, CancellationToken ct = default)
    {
        return await RunAdbAsync(["-s", serial, "pull", remotePath, localDestPath], ct).ConfigureAwait(false);
    }

    public async Task<List<AdbRemoteEntry>> ListRemoteDirectoryAsync(string serial, string remotePath, CancellationToken ct = default)
    {
        string normalized = AdbParser.NormalizeRemotePath(remotePath);
        string lsTarget = normalized == "/" ? "/" : normalized + "/";
        var res = await RunAdbAsync(["-s", serial, "shell", $"ls -la {EscapeShellSingleQuote(lsTarget)}"], ct).ConfigureAwait(false);
        if (!res.Success)
            throw new InvalidOperationException($"Não foi possível listar '{normalized}': {res.StdErr} {res.StdOut}".Trim());
        return AdbParser.ParseLsOutput(res.StdOut, normalized);
    }

    public async Task<AdbCommandResult> CreateRemoteDirectoryAsync(string serial, string remoteDirPath, CancellationToken ct = default)
    {
        string normalized = AdbParser.NormalizeRemotePath(remoteDirPath);
        return await RunAdbAsync(["-s", serial, "shell", $"mkdir -p {EscapeShellSingleQuote(normalized)}"], ct).ConfigureAwait(false);
    }

    public async Task<AdbBluetoothInfo> GetBluetoothInfoAsync(string serial, CancellationToken ct = default)
    {
        var enabledRes = await RunAdbAsync(["-s", serial, "shell", "settings", "get", "global", "bluetooth_on"], ct).ConfigureAwait(false);
        bool isEnabled = enabledRes.Success && enabledRes.StdOut.Trim() == "1";

        var dumpRes = await RunAdbAsync(["-s", serial, "shell", "dumpsys", "bluetooth_manager"], ct).ConfigureAwait(false);
        return dumpRes.Success
            ? AdbParser.ParseBluetoothInfo(dumpRes.StdOut, isEnabled)
            : new AdbBluetoothInfo(null, null, isEnabled);
    }

    public async Task EnableBluetoothAndDiscoverableAsync(string serial, int seconds = 120, CancellationToken ct = default)
    {
        await RunAdbAsync(["-s", serial, "shell", "svc", "bluetooth", "enable"], ct).ConfigureAwait(false);
        await Task.Delay(500, ct).ConfigureAwait(false);
        await RunAdbAsync(
        [
            "-s", serial, "shell", "am", "start",
            "-a", "android.bluetooth.adapter.action.REQUEST_DISCOVERABLE",
            "--ei", "android.bluetooth.adapter.extra.DISCOVERABLE_DURATION",
            seconds.ToString(),
        ], ct).ConfigureAwait(false);
    }

    public async Task<bool> GetAndroidNavBarHiddenAsync(string serial, int apiLevel, CancellationToken ct = default)
    {
        if (apiLevel >= 30)
        {
            var res = await RunAdbAsync(["-s", serial, "shell", "cmd", "overlay", "list"], ct).ConfigureAwait(false);
            return res.Success && res.StdOut.Contains("[x] com.android.internal.systemui.navbar.gestural", StringComparison.OrdinalIgnoreCase);
        }
        else
        {
            var res = await RunAdbAsync(["-s", serial, "shell", "settings", "get", "global", "policy_control"], ct).ConfigureAwait(false);
            return res.Success && AdbParser.IsImmersiveNavHidden(res.StdOut);
        }
    }

    public async Task<AdbCommandResult> SetAndroidNavBarHiddenAsync(string serial, int apiLevel, bool hide, CancellationToken ct = default)
    {
        if (apiLevel >= 30)
        {
            string overlay = hide
                ? "com.android.internal.systemui.navbar.gestural"
                : "com.android.internal.systemui.navbar.threebutton";
            return await RunAdbAsync(["-s", serial, "shell", "cmd", "overlay", "enable", overlay], ct).ConfigureAwait(false);
        }

        if (hide)
        {
            return await RunAdbAsync(["-s", serial, "shell", "settings", "put", "global", "policy_control", "immersive.navigation=*"], ct).ConfigureAwait(false);
        }

        return await RunAdbAsync(["-s", serial, "shell", "settings", "delete", "global", "policy_control"], ct).ConfigureAwait(false);
    }
}
