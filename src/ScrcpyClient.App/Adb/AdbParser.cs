using System.Globalization;
using System.Text.RegularExpressions;

namespace ScrcpyClient.Adb;

public sealed record AdbBluetoothInfo(string? MacAddress, string? Name, bool IsEnabled);

public static partial class AdbParser
{
    [GeneratedRegex(@"address:\s*([0-9A-Fa-f]{2}(?::[0-9A-Fa-f]{2}){5})", RegexOptions.IgnoreCase)]
    private static partial Regex BtAddressRegex();

    [GeneratedRegex(@"^\s*name:\s*(.+?)\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex BtNameRegex();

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
}
