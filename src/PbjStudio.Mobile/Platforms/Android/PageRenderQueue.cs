using System.Diagnostics;
using Android.Graphics;
using KcsPdfSigner.Core;
using SkiaSharp;

namespace PbjStudio.Mobile;

/// <summary>A sharp picture of part of a page, for when it is zoomed in. Part is in points on the page as displayed.</summary>
internal readonly record struct PatchRequest(int Page, System.Drawing.RectangleF Part, int Dpi);

/// <summary>
/// One background worker that draws pages into Android bitmaps: visible pages first, then sharp patches
/// for the zoomed-in part, then the neighbours. A generation number drops results from an older version
/// of the document. Old pictures stay on screen until the new ones are ready, so an edit never flashes.
/// </summary>
internal sealed class PageRenderQueue : IDisposable
{
    internal sealed class Entry
    {
        public required Bitmap Bitmap;
        public long Stamp;
        public int Gen, Dpi;
        public System.Drawing.RectangleF Part;
        public bool Failed;
    }

    private readonly Dictionary<int, Entry> _cache = new();
    private readonly Dictionary<int, Entry> _patches = new();
    private readonly Dictionary<int, long> _lastMs = new();
    private readonly object _wake = new();
    private readonly Action _onRendered;
    private readonly long _maxBytes;
    private byte[] _pdf;
    private string? _password;
    private volatile int _gen = 1;
    private (int Page, int Dpi)[] _wanted = [];
    private int _visible;
    private PatchRequest[] _wantedPatches = [];
    private long _stamp, _total;
    private volatile bool _stop;

    /// <summary>Held by the view while drawing, so the worker never replaces a bitmap in use.</summary>
    public object Sync { get; } = new();
    public int Generation => _gen;

    public PageRenderQueue(byte[] pdf, string? password, Action onRendered, long maxBytes = 140L * 1024 * 1024)
    {
        _pdf = pdf; _password = password; _onRendered = onRendered; _maxBytes = maxBytes;
        new Thread(Loop) { IsBackground = true, Name = "PdfRender" }.Start();
    }

    /// <summary>Caller must hold <see cref="Sync"/>.</summary>
    public Entry? Peek(int page)
    {
        if (!_cache.TryGetValue(page, out var e)) return null;
        e.Stamp = ++_stamp;
        return e;
    }

    /// <summary>Caller must hold <see cref="Sync"/>.</summary>
    public Entry? PeekPatch(int page) => _patches.GetValueOrDefault(page);

    public string Stats()
    {
        lock (Sync) return $"cache={_total / 1048576}MB patches={_patches.Count} render: " +
            string.Join(" ", _lastMs.OrderBy(k => k.Key).Select(k => k.Key > 0 ? $"p{k.Key}={k.Value}ms" : $"patch{-k.Key}={k.Value}ms"));
    }

    /// <summary>A new version of the document.</summary>
    public void Reset(byte[] pdf, string? password)
    {
        lock (_wake) { _pdf = pdf; _password = password; _gen++; Monitor.PulseAll(_wake); }
    }

    /// <summary>Pages to draw in priority order; the first <paramref name="visible"/> are on screen now.</summary>
    public void Want((int Page, int Dpi)[] pages, int visible)
    {
        lock (_wake) { _wanted = pages; _visible = visible; Monitor.PulseAll(_wake); }
    }

    public void WantPatches(PatchRequest[] patches)
    {
        lock (_wake)
        {
            _wantedPatches = patches;
            lock (Sync)
                foreach (var gone in _patches.Keys.Where(k => patches.All(p => p.Page != k)).ToList())
                {
                    _patches[gone].Bitmap.Recycle();
                    _patches.Remove(gone);
                }
            Monitor.PulseAll(_wake);
        }
    }

