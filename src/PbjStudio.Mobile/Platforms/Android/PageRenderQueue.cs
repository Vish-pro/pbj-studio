using System.Diagnostics;
using Android.Graphics;
using KcsPdfSigner.Core;
using SkiaSharp;

namespace PbjStudio.Mobile;

/// <summary>
/// One background worker that renders pages into Android bitmaps. The view asks for a priority list
/// (visible pages first, then the neighbours); a generation counter drops results from an older
/// document version, and the cache is capped by bytes. Old-generation bitmaps stay on screen until
/// the new render replaces them, so a reload does not flash white.
/// </summary>
internal sealed class PageRenderQueue : IDisposable
{
    internal sealed class Entry
    {
        public Bitmap Bitmap = null!;
        public long Bytes;
        public long Stamp;
        public int Gen;
        public int Dpi;
        public long Ms;
    }

    private readonly Dictionary<int, Entry> _cache = new();
    private readonly Dictionary<int, long> _lastMs = new();
    private readonly object _wake = new();
    private readonly Thread _worker;
    private readonly Action _onRendered;
    private readonly long _maxBytes;
    private byte[] _pdf;
    private string? _password;
    private int _gen = 1;
    private int[] _wanted = [];
    private Func<int, int> _dpiFor = _ => 96;
    private long _stamp;
    private long _total;
    private volatile bool _stop;

    /// <summary>Held by the view while drawing, so the worker never recycles a bitmap in use.</summary>
    public object Sync { get; } = new();

    public PageRenderQueue(byte[] pdf, string? password, Action onRendered, long maxBytes = 150L * 1024 * 1024)
    {
        _pdf = pdf; _password = password; _onRendered = onRendered; _maxBytes = maxBytes;
        _worker = new Thread(Loop) { IsBackground = true, Name = "PdfRender" };
        _worker.Start();
    }

    public int Generation => _gen;

    /// <summary>Caller must hold <see cref="Sync"/>.</summary>
    public Entry? Peek(int page)
    {
        if (!_cache.TryGetValue(page, out var e)) return null;
        e.Stamp = ++_stamp;
        return e;
    }

    public IReadOnlyDictionary<int, long> LastRenderMs { get { lock (Sync) return new Dictionary<int, long>(_lastMs); } }
    public long CachedBytes { get { lock (Sync) return _total; } }

    /// <summary>Replaces the document bytes; cached bitmaps become stale and are re-rendered when wanted.</summary>
    public void Reset(byte[] pdf)
    {
        lock (_wake) { _pdf = pdf; _gen++; Monitor.PulseAll(_wake); }
    }

    /// <summary>Pages to render, in priority order, and the dpi each should use.</summary>
    public void Want(int[] pagesInPriority, Func<int, int> dpiFor)
    {
        lock (_wake) { _wanted = pagesInPriority; _dpiFor = dpiFor; Monitor.PulseAll(_wake); }
    }

    private void Loop()
    {
        while (!_stop)
        {
            int page = 0, dpi = 0, gen = 0; byte[] pdf;
            lock (_wake)
            {
                while (!_stop)
                {
                    pdf = _pdf; gen = _gen;
                    page = PickNext(out dpi);
                    if (page != 0) break;
                    Monitor.Wait(_wake);
                }
                if (_stop) return;
                pdf = _pdf; gen = _gen;
            }

            Bitmap? bmp = null; long ms = 0;
            try
            {
                var sw = Stopwatch.StartNew();
                using var sk = PdfPageRasterizer.RenderBitmap(pdf, page, dpi, _password);
                bmp = ToAndroid(sk);
                ms = sw.ElapsedMilliseconds;
            }
            catch (Exception ex)
            {
                Android.Util.Log.Warn("PBJVIEW", $"render p{page} failed: {ex.Message}");
            }

            if (bmp is null)
            {
                // Avoid a hot loop on a page that cannot render: mark as done at this generation.
                lock (Sync) { Store(page, null, gen, dpi, 0); }
                continue;
            }

            bool keep;
            lock (_wake) keep = gen == _gen;
            if (!keep) { bmp.Recycle(); continue; }

            lock (Sync) { Store(page, bmp, gen, dpi, ms); }
            _onRendered();
        }
    }

    private int PickNext(out int dpi)
    {
        dpi = 0;
        foreach (var p in _wanted)
        {
            var want = _dpiFor(p);
            lock (Sync)
            {
                if (_cache.TryGetValue(p, out var e) && e.Gen == _gen && e.Dpi == want) continue;
            }
            dpi = want;
            return p;
        }
        return 0;
    }

    private void Store(int page, Bitmap? bmp, int gen, int dpi, long ms)
    {
        if (_cache.Remove(page, out var old)) { _total -= old.Bytes; old.Bitmap.Recycle(); }
        if (bmp is null)
        {
            // Failed render: keep an empty marker is not possible without a bitmap; use a 1px bitmap.
            bmp = Bitmap.CreateBitmap(1, 1, Bitmap.Config.Argb8888!)!;
        }
        var bytes = bmp.ByteCount;
        _cache[page] = new Entry { Bitmap = bmp, Bytes = bytes, Stamp = ++_stamp, Gen = gen, Dpi = dpi, Ms = ms };
        _total += bytes;
        _lastMs[page] = ms;
        Evict(page);
    }

    private void Evict(int keepPage)
    {
        if (_total <= _maxBytes) return;
        var protect = new HashSet<int>(_wanted) { keepPage };
        foreach (var kv in _cache.OrderBy(k => k.Value.Gen == _gen ? 1 : 0).ThenBy(k => k.Value.Stamp).ToList())
        {
            if (_total <= _maxBytes) break;
            if (protect.Contains(kv.Key)) continue;
            _total -= kv.Value.Bytes;
            kv.Value.Bitmap.Recycle();
            _cache.Remove(kv.Key);
        }
    }

    private static Bitmap ToAndroid(SKBitmap sk)
    {
        var src = sk;
        SKBitmap? converted = null;
        if (sk.ColorType != SKColorType.Rgba8888)
        {
            converted = sk.Copy(SKColorType.Rgba8888);
            src = converted;
        }
        try
        {
            var bmp = Bitmap.CreateBitmap(src.Width, src.Height, Bitmap.Config.Argb8888!)!;
            var bytes = new byte[src.ByteCount];
            System.Runtime.InteropServices.Marshal.Copy(src.GetPixels(), bytes, 0, bytes.Length);
            bmp.CopyPixelsFromBuffer(Java.Nio.ByteBuffer.Wrap(bytes));
            return bmp;
        }
        finally { converted?.Dispose(); }
    }

    public void Dispose()
    {
        _stop = true;
        lock (_wake) Monitor.PulseAll(_wake);
        _worker.Join(3000);
        lock (Sync)
        {
            foreach (var e in _cache.Values) e.Bitmap.Recycle();
            _cache.Clear(); _total = 0;
        }
    }
}
