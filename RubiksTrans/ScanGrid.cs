namespace RubiksTrans;

internal static class ScanGrid
{
    // Sample before drawing the guide so its lines never affect the detected colors.
    public static char[] ReadAndDraw(Bitmap frame, int dimension, out bool aligned, bool inputMirrored, out int confidentMask)
    {
        int cell = Math.Min(frame.Width, frame.Height) * 3 / (4 * dimension);
        if (cell < 4) throw new InvalidOperationException("The camera resolution is too small.");
        int side = cell * dimension;
        int left = (frame.Width - side) / 2, top = (frame.Height - side) / 2;
        if (inputMirrored) left = frame.Width - left - side;
        var colors = new char[dimension * dimension];
        var centers = new Color[colors.Length];
        var confident = new bool[colors.Length];
        var adjacentBorder = new bool[colors.Length];
        confidentMask = 0;
        var samples = new Color[25];
        Span<int> channels = stackalloc int[25];
        for (int i = 0; i < colors.Length; i++)
        {
            int x = left + (i % dimension) * cell + cell / 2;
            int y = top + (i / dimension) * cell + cell / 2;
            int count = 0;
            for (int dy = -2; dy <= 2; dy++)
            for (int dx = -2; dx <= 2; dx++)
            {
                var pixel = frame.GetPixel(x + dx * cell / 9, y + dy * cell / 9);
                samples[count++] = pixel;
            }
            var sample = Color.FromArgb(MedianChannel(samples, channels, 16),
                MedianChannel(samples, channels, 8), MedianChannel(samples, channels, 0));
            centers[i] = sample;
            colors[i] = Classify(sample);
            int consistent = 0;
            foreach (var pixel in samples)
                if (Distance(pixel, sample) <= 60 && Classify(pixel) == colors[i]) consistent++;
            confident[i] = consistent >= 21 && Confident(sample);
            if (confident[i])
            {
                int column = i % dimension;
                int physicalIndex = inputMirrored ? i - column + dimension - 1 - column : i;
                confidentMask |= 1 << physicalIndex;
            }
        }
        // Look for a seam or a color transition at internal borders in both directions.
        // A stationary, evenly lit wall can otherwise look like a solved face.
        int vertical = 0, horizontal = 0;
        for (int row = 0; row < dimension; row++)
        for (int col = 0; col < dimension; col++)
        {
            int i = row * dimension + col;
            int x = left + col * cell, y = top + row * cell;
            if (col > 0 && HasBorder(x, y + cell / 2, 1, 0, centers[i - 1], centers[i]))
            {
                adjacentBorder[i - 1] = adjacentBorder[i] = true;
                vertical++;
            }
            if (row > 0 && HasBorder(x + cell / 2, y, 0, 1, centers[i - dimension], centers[i]))
            {
                adjacentBorder[i - dimension] = adjacentBorder[i] = true;
                horizontal++;
            }
        }
        int required = (dimension * (dimension - 1) + 1) / 2;
        aligned = vertical >= required && horizontal >= required;

        bool HasBorder(int x, int y, int dx, int dy, Color before, Color after)
        {
            int radius = Math.Max(1, cell / 7);
            var first = frame.GetPixel(x - dx * radius, y - dy * radius);
            var last = frame.GetPixel(x + dx * radius, y + dy * radius);
            if (Distance(first, before) < 45 && Distance(last, after) < 45 && Distance(first, last) > 55) return true;
            for (int offset = -radius; offset <= radius; offset++)
            {
                var edge = frame.GetPixel(x + dx * offset, y + dy * offset);
                if (Distance(edge, before) > 55 && Distance(edge, after) > 55) return true;
            }
            return false;
        }
        using (var graphics = Graphics.FromImage(frame))
        {
            using var outline = new Pen(Color.Black, Math.Max(3, cell / 22));
            using var line = new Pen(Color.White, Math.Max(1, cell / 55));
            foreach (var pen in new[] { outline, line })
            for (int i = 0; i <= dimension; i++)
            {
                graphics.DrawLine(pen, left + i * cell, top, left + i * cell, top + side);
                graphics.DrawLine(pen, left, top + i * cell, left + side, top + i * cell);
            }
            using var detected = new Pen(Color.Lime, Math.Max(2, cell / 26));
            int inset = Math.Max(1, cell / 12);
            for (int i = 0; i < colors.Length; i++)
            {
                if (confident[i] && adjacentBorder[i])
                {
                    graphics.DrawRectangle(detected, left + i % dimension * cell + inset, top + i / dimension * cell + inset,
                        cell - 2 * inset, cell - 2 * inset);
                }
            }
        }
        // Store physical face order. Only the live view and its overlay use mirror coordinates.
        if (inputMirrored)
        {
            for (int row = 0; row < dimension; row++)
                Array.Reverse(colors, row * dimension, dimension);
        }
        else
        {
            frame.RotateFlip(RotateFlipType.RotateNoneFlipX);
        }
        return colors;
    }

    // The frame has already been sampled and mirrored for display.
    internal static void DrawLocked(Bitmap frame, int dimension, int mask, bool inputMirrored)
    {
        int cell = Math.Min(frame.Width, frame.Height) * 3 / (4 * dimension);
        int side = cell * dimension;
        int left = frame.Width - (frame.Width - side) / 2 - side;
        if (!inputMirrored) left--;
        int top = (frame.Height - side) / 2;
        int inset = Math.Max(1, cell / 12);
        using var graphics = Graphics.FromImage(frame);
        using var locked = new Pen(Color.DodgerBlue, Math.Max(3, cell / 22));
        for (int i = 0; i < dimension * dimension; i++)
        {
            if ((mask & (1 << i)) == 0) continue;
            int column = dimension - 1 - i % dimension;
            graphics.DrawRectangle(locked, left + column * cell + inset, top + i / dimension * cell + inset,
                cell - 2 * inset, cell - 2 * inset);
        }
    }

    private static int MedianChannel(ReadOnlySpan<Color> samples, Span<int> channels, int shift)
    {
        for (int i = 0; i < samples.Length; i++) channels[i] = (samples[i].ToArgb() >> shift) & 255;
        channels.Sort();
        return channels[channels.Length / 2];
    }

    private static int Distance(Color a, Color b) =>
        Math.Max(Math.Abs(a.R - b.R), Math.Max(Math.Abs(a.G - b.G), Math.Abs(a.B - b.B)));

    private static char Classify(Color sample)
    {
        int max = Math.Max(sample.R, Math.Max(sample.G, sample.B));
        int min = Math.Min(sample.R, Math.Min(sample.G, sample.B));
        return max - min < 0.25 * max ? 'W' : sample.GetHue() switch
        {
            < 14 or >= 325 => 'R', < 43 => 'O', < 77 => 'Y', < 175 => 'G', _ => 'B'
        };
    }

    private static bool Confident(Color sample)
    {
        int max = Math.Max(sample.R, Math.Max(sample.G, sample.B));
        int min = Math.Min(sample.R, Math.Min(sample.G, sample.B));
        if (Classify(sample) == 'W') return min >= 110 && max - min <= max * 0.20;
        if (max < 70 || max - min < max * 0.32) return false;
        return sample.GetHue() is < 12 or (> 16 and < 41) or (> 45 and < 75)
            or (> 79 and < 173) or (> 177 and < 285) or > 327;
    }
}
