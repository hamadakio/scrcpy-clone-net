using NAudio.CoreAudioApi;

namespace ScrcpyClient.Media;

public sealed record AudioEndpointItem(string? Id, string Name)
{
    public override string ToString() => Name;
}

public static class AudioDeviceHelper
{
    public static List<AudioEndpointItem> GetOutputDevices()
    {
        var items = new List<AudioEndpointItem>
        {
            new(null, "Padrão do Windows"),
        };

        try
        {
            using var enumerator = new MMDeviceEnumerator();
            var devices = enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active);
            foreach (var d in devices)
            {
                try
                {
                    items.Add(new AudioEndpointItem(d.ID, d.FriendlyName));
                }
                finally
                {
                    d.Dispose();
                }
            }
        }
        catch
        {
            // Keep default option only
        }

        return items;
    }

    public static List<AudioEndpointItem> GetInputDevices()
    {
        var items = new List<AudioEndpointItem>();
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            var devices = enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active);
            foreach (var d in devices)
            {
                try
                {
                    items.Add(new AudioEndpointItem(d.ID, d.FriendlyName));
                }
                finally
                {
                    d.Dispose();
                }
            }
        }
        catch
        {
            // Return empty list if audio enumeration fails
        }

        return items;
    }

    public static MMDevice? TryGetDevice(string? deviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceId))
            return null;

        try
        {
            using var enumerator = new MMDeviceEnumerator();
            return enumerator.GetDevice(deviceId);
        }
        catch
        {
            return null;
        }
    }
}
