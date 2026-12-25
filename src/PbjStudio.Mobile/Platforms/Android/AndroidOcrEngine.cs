using System.Runtime.InteropServices;
using KcsPdfSigner.Core.Documents;
using SkiaSharp;

namespace PbjStudio.Mobile;

/// <summary>
/// OCR on the phone: Tesseract's C interface in libtesseract.so (from the Tesseract4Android package in libs\).
/// The package's Java classes are not used: they offer neither the text-only PDF nor orientation detection.
/// </summary>
public sealed class AndroidOcrEngine : IOcrEngine
{
    private const string Lib = "tesseract";
    private const int OemTesseractOnly = 0, OemLstmOnly = 1, PsmOsdOnly = 0, PsmAuto = 3;

    private static readonly object LoadLock = new();
    private static bool _loaded;

    public string Check()
    {
        try
        {
            lock (LoadLock)
            {
                if (_loaded) return "";
#if ANDROID
                foreach (var name in new[] { "jpeg", "pngx", "leptonica", "tesseract" }) Java.Lang.JavaSystem.LoadLibrary(name);
#endif
                _loaded = true;
                return "";
            }
        }
        catch (Exception ex) // Java.Lang.UnsatisfiedLinkError: a phone without the matching engine files
        {
            return "The text reading engine could not start on this phone. (" + ex.Message + ")";
        }
    }

    public IOcrSession Open(string tessdata, string? languages, bool orientation) => new Session(tessdata, languages, orientation);

    private sealed class Session : IOcrSession
    {
        private readonly string _tessdata;
        private IntPtr _reader, _osd;

        public Session(string tessdata, string? languages, bool orientation)
        {
            _tessdata = tessdata;
            try
            {
                if (languages is not null) _reader = Start(tessdata, languages, OemLstmOnly, PsmAuto);
                if (orientation) _osd = Start(tessdata, OcrLanguages.OsdCode, OemTesseractOnly, PsmOsdOnly);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        private static IntPtr Start(string tessdata, string languages, int engineMode, int pageMode)
        {
            var handle = TessBaseAPICreate();
            if (TessBaseAPIInit2(handle, tessdata, languages, engineMode) != 0)
            {
                TessBaseAPIDelete(handle);
                throw new InvalidOperationException("The text reading engine could not load the language files (" + languages + ").");
            }

            TessBaseAPISetPageSegMode(handle, pageMode);
            return handle;
        }

        public IOcrPicture Load(SKBitmap bitmap, int dpi) => new Picture(this, ToGrey(bitmap), bitmap.Width, bitmap.Height, dpi);

        public void Dispose()
        {
            if (_reader != IntPtr.Zero) TessBaseAPIDelete(_reader);
            if (_osd != IntPtr.Zero) TessBaseAPIDelete(_osd);
            _reader = _osd = IntPtr.Zero;
        }

        private sealed class Picture(Session session, byte[] grey, int width, int height, int dpi) : IOcrPicture
        {
            public (int Degrees, float Confidence) DetectOrientation()
            {
                TessBaseAPISetImage(session._osd, grey, width, height, 1, width);
                TessBaseAPISetSourceResolution(session._osd, dpi);
                if (TessBaseAPIDetectOrientationScript(session._osd, out var degrees, out var confidence, out _, out _) == 0)
                    throw new InvalidOperationException("Too little text to tell the orientation.");
                return (degrees, confidence);
            }

            public (int Words, float Confidence) Read(int turnClockwise, string layerBase)
            {
                var (pixels, w, h) = Turn(grey, width, height, turnClockwise);
                var api = session._reader;
                var renderer = TessPDFRendererCreate(layerBase, session._tessdata, 1); // 1 = text only, no picture
                if (renderer == IntPtr.Zero) throw Failed();
                try
                {
                    if (TessResultRendererBeginDocument(renderer, "OCR") == 0) throw Failed();
                    TessBaseAPISetImage(api, pixels, w, h, 1, w);
                    TessBaseAPISetSourceResolution(api, dpi); // after SetImage; the layer's page size depends on it
                    if (TessBaseAPIRecognize(api, IntPtr.Zero) != 0) throw Failed();

                    var utf8 = TessBaseAPIGetUTF8Text(api);
                    var text = Marshal.PtrToStringUTF8(utf8) ?? "";
                    if (utf8 != IntPtr.Zero) TessDeleteText(utf8);
                    var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
                    var confidence = TessBaseAPIMeanTextConf(api) / 100f;

                    if (TessResultRendererAddImage(renderer, api) == 0 || TessResultRendererEndDocument(renderer) == 0) throw Failed();
                    return (words, confidence);
                }
                finally
                {
                    TessDeleteResultRenderer(renderer); // closes the file
                }
            }

            private static InvalidOperationException Failed() => new("The text reading engine failed on this page.");

            public void Dispose() { }
        }
    }

    /// <summary>One byte per pixel, rows in order, transparent parts white.</summary>
    private static byte[] ToGrey(SKBitmap bitmap)
    {
        using var converted = bitmap.ColorType is SKColorType.Bgra8888 or SKColorType.Rgba8888 ? null : bitmap.Copy(SKColorType.Bgra8888);
        var source = converted ?? bitmap;
        int width = source.Width, height = source.Height, stride = source.RowBytes;
        var pixels = source.GetPixelSpan();
        var bgra = source.ColorType == SKColorType.Bgra8888;
        var premultiplied = source.AlphaType == SKAlphaType.Premul;
        var grey = new byte[width * height];
        for (var y = 0; y < height; y++)
        {
            var row = pixels.Slice(y * stride, width * 4);
            for (var x = 0; x < width; x++)
            {
                var p = x * 4;
                int r = bgra ? row[p + 2] : row[p], g = row[p + 1], b = bgra ? row[p] : row[p + 2], a = row[p + 3];
                var luminance = (r * 299 + g * 587 + b * 114) / 1000;
                var value = premultiplied ? luminance + (255 - a) : (luminance * a / 255) + (255 - a);
                grey[y * width + x] = (byte)Math.Clamp(value, 0, 255);
            }
        }

        return grey;
    }

    private static (byte[] Pixels, int Width, int Height) Turn(byte[] source, int width, int height, int clockwise)
    {
        if (clockwise is not (90 or 180 or 270)) return (source, width, height);
        var turned = new byte[source.Length];
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var to = clockwise switch
            {
                90 => x * height + (height - 1 - y),
                270 => (width - 1 - x) * height + y,
                _ => (height - 1 - y) * width + (width - 1 - x),
            };
            turned[to] = source[y * width + x];
        }

        return clockwise == 180 ? (turned, width, height) : (turned, height, width);
    }

