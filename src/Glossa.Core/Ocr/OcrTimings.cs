namespace Glossa.Core.Ocr;

/// <summary>
/// Where the time of one recognition went, as the library reports it (<c>OcrResult.DbNetTime</c>, <c>TextBlock.CrnnTime</c>)
/// plus the stages around it. Carried on the page for measuring; nothing in the app reads it. Times in milliseconds.
/// </summary>
/// <param name="DetectorWidth">The detector's input width of the first pass (an estimate by the library's rule, see <see cref="DetectorInput"/>).</param>
/// <param name="DetectorHeight">The same, height.</param>
/// <param name="DetectorMs">The library's DbNetTime: the detector run and its box search.</param>
/// <param name="ReaderThreadMs">The sum of the library's CrnnTime over the blocks: thread time. With one line read at a time it is the reader's wall time; with RecParallelism above 1 it exceeds it (see <see cref="ReaderWallMs"/>).</param>
/// <param name="Lines">Blocks the detector found.</param>
/// <param name="ReaderInputWidth">The sum of the reader input widths (the box scaled to the reader's height of 48; an estimate).</param>
/// <param name="PrepMs">Before the library: the frame copied into a bitmap and the options made.</param>
/// <param name="LibraryMs">The wall time of the library's Detect call (its DetectTime is inside).</param>
/// <param name="AfterMs">After the library: lines and words made, the vertical pass, merging of pieces.</param>
/// <param name="VerticalMs">The vertical pass alone (part of AfterMs); 0 when the page had no look for columns.</param>
public sealed record OcrTimings(
    int DetectorWidth, int DetectorHeight, double DetectorMs, double ReaderThreadMs, int Lines, int ReaderInputWidth,
    double PrepMs, double LibraryMs, double AfterMs, double VerticalMs)
{
    /// <summary>Wall time of the library's call after the detector run (<see cref="LibraryMs"/> - <see cref="DetectorMs"/>): the reader stage with the cropping of its lines and the mapping of boxes. Right with any RecParallelism.</summary>
    public double ReaderWallMs => Math.Max(0, LibraryMs - DetectorMs);

    /// <summary>Time inside the library that is neither the detector run nor the reader: preparing the picture, cropping the lines, mapping boxes. Meaningful with RecParallelism 1 only (the reader sum is thread time); 0 when clamped.</summary>
    public double LibraryOtherMs => Math.Max(0, LibraryMs - DetectorMs - ReaderThreadMs);

    /// <summary>Two recognitions of one lookup (the second look in the tall window): times and counts add up, the size is the first's.</summary>
    public static OcrTimings operator +(OcrTimings a, OcrTimings b) => a with
    {
        DetectorMs = a.DetectorMs + b.DetectorMs, ReaderThreadMs = a.ReaderThreadMs + b.ReaderThreadMs, Lines = a.Lines + b.Lines,
        ReaderInputWidth = a.ReaderInputWidth + b.ReaderInputWidth, PrepMs = a.PrepMs + b.PrepMs,
        LibraryMs = a.LibraryMs + b.LibraryMs, AfterMs = a.AfterMs + b.AfterMs, VerticalMs = a.VerticalMs + b.VerticalMs,
    };

    /// <summary>
    /// The detector's input for an image: the short side grown to <paramref name="limitSideLen"/> (a longer one stays as it
    /// is), both sides rounded to a multiple of 32. The library keeps the real size to itself; this is its documented rule
    /// (1800x480 at 736 gives 2752x736).
    /// </summary>
    public static (int Width, int Height) DetectorInput(int width, int height, int limitSideLen)
    {
        var scale = Math.Min(width, height) < limitSideLen ? limitSideLen / (double)Math.Min(width, height) : 1.0;
        int Round(double side) => Math.Max(32, (int)Math.Round(side * scale / 32.0) * 32);
        return (Round(width), Round(height));
    }

    /// <summary>The reader's input width for a line box of the given size: it is scaled to a height of 48 (a tall box is laid on its side first).</summary>
    public static int ReaderInput(double boxWidth, double boxHeight)
    {
        var (longSide, shortSide) = (Math.Max(boxWidth, boxHeight), Math.Max(Math.Min(boxWidth, boxHeight), 1));
        return (int)Math.Ceiling(48 * longSide / shortSide);
    }
}

/// <summary>Numbers for comparing runs: median, percentile and the letter error rate.</summary>
public static class OcrScoring
{
    /// <summary>The median of the values (the mean of the two middle ones for an even count); 0 for none.</summary>
    public static double Median(IEnumerable<double> values) => Percentile(values, 50);

    /// <summary>The 90th percentile by nearest rank.</summary>
    public static double P90(IEnumerable<double> values) => Percentile(values, 90);

    /// <summary>
    /// The <paramref name="percent"/> percentile: 50 interpolates between the two middle values of an even count; any other
    /// is the nearest rank (the smallest value with at least that share of the values at or under it). 0 for none.
    /// </summary>
    public static double Percentile(IEnumerable<double> values, double percent)
    {
        var sorted = values.Order().ToArray();
        if (sorted.Length == 0) return 0;
        if (percent == 50) return sorted.Length % 2 == 1 ? sorted[sorted.Length / 2] : (sorted[sorted.Length / 2 - 1] + sorted[sorted.Length / 2]) / 2;
        var rank = (int)Math.Ceiling(percent / 100.0 * sorted.Length);
        return sorted[Math.Clamp(rank, 1, sorted.Length) - 1];
    }

    /// <summary>Letters and digits only, upper case: spacing and punctuation mistakes do not count.</summary>
    public static string Letters(string s) => new(s.Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());

    /// <summary>Character error rate over letters and digits: edits from <paramref name="want"/> to <paramref name="got"/> over the length of <paramref name="want"/>.</summary>
    public static double Cer(string got, string want)
    {
        var a = Letters(got);
        var b = Letters(want);
        var d = new int[a.Length + 1, b.Length + 1];
        for (var i = 0; i <= a.Length; i++) d[i, 0] = i;
        for (var j = 0; j <= b.Length; j++) d[0, j] = j;
        for (var i = 1; i <= a.Length; i++)
            for (var j = 1; j <= b.Length; j++)
                d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
        return d[a.Length, b.Length] / (double)Math.Max(b.Length, 1);
    }

    /// <summary>Edits from <paramref name="want"/> to the closest stretch of <paramref name="text"/> (free start and end).</summary>
    public static int SubstringDistance(string want, string text)
    {
        var prev = new int[text.Length + 1];
        var cur = new int[text.Length + 1];
        for (var i = 1; i <= want.Length; i++)
        {
            cur[0] = i;
            for (var j = 1; j <= text.Length; j++)
                cur[j] = Math.Min(Math.Min(prev[j] + 1, cur[j - 1] + 1), prev[j - 1] + (want[i - 1] == text[j - 1] ? 0 : 1));
            (prev, cur) = (cur, prev);
        }
        return prev.Min();
    }
}
