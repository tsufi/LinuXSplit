using System.Security.Cryptography;
using System.Text;
using Avalonia.Media.Imaging;
using LinuxSplit.Web;

namespace LinuxSplit.Desktop;

/// <summary>
/// Blurred background images for browser displays (Stage F.4): made once per image file, modification time and blur
/// with the same blur as the timer window, saved as PNG in LinuXSplit's cache folder and served like any layout image.
/// Bounded: at most <see cref="MaxFiles"/> files; older ones are deleted (only files this class made, in its own folder).
/// Thread-safe (the display server builds snapshots on its own threads).
/// </summary>
public sealed class BlurredImageFiles(string directory)
{
    public const int MaxFiles = 8;
    private readonly object _gate = new();
    private readonly Dictionary<string, BlurredImage?> _made = [];

    /// <summary>For tests: blurred files made so far.</summary>
    internal int Builds { get; private set; }

    public BlurredImage? Get(string source, double sigma)
    {
        if (!(sigma > 0) || string.IsNullOrEmpty(source)) return null;
        FileInfo info;
        try { info = new FileInfo(source); if (!info.Exists || info.Length > 32 << 20) return null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
        string key = $"{info.FullName}|{info.LastWriteTimeUtc.Ticks}|{info.Length}|{sigma.ToString("R", System.Globalization.CultureInfo.InvariantCulture)}";
        lock (_gate)
        {
            if (_made.TryGetValue(key, out var known) && (known is null || File.Exists(known.Path))) return known;
            string file = Path.Combine(directory, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..24].ToLowerInvariant() + ".png");
            BlurredImage? made = null;
            try
            {
                Directory.CreateDirectory(directory);
                using var original = new Bitmap(source);
                using var blurred = LayoutView.MakeBlurred(original, sigma);
                if (blurred is not null)
                {
                    blurred.Save(file, new PngBitmapEncoderOptions());
                    made = new BlurredImage(file, original.Size.Width, original.Size.Height);
                    Builds++;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or InvalidOperationException) { }
            _made[key] = made;
            Prune();
            return made;
        }
    }

    private void Prune()
    {
        try
        {
            var files = new DirectoryInfo(directory).GetFiles("*.png").OrderByDescending(f => f.LastWriteTimeUtc).ToList();
            foreach (var old in files.Skip(MaxFiles))
            {
                old.Delete();
                foreach (var k in _made.Where(p => p.Value?.Path == old.FullName).Select(p => p.Key).ToList()) _made.Remove(k);
            }
            if (_made.Count > 4 * MaxFiles) _made.Clear(); // failures are remembered too; keep the table small
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
