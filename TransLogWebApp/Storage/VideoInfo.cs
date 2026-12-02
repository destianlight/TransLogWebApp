namespace TransLogWebApp.Storage;

/// <summary>
/// Part 6f1: tells what kind of video file arrived from its first bytes, so it is stored as it came (Android Chrome
/// records MP4 or WebM, iPhone Safari MP4) and served back with the right type. Nothing is converted.
/// </summary>
public static class VideoInfo
{
    /// <summary>The content type and file extension, or null when the bytes are not a known video file.</summary>
    public static (string ContentType, string Extension)? Read(ReadOnlySpan<byte> b)
    {
        if (b.Length < 12)
            return null;
        // WebM / Matroska (EBML header).
        if (b[0] == 0x1A && b[1] == 0x45 && b[2] == 0xDF && b[3] == 0xA3)
            return ("video/webm", ".webm");
        // MP4 / QuickTime: "ftyp" at byte 4, then the brand.
        if (b[4] == 'f' && b[5] == 't' && b[6] == 'y' && b[7] == 'p')
        {
            var quickTime = b[8] == 'q' && b[9] == 't';
            return quickTime ? ("video/quicktime", ".mov") : ("video/mp4", ".mp4");
        }
        return null;
    }
}
