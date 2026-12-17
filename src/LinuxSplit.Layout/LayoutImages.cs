namespace LinuxSplit.Layout;

/// <summary>Background image placement shared by the renderers (the web display uses the equivalent CSS).</summary>
public static class LayoutImages
{
    /// <summary>
    /// LiveSplit's background image blur: ImageBlur 0-1 is a Gaussian blur with a standard deviation of ImageBlur × 10
    /// pixels of the source image (LiveSplit 1.8 multiplies by the display scale too; LinuXSplit uses image pixels).
    /// </summary>
    public static double BlurSigma(double imageBlur) => double.IsFinite(imageBlur) ? Math.Clamp(imageBlur, 0, 1) * 10 : 0;

    /// <summary>
    /// How an image is blurred: downscaled by <c>Scale</c> first (a wide blur needs no full-resolution detail), then
    /// blurred with <c>Sigma</c> pixels of the smaller image. At most 1.5 pixels, so the kernel stays small (the
    /// smooth result is scaled back up when drawn).
    /// </summary>
    public static (double Scale, double Sigma) BlurPlan(double sigma)
    {
        if (!(sigma > 0)) return (1, 0);
        double scale = Math.Max(1, sigma / 1.5);
        return (scale, sigma / scale);
    }

    /// <summary>
    /// A separable Gaussian blur of 4-byte pixels in place (each byte blurred on its own, so the channel order and
    /// premultiplied alpha do not matter). Pixels beyond the edges repeat the edge pixel, so edges do not darken.
    /// </summary>
    public static void Blur(byte[] pixels, int width, int height, double sigma)
    {
        if (!(sigma > 0) || width <= 0 || height <= 0 || pixels.Length < width * height * 4) return;
        int radius = Math.Max(1, (int)Math.Ceiling(3 * sigma));
        var kernel = new float[radius + 1];
        float total = 0;
        for (int i = 0; i <= radius; i++)
        {
            kernel[i] = (float)Math.Exp(-i * i / (2 * sigma * sigma));
            total += i == 0 ? kernel[i] : 2 * kernel[i];
        }
        for (int i = 0; i <= radius; i++) kernel[i] /= total;
        var temp = new float[width * height * 4];
        System.Threading.Tasks.Parallel.For(0, height, y =>
        {
            int row = y * width;
            for (int x = 0; x < width; x++)
                for (int c = 0; c < 4; c++)
                {
                    float sum = kernel[0] * pixels[(row + x) * 4 + c];
                    for (int i = 1; i <= radius; i++)
                        sum += kernel[i] * (pixels[(row + Math.Max(0, x - i)) * 4 + c] + pixels[(row + Math.Min(width - 1, x + i)) * 4 + c]);
                    temp[(row + x) * 4 + c] = sum;
                }
        });
        System.Threading.Tasks.Parallel.For(0, height, y =>
        {
            for (int x = 0; x < width; x++)
                for (int c = 0; c < 4; c++)
                {
                    float sum = kernel[0] * temp[(y * width + x) * 4 + c];
                    for (int i = 1; i <= radius; i++)
                        sum += kernel[i] * (temp[(Math.Max(0, y - i) * width + x) * 4 + c] + temp[(Math.Min(height - 1, y + i) * width + x) * 4 + c]);
                    pixels[(y * width + x) * 4 + c] = (byte)Math.Clamp((int)Math.Round(sum), 0, 255);
                }
        });
    }

    /// <summary>
    /// Where an image of <paramref name="imageWidth"/> × <paramref name="imageHeight"/> is drawn in an area: Fill covers
    /// it (cropped, as LiveSplit draws its background image), Fit shows the whole image, Stretch fills it exactly,
    /// Center keeps the original size. The alignment decides which part stays visible. Tile is drawn by the renderer.
    /// </summary>
    public static (double X, double Y, double Width, double Height) Place(double imageWidth, double imageHeight,
        double x, double y, double width, double height, ImageFit fit, ImageAlign align)
    {
        if (imageWidth <= 0 || imageHeight <= 0 || fit == ImageFit.Stretch) return (x, y, width, height);
        double scale = fit switch
        {
            ImageFit.Fill => Math.Max(width / imageWidth, height / imageHeight),
            ImageFit.Fit => Math.Min(width / imageWidth, height / imageHeight),
            _ => 1,
        };
        double w = imageWidth * scale, h = imageHeight * scale;
        double left = align switch { ImageAlign.Left => 0, ImageAlign.Right => width - w, _ => (width - w) / 2 };
        double top = align switch { ImageAlign.Top => 0, ImageAlign.Bottom => height - h, _ => (height - h) / 2 };
        return (x + left, y + top, w, h);
    }

    /// <summary>The CSS background-size and background-position for an image fit and alignment.</summary>
    public static (string Size, string Position, string Repeat) Css(ImageFit fit, ImageAlign align)
    {
        string position = align switch
        {
            ImageAlign.Top => "center top", ImageAlign.Bottom => "center bottom", ImageAlign.Left => "left center", ImageAlign.Right => "right center", _ => "center",
        };
        return fit switch
        {
            ImageFit.Fit => ("contain", position, "no-repeat"),
            ImageFit.Stretch => ("100% 100%", position, "no-repeat"),
            ImageFit.Center => ("auto", position, "no-repeat"),
            ImageFit.Tile => ("auto", "left top", "repeat"),
            _ => ("cover", position, "no-repeat"),
        };
    }
}
