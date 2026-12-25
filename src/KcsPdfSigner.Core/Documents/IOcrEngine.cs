using SkiaSharp;

namespace KcsPdfSigner.Core.Documents;

/// <summary>
/// The OCR engine behind <see cref="PdfOcrOps"/>. Page selection, orientation decisions and the text layer
/// are shared; only reading a picture is per platform: Windows uses the Tesseract wrapper, the Android app
/// sets <see cref="PdfOcrOps.Engine"/> to its own engine.
/// </summary>
public interface IOcrEngine
{
    /// <summary>"" when the engine can run, otherwise a sentence for the user.</summary>
    string Check();

    /// <summary>
    /// Loads the engine from the files in <paramref name="tessdata"/> (which also holds pdf.ttf when reading).
    /// <paramref name="languages"/> (e.g. "hin+eng") is null for orientation detection only;
    /// <paramref name="orientation"/> asks for osd as well.
    /// </summary>
    IOcrSession Open(string tessdata, string? languages, bool orientation);
}

/// <summary>A loaded engine.</summary>
public interface IOcrSession : IDisposable
{
    /// <summary>One rendered page (on white) at <paramref name="dpi"/>. The bitmap may be disposed afterwards.</summary>
    IOcrPicture Load(SKBitmap bitmap, int dpi);
}

/// <summary>A page picture ready to be read.</summary>
public interface IOcrPicture : IDisposable
{
    /// <summary>Tesseract's orientation in degrees and its confidence. Throws when there is nothing to go on.</summary>
    (int Degrees, float Confidence) DetectOrientation();

    /// <summary>
    /// Reads the picture turned <paramref name="turnClockwise"/> degrees and writes Tesseract's one-page
    /// text-only PDF to <paramref name="layerBase"/>.pdf. Confidence is the mean word confidence, 0 to 1.
    /// </summary>
    (int Words, float Confidence) Read(int turnClockwise, string layerBase);
}
