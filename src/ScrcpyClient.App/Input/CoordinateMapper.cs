namespace ScrcpyClient.Input;

public static class CoordinateMapper
{
    /// <summary>
    /// Maps a mouse position inside a container (using Uniform letterboxing) back to the
    /// raw Android device screen coordinates, accounting for visual client rotation
    /// (0°, 90°, 180°, or 270° clockwise).
    /// </summary>
    public static bool TryMapToDevice(
        double mouseX,
        double mouseY,
        double containerWidth,
        double containerHeight,
        int videoWidth,
        int videoHeight,
        int clientRotationDegrees,
        out int deviceX,
        out int deviceY)
    {
        deviceX = 0;
        deviceY = 0;

        if (containerWidth <= 0 || containerHeight <= 0 || videoWidth <= 0 || videoHeight <= 0)
            return false;

        int rot = ((clientRotationDegrees % 360) + 360) % 360;
        bool swapped = rot is 90 or 270;

        double displaySrcW = swapped ? videoHeight : videoWidth;
        double displaySrcH = swapped ? videoWidth : videoHeight;

        double scale = Math.Min(containerWidth / displaySrcW, containerHeight / displaySrcH);
        double renderW = displaySrcW * scale;
        double renderH = displaySrcH * scale;
        double offsetX = (containerWidth - renderW) / 2.0;
        double offsetY = (containerHeight - renderH) / 2.0;

        // Outside the actual letterboxed video rectangle
        if (mouseX < offsetX || mouseX > offsetX + renderW ||
            mouseY < offsetY || mouseY > offsetY + renderH)
        {
            return false;
        }

        double u = Math.Clamp((mouseX - offsetX) / renderW, 0.0, 1.0);
        double v = Math.Clamp((mouseY - offsetY) / renderH, 0.0, 1.0);

        // Inverse clockwise rotation transform from displayed (u, v) back to raw video (ru, rv)
        var (ru, rv) = rot switch
        {
            90 => (v, 1.0 - u),
            180 => (1.0 - u, 1.0 - v),
            270 => (1.0 - v, u),
            _ => (u, v),
        };

        deviceX = Math.Clamp((int)Math.Round(ru * (videoWidth - 1)), 0, videoWidth - 1);
        deviceY = Math.Clamp((int)Math.Round(rv * (videoHeight - 1)), 0, videoHeight - 1);
        return true;
    }

    /// <summary>
    /// Computes the aspect ratio (width / height) after applying client rotation.
    /// </summary>
    public static double GetDisplayAspectRatio(int videoWidth, int videoHeight, int clientRotationDegrees)
    {
        if (videoWidth <= 0 || videoHeight <= 0)
            return 9.0 / 16.0;

        int rot = ((clientRotationDegrees % 360) + 360) % 360;
        return (rot is 90 or 270)
            ? (double)videoHeight / videoWidth
            : (double)videoWidth / videoHeight;
    }
}
