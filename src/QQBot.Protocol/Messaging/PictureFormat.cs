namespace QQBot.Protocol.Messaging
{
    public static class PictureFormat
    {
        internal static string? Extension(byte[]? b)
        {
            if (b != null && b.Length >= 8 && b[0] == 0x89 && b[1] == (byte)'P' && b[2] == (byte)'N' && b[3] == (byte)'G')
                return ".png";
            if (b != null && b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF)
                return ".jpg";
            if (b != null && b.Length >= 6 && b[0] == (byte)'G' && b[1] == (byte)'I' && b[2] == (byte)'F')
                return ".gif";
            if (b != null && b.Length >= 2 && b[0] == (byte)'B' && b[1] == (byte)'M')
                return ".bmp";
            if (b != null && b.Length >= 12 && b[0] == 'R' && b[1] == 'I' && b[2] == 'F' && b[3] == 'F'
                && b[8] == 'W' && b[9] == 'E' && b[10] == 'B' && b[11] == 'P') return ".webp";
            return null;
        }
    }
}
