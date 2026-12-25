#if WINDOWS
using System.Runtime.InteropServices;
using SkiaSharp;
using Tesseract;
using Path = System.IO.Path;

namespace KcsPdfSigner.Core.Documents;

/// <summary>The desktop OCR engine: the Tesseract wrapper with its x64 natives next to the program.</summary>
internal sealed class TesseractOcrEngine : IOcrEngine
{
    private static readonly object EngineSetupLock = new();
    private static bool _searchPathSet;

    /// <summary>
    /// "" when the OCR engine can run on this PC, otherwise a sentence for the user (missing engine files,
    /// or the Microsoft Visual C++ runtime that Tesseract needs).
    /// </summary>
    public string Check()
    {
        var folder = NativeFolder();
        if (folder is null)
            return "The OCR engine files (x64\\tesseract50.dll and x64\\leptonica-1.82.0.dll) are missing from the program folder. Reinstall PB&J Studio.";

        foreach (var runtime in new[] { "vcruntime140.dll", "vcruntime140_1.dll", "msvcp140.dll" })
        {
            if (NativeLibrary.TryLoad(runtime, out var handle))
            {
                NativeLibrary.Free(handle);
                continue;
            }

            return "OCR needs the Microsoft Visual C++ 2015-2022 Redistributable (x64), which is not installed on this PC. " +
                   "It is free from Microsoft: search for \"Visual C++ Redistributable latest supported downloads\", " +
                   "install vc_redist.x64.exe, then try again.";
        }

        return "";
    }

    /// <summary>Folder that holds x64\tesseract50.dll: the program folder, or null when the files are missing.</summary>
    private static string? NativeFolder()
    {
        var baseDir = AppContext.BaseDirectory;
        return File.Exists(Path.Combine(baseDir, "x64", "tesseract50.dll")) && File.Exists(Path.Combine(baseDir, "x64", "leptonica-1.82.0.dll"))
            ? baseDir
            : null;
    }

    private static void Prepare()
    {
        lock (EngineSetupLock)
        {
            if (_searchPathSet) return;
            // The wrapper looks for x64\*.dll under this folder. In a single-file build the assembly has no
            // location of its own, so the folder is set explicitly.
            TesseractEnviornment.CustomSearchPath = NativeFolder()!.TrimEnd('\\', '/');
            _searchPathSet = true;
        }
    }

    public IOcrSession Open(string tessdata, string? languages, bool orientation)
    {
        Prepare();
        return new Session(tessdata, languages, orientation);
    }

    private sealed class Session : IOcrSession
    {
        private readonly string _tessdata;
        private readonly TesseractEngine? _engine;
        private readonly TesseractEngine? _osd;

        public Session(string tessdata, string? languages, bool orientation)
        {
            _tessdata = tessdata;
            _engine = languages is null ? null : new TesseractEngine(tessdata, languages, EngineMode.LstmOnly);
            try
            {
                _osd = orientation ? new TesseractEngine(tessdata, OcrLanguages.OsdCode, EngineMode.TesseractOnly) : null;
            }
            catch
            {
                _engine?.Dispose();
                throw;
            }
        }

        public IOcrPicture Load(SKBitmap bitmap, int dpi)
        {
            var pix = ToGreyPix(bitmap);
            pix.XRes = dpi;
            pix.YRes = dpi;
            return new Picture(this, pix, dpi);
        }

        public void Dispose()
        {
            _osd?.Dispose();
            _engine?.Dispose();
        }

        private sealed class Picture(Session session, Pix pix, int dpi) : IOcrPicture
        {
            public (int Degrees, float Confidence) DetectOrientation()
            {
                using var page = session._osd!.Process(pix, PageSegMode.OsdOnly);
                page.DetectBestOrientationAndScript(out int degrees, out float confidence, out _, out _);
                return (degrees, confidence);
            }

