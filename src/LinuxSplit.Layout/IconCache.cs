using System.Security.Cryptography;
using System.Text;
using LinuxSplit.Timing;

namespace LinuxSplit.Layout;

/// <summary>
/// Game and segment icons from splits files. LiveSplit stores them as base64 BinaryFormatter Bitmap blobs; the
/// embedded PNG/JPEG/GIF/BMP bytes are found by scanning (never deserialised) and written once to a cache folder,
/// named by the blob's hash. Renderers then load ordinary image files (the desktop directly, browser displays through
/// the display server's image route). The splits data itself is never changed.
/// </summary>
public static class IconCache
{
    /// <summary>Icons larger than this (base64 text) are ignored.</summary>
    public const int MaxBlobChars = 8 << 20;

    /// <summary>The image file for one icon blob, or null when it holds no supported image.</summary>
    public static string? Extract(string? blob, string dir)
    {
        if (string.IsNullOrWhiteSpace(blob) || blob.Length > MaxBlobChars) return null;
        string name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(blob)))[..32].ToLowerInvariant();
        foreach (string ext in new[] { ".png", ".jpg", ".gif", ".bmp" })
            if (File.Exists(Path.Combine(dir, name + ext))) return Path.Combine(dir, name + ext);
        if (File.Exists(Path.Combine(dir, name + ".none"))) return null;
        try
        {
            Directory.CreateDirectory(dir);
            var image = LslFile.ExtractImage(blob);
            string file = Path.Combine(dir, name + (image?.Extension ?? ".none"));
            string temp = file + $".{Environment.ProcessId}.tmp";
            File.WriteAllBytes(temp, image?.Data ?? []);
            File.Move(temp, file, overwrite: true);
            return image is null ? null : file;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Icon files for a run (null entries for segments without an icon).</summary>
    public static LayoutIcons For(Run run, string dir) =>
        new(Extract(run.GameIcon, dir), run.Segments.Select(s => Extract(s.Icon, dir)).ToList());
}