    // ---- Tesseract's C interface (capi.h); its BOOL is an int ----

    [DllImport(Lib)] private static extern IntPtr TessBaseAPICreate();
    [DllImport(Lib)] private static extern void TessBaseAPIDelete(IntPtr api);
    [DllImport(Lib)] private static extern int TessBaseAPIInit2(IntPtr api, [MarshalAs(UnmanagedType.LPUTF8Str)] string datapath, [MarshalAs(UnmanagedType.LPUTF8Str)] string language, int engineMode);
    [DllImport(Lib)] private static extern void TessBaseAPISetPageSegMode(IntPtr api, int mode);
    [DllImport(Lib)] private static extern void TessBaseAPISetImage(IntPtr api, byte[] pixels, int width, int height, int bytesPerPixel, int bytesPerLine);
    [DllImport(Lib)] private static extern void TessBaseAPISetSourceResolution(IntPtr api, int ppi);
    [DllImport(Lib)] private static extern int TessBaseAPIRecognize(IntPtr api, IntPtr monitor);
    [DllImport(Lib)] private static extern IntPtr TessBaseAPIGetUTF8Text(IntPtr api);
    [DllImport(Lib)] private static extern void TessDeleteText(IntPtr text);
    [DllImport(Lib)] private static extern int TessBaseAPIMeanTextConf(IntPtr api);
    [DllImport(Lib)] private static extern int TessBaseAPIDetectOrientationScript(IntPtr api, out int degrees, out float confidence, out IntPtr script, out float scriptConfidence);
    [DllImport(Lib)] private static extern IntPtr TessPDFRendererCreate([MarshalAs(UnmanagedType.LPUTF8Str)] string outputBase, [MarshalAs(UnmanagedType.LPUTF8Str)] string dataDir, int textOnly);
    [DllImport(Lib)] private static extern int TessResultRendererBeginDocument(IntPtr renderer, [MarshalAs(UnmanagedType.LPUTF8Str)] string title);
    [DllImport(Lib)] private static extern int TessResultRendererAddImage(IntPtr renderer, IntPtr api);
    [DllImport(Lib)] private static extern int TessResultRendererEndDocument(IntPtr renderer);
    [DllImport(Lib)] private static extern void TessDeleteResultRenderer(IntPtr renderer);
}
