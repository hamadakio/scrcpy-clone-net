namespace ScrcpyClient.Adb;

public sealed class AdbDevice
{
    public required string Serial { get; init; }
    public required string State { get; init; }
    public string Model { get; set; } = string.Empty;
    public string Product { get; set; } = string.Empty;
    public int ApiLevel { get; set; }
    public string AndroidVersion { get; set; } = string.Empty;

    public bool IsOnline => string.Equals(State, "device", StringComparison.OrdinalIgnoreCase);

    public bool IsTcpIp => Serial.Contains(':') && !Serial.StartsWith("emulator-", StringComparison.OrdinalIgnoreCase);

    public bool SupportsNativeScrcpyAudio => ApiLevel >= 30;

    public string DisplayName
    {
        get
        {
            var name = !string.IsNullOrWhiteSpace(Model)
                ? Model.Replace('_', ' ')
                : (!string.IsNullOrWhiteSpace(Product) ? Product.Replace('_', ' ') : Serial);
            return name;
        }
    }

    public string VersionLabel
    {
        get
        {
            if (ApiLevel <= 0 && string.IsNullOrWhiteSpace(AndroidVersion))
                return State;
            if (!string.IsNullOrWhiteSpace(AndroidVersion) && ApiLevel > 0)
                return $"Android {AndroidVersion} (API {ApiLevel})";
            if (!string.IsNullOrWhiteSpace(AndroidVersion))
                return $"Android {AndroidVersion}";
            return $"API {ApiLevel}";
        }
    }

    public string AudioSupportLabel
    {
        get
        {
            if (!IsOnline)
                return State;
            return SupportsNativeScrcpyAudio
                ? "Áudio Nativo OK (mudo no celular)"
                : "Android < 11: use Bluetooth A2DP";
        }
    }

    public override string ToString() => $"{DisplayName} ({Serial}) — {VersionLabel}";
}
