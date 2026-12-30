namespace ScrcpyClient.Protocol;

public sealed class ScrcpyOptions
{
    public bool Video { get; set; } = true;
    public bool Audio { get; set; } = true;
    public bool Control { get; set; } = true;
    public string VideoCodec { get; set; } = "h264";
    public string AudioCodec { get; set; } = "opus";
    public int MaxSize { get; set; } = 1920;
    public int VideoBitRate { get; set; } = 8_000_000;
    public int AudioBitRate { get; set; } = 128_000;
    public int MaxFps { get; set; } = 60;
    public bool StayAwake { get; set; } = true;
    public bool TurnScreenOffOnStart { get; set; }
    public bool PowerOffOnClose { get; set; }
    public bool ClipboardAutosync { get; set; } = true;
    public bool AudioOnly { get; set; }
}
