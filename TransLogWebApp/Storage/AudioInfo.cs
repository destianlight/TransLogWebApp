namespace TransLogWebApp.Storage;

/// <summary>
/// Part 6e: tells what kind of sound file a voice note is from its first bytes, so the file is stored as it came
/// (Android Chrome records WebM/Opus, iPhone Safari MP4/AAC) and served back with the right type. Nothing is converted.
/// </summary>
public static class AudioInfo
{
    /// <summary>The content type and file extension, or null when the bytes are not a known sound file.</summary>
    public static (string ContentType, string Extension)? Read(ReadOnlySpan<byte> b)
    {
        if (b.Length < 12)
            return null;
        // WebM / Matroska (EBML header).
        if (b[0] == 0x1A && b[1] == 0x45 && b[2] == 0xDF && b[3] == 0xA3)
            return ("audio/webm", ".webm");
        // Ogg.
        if (b[0] == 'O' && b[1] == 'g' && b[2] == 'g' && b[3] == 'S')
            return ("audio/ogg", ".ogg");
        // MP4 / M4A: "ftyp" at byte 4.
        if (b[4] == 'f' && b[5] == 't' && b[6] == 'y' && b[7] == 'p')
            return ("audio/mp4", ".m4a");
        // WAV.
        if (b[0] == 'R' && b[1] == 'I' && b[2] == 'F' && b[3] == 'F' && b[8] == 'W' && b[9] == 'A' && b[10] == 'V' && b[11] == 'E')
            return ("audio/wav", ".wav");
        // MP3 with a tag, or a bare MP3 frame.
        if ((b[0] == 'I' && b[1] == 'D' && b[2] == '3') || (b[0] == 0xFF && (b[1] & 0xE6) == 0xE2))
            return ("audio/mpeg", ".mp3");
        // Raw AAC (ADTS).
        if (b[0] == 0xFF && (b[1] & 0xF6) == 0xF0)
            return ("audio/aac", ".aac");
        return null;
    }
}
