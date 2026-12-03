namespace DevMemoir.App.Capture;

internal sealed record PixelAnalysis(string PixelHash, int Width, int Height, int GridWidth, int GridHeight, byte[] Cells);

internal static class PayloadFingerprint
{
    public const int AlgorithmVersion = 1;

    // Fit the source aspect ratio inside a 64 by 36 comparison grid.
    public static (int Width, int Height, byte[] Cells) FromBgra(byte[] pixels, int width, int height)
    {
        if (width <= 0 || height <= 0 || pixels.Length != checked(width * height * 4))
            throw new ArgumentException("Invalid BGRA dimensions.");
        var scale = Math.Min(1.0, Math.Min(64.0 / width, 36.0 / height));
        var gridWidth = Math.Max(1, (int)Math.Round(width * scale));
        var gridHeight = Math.Max(1, (int)Math.Round(height * scale));
        var sums = new long[gridWidth * gridHeight];
        var counts = new int[sums.Length];
        for (var y = 0; y < height; y++)
        {
            var cellY = (int)((long)y * gridHeight / height);
            for (var x = 0; x < width; x++)
            {
                var offset = (y * width + x) * 4;
                var cell = cellY * gridWidth + (int)((long)x * gridWidth / width);
                // Integer Rec. 709 luminance; alpha is ignored like the pixel identity.
                sums[cell] += (19 * pixels[offset] + 183 * pixels[offset + 1] + 54 * pixels[offset + 2] + 128) >> 8;
                counts[cell]++;
            }
        }
        var cells = new byte[sums.Length];
        for (var i = 0; i < cells.Length; i++)
            cells[i] = (byte)(counts[i] == 0 ? 0 : (sums[i] + counts[i] / 2) / counts[i]);
        return (gridWidth, gridHeight, cells);
    }
}
