namespace GhostGal.Core.Ocr;

/// <summary>
/// Pure-C# Layer 2 ROI image preprocessing tailored for commercial Galgame horizontal ADV dialogue boxes
/// (translucent boxes, light text with dark outlines, low contrast). Strictly zero external dependencies
/// and zero impact on Layer 1 rendering.
/// </summary>
public static class OcrImagePreprocessor
{
    public static RoiFrameBitmap Apply(
        RoiFrameBitmap source,
        OcrPreprocessMode mode,
        byte binarizeThreshold = 160)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (mode == OcrPreprocessMode.None || source.Width <= 0 || source.Height <= 0)
        {
            return source;
        }

        int width = source.Width;
        int height = source.Height;
        int srcStride = source.Stride;
        int dstStride = width * 4;
        if (srcStride < dstStride || source.BgraPixels.Length < (long)srcStride * height)
        {
            return source;
        }

        byte[] output = new byte[dstStride * height];
        ReadOnlySpan<byte> src = source.BgraPixels;
        Span<byte> dst = output;

        // Compute mean Rec.601 luminance once when needed for HighContrast or AutoInvert.
        double meanLuma = 128.0;
        if (mode is OcrPreprocessMode.HighContrast or OcrPreprocessMode.AutoInvert)
        {
            long sum = 0;
            long count = 0;
            for (int y = 0; y < height; y++)
            {
                int rowOff = y * srcStride;
                for (int x = 0; x < width; x++)
                {
                    int i = rowOff + (x * 4);
                    sum += ComputeLuma(src[i], src[i + 1], src[i + 2]);
                    count++;
                }
            }
            if (count > 0)
            {
                meanLuma = (double)sum / count;
            }
        }

        bool shouldInvert = mode == OcrPreprocessMode.AutoInvert && meanLuma < 128.0;
        byte threshold = Math.Clamp(binarizeThreshold, (byte)40, (byte)235);

        for (int y = 0; y < height; y++)
        {
            int srcRow = y * srcStride;
            int dstRow = y * dstStride;
            for (int x = 0; x < width; x++)
            {
                int si = srcRow + (x * 4);
                int di = dstRow + (x * 4);
                byte b = src[si];
                byte g = src[si + 1];
                byte r = src[si + 2];
                byte a = src[si + 3];

                byte v;
                switch (mode)
                {
                    case OcrPreprocessMode.HighContrast:
                    {
                        int luma = ComputeLuma(b, g, r);
                        double stretched = ((luma - meanLuma) * 1.65) + meanLuma;
                        v = (byte)Math.Clamp((int)Math.Round(stretched), 0, 255);
                        break;
                    }
                    case OcrPreprocessMode.AutoInvert:
                    {
                        int luma = ComputeLuma(b, g, r);
                        v = shouldInvert ? (byte)(255 - luma) : (byte)luma;
                        break;
                    }
                    case OcrPreprocessMode.Binarize:
                    {
                        int luma = ComputeLuma(b, g, r);
                        v = luma >= threshold ? (byte)255 : (byte)0;
                        break;
                    }
                    default:
                        v = (byte)ComputeLuma(b, g, r);
                        break;
                }

                // Preserve premultiplied alpha invariant (RGB <= A) for WinRT SoftwareBitmap.
                byte clampedV = Math.Min(v, a);
                dst[di] = clampedV;
                dst[di + 1] = clampedV;
                dst[di + 2] = clampedV;
                dst[di + 3] = a;
            }
        }

        return new RoiFrameBitmap(output, width, height, dstStride);
    }

    private static int ComputeLuma(byte b, byte g, byte r) =>
        (r * 77 + g * 150 + b * 29) >> 8;
}
