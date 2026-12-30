using System.Globalization;
using System.Text.RegularExpressions;

namespace ScrcpyClient.Adb;

public sealed record AdbBluetoothInfo(string? MacAddress, string? Name, bool IsEnabled);

public sealed record AdbRemoteEntry(
    string Name,
    string FullPath,
    bool IsDirectory,
    long SizeBytes,
    string ModifiedText)
{
    public bool IsHidden => Name.StartsWith('.');
    public string IconGlyph => IsDirectory ? "📁" : "📄";
    public string FormattedSize => IsDirectory ? "Pasta" : FormatBytes(SizeBytes);

    public static string FormatBytes(long bytes)
    {
        if (bytes < 0) return "—";
        if (bytes < 1024) return $"{bytes} B";
        double kb = bytes / 1024.0;
        if (kb < 1024) return $"{kb:0.#} KB";
        double mb = kb / 1024.0;
        if (mb < 1024) return $"{mb:0.#} MB";
        double gb = mb / 1024.0;
        return $"{gb:0.##} GB";
    }
}

public static partial class AdbParser
{
    [GeneratedRegex(@"address:\s*([0-9A-Fa-f]{2}(?::[0-9A-Fa-f]{2}){5})", RegexOptions.IgnoreCase)]
    private static partial Regex BtAddressRegex();

    [GeneratedRegex(@"^\s*name:\s*(.+?)\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex BtNameRegex();

    [GeneratedRegex(@"^([dlcbps-])\S+\s+\d+\s+\S+\s+\S+\s+(\d+)\s+(\d{4}-\d{2}-\d{2}\s+\d{2}:\d{2})\s+(.+)$")]
    private static partial Regex LsLineRegex();

    /// <summary>
    /// Parses output from `adb devices -l` into structured <see cref="AdbDevice"/> entries.
    /// </summary>
    public static List<AdbDevice> ParseDevicesOutput(string output)
    {
        var devices = new List<AdbDevice>();
        if (string.IsNullOrWhiteSpace(output))
            return devices;

        var lines = output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim();
            if (string.IsNullOrEmpty(line) ||
                line.StartsWith("List of devices", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("*", StringComparison.Ordinal))
            {
                continue;
            }

            var tokens = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length < 2)
                continue;

            var serial = tokens[0];
            var state = tokens[1];
            string model = string.Empty;
            string product = string.Empty;

            for (int i = 2; i < tokens.Length; i++)
            {
                var token = tokens[i];
                if (token.StartsWith("model:", StringComparison.OrdinalIgnoreCase))
                {
                    model = token["model:".Length..].Replace('_', ' ');
                }
                else if (token.StartsWith("product:", StringComparison.OrdinalIgnoreCase))
                {
                    product = token["product:".Length..];
                }
            }

            devices.Add(new AdbDevice
            {
                Serial = serial,
                State = state,
                Model = model,
                Product = product,
            });
        }

        return devices;
    }

    public static string NormalizeRemotePath(string? remotePath)
    {
        if (string.IsNullOrWhiteSpace(remotePath))
            return "/sdcard";

        var normalized = remotePath.Trim().Replace('\\', '/');
        if (!normalized.StartsWith('/'))
            normalized = "/" + normalized;

        while (normalized.Contains("//", StringComparison.Ordinal))
            normalized = normalized.Replace("//", "/", StringComparison.Ordinal);

        if (normalized.Length > 1 && normalized.EndsWith('/'))
            normalized = normalized.TrimEnd('/');

        return normalized;
    }

    public static List<AdbRemoteEntry> ParseLsOutput(string output, string parentPath)
    {
        var entries = new List<AdbRemoteEntry>();
        if (string.IsNullOrWhiteSpace(output))
            return entries;

        string parent = NormalizeRemotePath(parentPath);

        foreach (var rawLine in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            if (string.IsNullOrEmpty(line) || line.StartsWith("total ", StringComparison.OrdinalIgnoreCase))
                continue;

            var match = LsLineRegex().Match(line);
            if (!match.Success)
                continue;

            char typeChar = match.Groups[1].Value[0];
            long size = long.TryParse(match.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long s) ? s : 0;
            string modified = match.Groups[3].Value;
            string rawName = match.Groups[4].Value;

            bool isDirectory = typeChar == 'd';
            string name = rawName;
            if (typeChar == 'l')
            {
                int arrowIdx = rawName.IndexOf(" -> ", StringComparison.Ordinal);
                if (arrowIdx >= 0)
                {
                    string target = rawName[(arrowIdx + 4)..];
                    name = rawName[..arrowIdx];
                    isDirectory = target.StartsWith('/') || target.EndsWith('/');
                }
            }

            if (name is "." or "..")
                continue;

            string fullPath = parent == "/" ? "/" + name : parent + "/" + name;
            entries.Add(new AdbRemoteEntry(name, fullPath, isDirectory, isDirectory ? 0 : size, modified));
        }

        return entries
            .OrderByDescending(e => e.IsDirectory)
            .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static AdbBluetoothInfo ParseBluetoothInfo(string dumpsysOutput, bool isEnabled = false)
    {
        if (string.IsNullOrWhiteSpace(dumpsysOutput))
            return new AdbBluetoothInfo(null, null, isEnabled);

        string? mac = null;
        var macMatch = BtAddressRegex().Match(dumpsysOutput);
        if (macMatch.Success)
            mac = macMatch.Groups[1].Value.ToUpperInvariant();

        string? name = null;
        var nameMatch = BtNameRegex().Match(dumpsysOutput);
        if (nameMatch.Success)
        {
            var candidate = nameMatch.Groups[1].Value.Trim();
            if (!string.IsNullOrWhiteSpace(candidate) && !string.Equals(candidate, "null", StringComparison.OrdinalIgnoreCase))
                name = candidate;
        }

        return new AdbBluetoothInfo(mac, name, isEnabled);
    }

    public static string? NormalizeMacHex(string? mac)
    {
        if (string.IsNullOrWhiteSpace(mac))
            return null;

        Span<char> hex = stackalloc char[12];
        int count = 0;
        foreach (char c in mac)
        {
            if (c is ':' or '-' or ' ')
                continue;
            if (!Uri.IsHexDigit(c))
                return null;
            if (count >= 12)
                return null;
            hex[count++] = char.ToLowerInvariant(c);
        }

        return count == 12 ? new string(hex) : null;
    }

    public static bool TryParseMacToUInt64(string? mac, out ulong address)
    {
        address = 0;
        var normalized = NormalizeMacHex(mac);
        if (normalized is null)
            return false;

        return ulong.TryParse(normalized, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out address);
    }

    public static bool IsImmersiveNavHidden(string? policyControlValue)
    {
        if (string.IsNullOrWhiteSpace(policyControlValue))
            return false;

        var val = policyControlValue.Trim();
        return val.Contains("immersive.navigation=*", StringComparison.OrdinalIgnoreCase)
            || val.Contains("immersive.full=*", StringComparison.OrdinalIgnoreCase);
    }
}