    private void Loop()
    {
        while (true)
        {
            PatchRequest job; bool isPatch; byte[] pdf; string? password; int gen;
            lock (_wake)
            {
                while (!_stop && !PickNext(out job, out isPatch)) Monitor.Wait(_wake);
                if (_stop) return;
                PickNext(out job, out isPatch);
                pdf = _pdf; password = _password; gen = _gen;
            }

            Bitmap? bmp = null;
            var sw = Stopwatch.StartNew();
            try
            {
                using var sk = PdfPageRasterizer.RenderBitmap(pdf, job.Page, job.Dpi, password, isPatch ? job.Part : null);
                bmp = ToAndroid(sk);
            }
            catch (Exception ex) { Android.Util.Log.Warn("PBJVIEW", $"render p{job.Page} failed: {ex.Message}"); }

            if (_stop || gen != _gen) { bmp?.Recycle(); if (_stop) return; continue; }
            lock (Sync)
            {
                Store(isPatch ? _patches : _cache, job, bmp, gen);
                _lastMs[isPatch ? -job.Page : job.Page] = sw.ElapsedMilliseconds;
                if (!isPatch) Evict(job.Page);
            }
            _onRendered();
        }
    }

    private bool PickNext(out PatchRequest job, out bool isPatch)
    {
        lock (Sync)
        {
            isPatch = false;
            for (var i = 0; i < _wanted.Length; i++)
            {
                if (i == _visible)
                    foreach (var p in _wantedPatches)
                        if (!(_patches.TryGetValue(p.Page, out var e) && e.Gen == _gen && e.Dpi == p.Dpi && e.Part == p.Part))
                        { job = p; isPatch = true; return true; }
                var w = _wanted[i];
                if (_cache.TryGetValue(w.Page, out var c) && c.Gen == _gen && c.Dpi == w.Dpi) continue;
                job = new PatchRequest(w.Page, default, w.Dpi);
                return true;
            }
            if (_visible >= _wanted.Length)
                foreach (var p in _wantedPatches)
                    if (!(_patches.TryGetValue(p.Page, out var e) && e.Gen == _gen && e.Dpi == p.Dpi && e.Part == p.Part))
                    { job = p; isPatch = true; return true; }
        }
        job = default;
        return false;
    }

    private void Store(Dictionary<int, Entry> into, PatchRequest job, Bitmap? bmp, int gen)
    {
        var count = ReferenceEquals(into, _cache);
        if (into.Remove(job.Page, out var old))
        {
            if (count) _total -= old.Bitmap.ByteCount;
            old.Bitmap.Recycle();
        }
        var failed = bmp is null; // remember the failure, so the page is not tried again and again
        bmp ??= Bitmap.CreateBitmap(1, 1, Bitmap.Config.Argb8888!)!;
        into[job.Page] = new Entry { Bitmap = bmp, Stamp = ++_stamp, Gen = gen, Dpi = job.Dpi, Part = job.Part, Failed = failed };
        if (count) _total += bmp.ByteCount;
    }

    private void Evict(int keepPage)
    {
        if (_total <= _maxBytes) return;
        var wanted = _wanted;
        foreach (var (page, e) in _cache.OrderBy(k => k.Value.Stamp).ToList())
        {
            if (_total <= _maxBytes) break;
            if (page == keepPage || wanted.Any(w => w.Page == page)) continue;
            _total -= e.Bitmap.ByteCount;
            e.Bitmap.Recycle();
            _cache.Remove(page);
        }
    }

    private static unsafe Bitmap ToAndroid(SKBitmap sk)
    {
        SKBitmap? converted = sk.ColorType == SKColorType.Rgba8888 ? null : sk.Copy(SKColorType.Rgba8888);
        var src = converted ?? sk;
        try
        {
            var bmp = Bitmap.CreateBitmap(src.Width, src.Height, Bitmap.Config.Argb8888!)!;
            using var buffer = Java.Nio.ByteBuffer.AllocateDirect(src.ByteCount)!;
            Buffer.MemoryCopy((void*)src.GetPixels(), (void*)buffer.GetDirectBufferAddress(), src.ByteCount, src.ByteCount);
            bmp.CopyPixelsFromBuffer(buffer);
            return bmp;
        }
        finally { converted?.Dispose(); }
    }

    public void Dispose()
    {
        _stop = true;
        lock (_wake) Monitor.PulseAll(_wake);
        lock (Sync)
        {
            foreach (var e in _cache.Values.Concat(_patches.Values)) e.Bitmap.Recycle();
            _cache.Clear(); _patches.Clear(); _total = 0;
        }
    }
}
