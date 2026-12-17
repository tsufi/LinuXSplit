using System.Diagnostics;

namespace LinuxSplit.Visual;

/// <summary>
/// Text recognition with a locally installed Tesseract (Apache-2.0), run as a separate process per request with the
/// image on standard input. Nothing is sent over the network. Unavailable (and reported as such) when Tesseract is
/// not installed.
/// </summary>
public sealed class TesseractOcr : IOcrEngine
{
    private readonly string? _tool;

    public TesseractOcr(string language = "eng", int pageSegmentation = 7)
    {
        _tool = ProcessCaptureSource.FindTool("tesseract");
        Language = System.Text.RegularExpressions.Regex.IsMatch(language, "^[a-z_+]{3,32}$") ? language : "eng";
        PageSegmentation = Math.Clamp(pageSegmentation, 3, 13);
    }

    public bool Available => _tool is not null;
    public string Language { get; }
    /// <summary>Tesseract page segmentation mode (7 = a single line of text).</summary>
    public int PageSegmentation { get; }
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(3);

    public string? Recognize(RgbaImage image)
    {
        if (_tool is null) return null;
        // Upscale small regions: Tesseract works best with text at least ~30 px high.
        if (image.Height < 48) image = Upscale(image, 48.0 / image.Height);
        image = Binarize(image);
        var psi = new ProcessStartInfo(_tool) { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in new[] { "stdin", "stdout", "-l", Language, "--psm", PageSegmentation.ToString(), "--oem", "1" }) psi.ArgumentList.Add(a);
        psi.Environment["OMP_THREAD_LIMIT"] = "1"; // keep CPU use low next to a game
        try
        {
            using var p = Process.Start(psi);
            if (p is null) return null;
            var output = p.StandardOutput.ReadToEndAsync();
            _ = p.StandardError.ReadToEndAsync();
            using (var stdin = p.StandardInput.BaseStream) stdin.Write(image.EncodePng());
            if (!p.WaitForExit(Timeout)) { try { p.Kill(true); } catch (InvalidOperationException) { } return null; }
            return p.ExitCode == 0 ? output.Result.Trim() : null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException) { return null; }
    }

    /// <summary>
    /// Greyscale + Otsu threshold, dark text on a light background (light-on-dark game text is inverted). Game
    /// fonts on coloured or textured backgrounds are read far more reliably this way.
    /// </summary>
    public static RgbaImage Binarize(RgbaImage img)
    {
        int n = img.Width * img.Height;
        var luma = new byte[n];
        var hist = new int[256];
        for (int i = 0; i < n; i++) { luma[i] = (byte)FrameAnalyzer.Luma(img.Pixels, i * 4); hist[luma[i]]++; }
        double total = 0;
        for (int t = 0; t < 256; t++) total += t * hist[t];
        double sumB = 0, best = -1; int wB = 0, threshold = 128;
        for (int t = 0; t < 256; t++)
        {
            wB += hist[t];
            if (wB == 0) continue;
            int wF = n - wB;
            if (wF == 0) break;
            sumB += t * hist[t];
            double mB = sumB / wB, mF = (total - sumB) / wF, between = (double)wB * wF * (mB - mF) * (mB - mF);
            if (between > best) { best = between; threshold = t; }
        }
        int above = 0;
        for (int i = 0; i < n; i++) if (luma[i] > threshold) above++;
        bool lightText = above < n / 2; // the minority class is the text
        var o = new RgbaImage(img.Width, img.Height);
        for (int i = 0; i < n; i++)
        {
            bool text = lightText ? luma[i] > threshold : luma[i] <= threshold;
            byte v = text ? (byte)0 : (byte)255;
            o.Pixels[i * 4] = o.Pixels[i * 4 + 1] = o.Pixels[i * 4 + 2] = v; o.Pixels[i * 4 + 3] = 255;
        }
        return o;
    }

    private static RgbaImage Upscale(RgbaImage img, double factor)
    {
        int w = Math.Min(4000, (int)Math.Ceiling(img.Width * factor)), h = Math.Min(400, (int)Math.Ceiling(img.Height * factor));
        var o = new RgbaImage(w, h);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                Buffer.BlockCopy(img.Pixels, ((y * img.Height / h) * img.Width + x * img.Width / w) * 4, o.Pixels, (y * w + x) * 4, 4);
        return o;
    }
}