            public (int Words, float Confidence) Read(int turnClockwise, string layerBase) =>
                ReadPage(session._engine!, pix, dpi, turnClockwise, session._tessdata, layerBase);

            public void Dispose() => pix.Dispose();
        }
    }

    /// <summary>
    /// Reads one page picture (turned <paramref name="turn"/> degrees clockwise first) and writes Tesseract's
    /// one-page text-only PDF to <paramref name="layerBase"/>.pdf. Returns the word count and Tesseract's
    /// mean word confidence (0 to 1).
    /// </summary>
    private static (int Words, float Confidence) ReadPage(
        TesseractEngine engine, Pix pix, int dpi, int turn, string tessdata, string layerBase)
    {
        using var picture = turn == 0 ? pix.Clone() : Turn(pix, turn);
        picture.XRes = dpi;
        picture.YRes = dpi;

        int words;
        float confidence;
        using (var renderer = ResultRenderer.CreatePdfRenderer(layerBase, tessdata, true))
        {
            using (renderer.BeginDocument("OCR"))
            using (var ocr = engine.Process(picture))
            {
                var text = ocr.GetText() ?? "";
                words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
                confidence = ocr.GetMeanConfidence();
                renderer.AddPage(ocr);
            }
        }

        return (words, confidence);
    }

    /// <summary>A copy of the picture turned clockwise by 90, 180 or 270 degrees.</summary>
    private static Pix Turn(Pix pix, int clockwise)
    {
        switch (clockwise)
        {
            case 90:
                return pix.Rotate90(1);
            case 270:
                return pix.Rotate90(-1);
            case 180:
                using (var half = pix.Rotate90(1)) return half.Rotate90(1);
            default:
                return pix.Clone();
        }
    }

    /// <summary>
    /// Copies a rendered page into a new 8-bit grey Leptonica picture, row by row (no file or
    /// compression step). Leptonica keeps 8-bit pixels in 32-bit words, most significant byte first,
    /// so on this little-endian machine pixel x sits at byte (x XOR 3) of its row.
    /// </summary>
    private static Pix ToGreyPix(SKBitmap bitmap)
    {
        var width = bitmap.Width;
        var height = bitmap.Height;
        var source = bitmap;
        SKBitmap? converted = null;
        if (bitmap.ColorType is not (SKColorType.Bgra8888 or SKColorType.Rgba8888))
        {
            converted = bitmap.Copy(SKColorType.Bgra8888) ?? throw new InvalidOperationException("Could not convert the rendered page.");
            source = converted;
        }

        var pix = Pix.Create(width, height, 8);
        try
        {
            var data = pix.GetData();
            var rowBytes = data.WordsPerLine * 4;
            var line = new byte[rowBytes];
            Array.Fill(line, (byte)255); // padding at the end of each row stays white
            var pixels = source.GetPixelSpan();
            var stride = source.RowBytes;
            var bgra = source.ColorType == SKColorType.Bgra8888;
            var premultiplied = source.AlphaType == SKAlphaType.Premul;

            for (var y = 0; y < height; y++)
            {
                var row = pixels.Slice(y * stride, width * 4);
                for (var x = 0; x < width; x++)
                {
                    var p = x * 4;
                    int r = bgra ? row[p + 2] : row[p], g = row[p + 1], b = bgra ? row[p] : row[p + 2], a = row[p + 3];
                    var luminance = (r * 299 + g * 587 + b * 114) / 1000;
                    // Composite on white (PDFium renders on white already; this only matters for transparency).
                    var value = premultiplied ? luminance + (255 - a) : (luminance * a / 255) + (255 - a);
                    line[x ^ 3] = (byte)Math.Clamp(value, 0, 255);
                }

                Marshal.Copy(line, 0, data.Data + y * rowBytes, rowBytes);
            }

            return pix;
        }
        catch
        {
            pix.Dispose();
            throw;
        }
        finally
        {
            converted?.Dispose();
        }
    }
}
#endif
