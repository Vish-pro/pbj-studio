using Android.Animation;
using Android.Content;
using Android.Graphics;
using Android.OS;
using Android.Util;
using Android.Views;
using Android.Widget;
using KcsPdfSigner.Core;
using KcsPdfSigner.Core.Documents;
using PbjStudio.Mobile.Controls;
using Color = Android.Graphics.Color;
using Paint = Android.Graphics.Paint;
using Path = Android.Graphics.Path;
using PointF = Android.Graphics.PointF;
using RectF = Android.Graphics.RectF;
using View = Android.Views.View;

namespace PbjStudio.Mobile;

/// <summary>
/// All pages in one native view. Content coordinates: the pages laid out at zoom 1, as wide as the view.
/// Screen = content * _scale + (_ox, _oy). Only the visible pages are drawn, from the render queue's pictures.
/// This file: loading, layout and drawing. PdfCanvasView.Touch.cs: fingers and text selection.
/// </summary>
public partial class PdfCanvasView : View
{
    internal static WeakReference<PdfCanvasView>? Current;
    internal PdfCanvas? Owner;

    private const int GridColumns = 3;
    private const float MinScale = 1f, MaxScale = 6f;

    private readonly float _dp;
    private readonly Paint _white = new() { Color = Color.White };
    private readonly Paint _bitmapPaint = new(PaintFlags.FilterBitmap);
    private readonly Paint _hit = new() { Color = Color.Argb(110, 255, 214, 0) };
    private readonly Paint _hitNow = new() { Color = Color.Argb(150, 255, 120, 0) };
    private readonly Paint _select = new() { Color = Color.Argb(80, 33, 118, 255) };
    private readonly Paint _handle = new(PaintFlags.AntiAlias) { Color = Color.Argb(255, 33, 118, 255) };
    private readonly Paint _line = new(PaintFlags.AntiAlias);
    private readonly Paint _fill = new(PaintFlags.AntiAlias);
    private readonly Paint _text = new(PaintFlags.AntiAlias) { Color = Color.White, TextAlign = Paint.Align.Center };
    private readonly ColorMatrixColorFilter _invert = new(new ColorMatrix(
        [-1, 0, 0, 0, 255, 0, -1, 0, 0, 255, 0, 0, -1, 0, 255, 0, 0, 0, 1, 0]));

    private List<PdfPageInfo> _pages = [];
    private RectF[] _slot = [];        // where each page sits, content coordinates
    private int _columns = 1;
    private float _contentHeight, _topInset, _bottomInset;
    private float _scale = 1f, _ox, _oy;
    private PageRenderQueue? _queue;
    private string? _path, _password;
    private int _loadToken, _current;
    private bool _night, _grid;
    private (int Index, float Fraction)? _goAfterLayout;

    private HashSet<int> _selectedPages = [];
    private IReadOnlyList<PdfHit> _hits = [];
    private IReadOnlyList<PdfMark> _marks = [];
    private int _currentHit = -1;

    private sealed class Pending { public required PdfMark Mark; public bool Saved; public int NeedGen = int.MaxValue; }
    private readonly SortedDictionary<int, Pending> _pending = new();

    public PdfCanvasView(Context? context) : base(context)
    {
        _dp = Resources!.DisplayMetrics!.Density;
        SetBackgroundColor(Color.Black);
        ContentDescription = "PDF pages";
        InitTouch(context!);
        Current = new WeakReference<PdfCanvasView>(this);
    }

    // ------------------------------------------------------------------ settings

    public IReadOnlyCollection<int> SelectedPages { set { _selectedPages = [.. value]; Invalidate(); } }
    public IReadOnlyList<PdfHit> SearchHits { set { _hits = value; Invalidate(); } }
    public int CurrentHit { set { _currentHit = value; Invalidate(); } }
    public IReadOnlyList<PdfMark> Marks { set { _marks = value; Invalidate(); } }

    public bool Night
    {
        set
        {
            _night = value;
            _bitmapPaint.SetColorFilter(value ? _invert : null);
            _white.Color = value ? Color.Black : Color.White;
            Invalidate();
        }
    }

    public bool GridMode
    {
        set
        {
            if (_grid == value) return;
            var page = Math.Max(1, _current);
            _grid = value;
            _columns = value ? GridColumns : 1;
            ClearSelection();
            _scroller.ForceFinished(true);
            _scale = 1; _ox = 0;
            Relayout();
            if (_slot.Length > 0) { _oy = _topInset - _slot[Math.Min(page, _slot.Length) - 1].Top; Clamp(); }
            Moved();
        }
    }

    public void SetInsets(double top, double bottom)
    {
        var atTop = _oy >= _topInset - 1 && _scale <= 1.001f;
        _topInset = (float)top; _bottomInset = (float)bottom;
        if (atTop) _oy = _topInset;
        Clamp(); Moved();
    }

    // ------------------------------------------------------------------ loading

    public void Load(string path, string? password) { _path = path; _password = password; StartLoad(reset: true); }
    public void Reload(string? password) { _password = password; if (_path is not null) StartLoad(reset: false); }

    private void StartLoad(bool reset)
    {
        var token = ++_loadToken;
        var (path, pwd) = (_path!, _password);
        var saved = _pending.Values.Where(p => p.Saved && p.NeedGen == int.MaxValue).ToList();
        Task.Run(() =>
        {
            try
            {
                var bytes = File.ReadAllBytes(path);
                var infos = new List<PdfPageInfo>();
                var props = new iText.Kernel.Pdf.ReaderProperties();
                if (pwd is not null) props.SetPassword(System.Text.Encoding.UTF8.GetBytes(pwd));
                using var stream = new MemoryStream(bytes);
                using var pdf = new iText.Kernel.Pdf.PdfDocument(new iText.Kernel.Pdf.PdfReader(stream, props));
                for (var n = 1; n <= pdf.GetNumberOfPages(); n++) infos.Add(PageGeometry.Describe(pdf.GetPage(n), n));
                Post(() => { if (token == _loadToken) Loaded(bytes, pwd, infos, reset, saved); });
            }
            catch (Exception ex)
            {
                Log.Warn("PBJVIEW", $"load failed: {ex}");
                Post(() => Owner?.RaiseLoadFailed(ex.Message));
            }
        });
    }

    private void Loaded(byte[] bytes, string? pwd, List<PdfPageInfo> infos, bool reset, List<Pending> saved)
    {
        var anchor = Anchor();
        _pages = infos;
        _chars.Clear(); _charsLoading.Clear();
        if (_selPage > infos.Count) ClearSelection();
        if (_queue is null) _queue = new PageRenderQueue(bytes, pwd, PostInvalidate);
        else _queue.Reset(bytes, pwd);
        foreach (var p in saved) p.NeedGen = _queue.Generation;
        Relayout();
        if (reset) { _scale = 1; _ox = 0; _oy = _topInset; _current = 0; }
        else Restore(anchor);
        Clamp(); Moved();
        Owner?.RaiseCurrentPageChanged(Math.Max(1, _current)); // the page count may have changed
    }

    public void Release()
    {
        _loadToken++;
        RemoveCallbacks(_settle);
        _queue?.Dispose(); _queue = null;
        _pages = []; _slot = [];
        if (Current is not null && Current.TryGetTarget(out var c) && c == this) Current = null;
    }

    public void BeginPending(int id, PdfMark mark) { _pending[id] = new Pending { Mark = mark }; Invalidate(); }

    public void EndPending(int id, bool saved)
    {
        if (!saved) _pending.Remove(id);
        else if (_pending.TryGetValue(id, out var p)) p.Saved = true;
        Invalidate();
    }

    // ------------------------------------------------------------------ layout

    protected override void OnSizeChanged(int w, int h, int oldw, int oldh)
    {
        base.OnSizeChanged(w, h, oldw, oldh);
        var anchor = Anchor();
        Relayout();
        Restore(anchor);
        Clamp(); Moved();
    }

    private void Relayout()
    {
        var gap = _grid ? 12 * _dp : 0; // reading: pages run on with no line between them
        var caption = _grid ? 22 * _dp : 0;
        var columnWidth = _grid ? (Width - gap * (_columns + 1)) / _columns : Width;
        _slot = new RectF[_pages.Count];
        float y = _grid ? gap : 0, rowHeight = 0;
        for (var i = 0; i < _slot.Length; i++)
        {
            var (pw, ph) = PreviewGeometry.RotatedSize(_pages[i]);
            if (pw <= 0 || ph <= 0) (pw, ph) = (595, 842);
            var column = i % _columns;
            var height = (float)(columnWidth * ph / pw);
            var width = columnWidth;
            if (_grid && height > columnWidth * 1.45f) { height = columnWidth * 1.45f; width = (float)(height * pw / ph); }
            var x = _grid ? gap + column * (columnWidth + gap) + (columnWidth - width) / 2 : 0;
            _slot[i] = new RectF(x, y, x + width, y + height);
            rowHeight = Math.Max(rowHeight, height);
            if (column == _columns - 1 || i == _slot.Length - 1) { y += rowHeight + caption + gap; rowHeight = 0; }
        }
        _contentHeight = Math.Max(0, _grid ? y : y - gap);
    }

    private (int Index, float Fraction) Anchor()
    {
        if (_slot.Length == 0) return (0, 0);
        var y = (_topInset - _oy) / _scale;
        var i = PageAt(y);
        return (i, (y - _slot[i].Top) / Math.Max(1f, _slot[i].Height()));
    }

    private void Restore((int Index, float Fraction) a)
    {
        if (_slot.Length == 0) return;
        var s = _slot[Math.Min(a.Index, _slot.Length - 1)];
        _oy = _topInset - (s.Top + a.Fraction * s.Height()) * _scale;
    }

    /// <summary>The first page of the row that starts at or above this height.</summary>
    private int PageAt(float contentY)
    {
        int lo = 0, hi = (_slot.Length - 1) / _columns;
        while (lo < hi)
        {
            var mid = (lo + hi + 1) / 2;
            if (_slot[mid * _columns].Top <= contentY) lo = mid; else hi = mid - 1;
        }
        return lo * _columns;
    }

    private void Clamp()
    {
        var sw = Width * _scale;
        var sh = _contentHeight * _scale;
        _ox = sw <= Width ? (Width - sw) / 2f : Math.Clamp(_ox, Width - sw, 0f);
        var room = Height - _topInset - _bottomInset;
        _oy = sh <= room ? _topInset : Math.Clamp(_oy, Height - _bottomInset - sh, _topInset);
    }

    private (int First, int Last) VisibleRange()
    {
        if (_slot.Length == 0) return (0, -1);
        var last = Math.Min(_slot.Length - 1, PageAt((Height - _oy) / _scale) + _columns - 1);
        return (PageAt(-_oy / _scale), last);
    }

    // ------------------------------------------------------------------ what to draw next

    /// <summary>Call after any scroll, zoom or layout change.</summary>
    private void Moved()
    {
        Invalidate();
        if (_queue is null || _slot.Length == 0 || Width == 0) return;
        var (first, last) = VisibleRange();
        var order = new List<(int, int)>();
        for (var i = first; i <= last; i++) order.Add((i + 1, BaseDpi(i)));
        var visible = order.Count;
        for (var k = 1; k <= _columns; k++)
        {
            if (last + k < _slot.Length) order.Add((last + k + 1, BaseDpi(last + k)));
            if (first - k >= 0) order.Add((first - k + 1, BaseDpi(first - k)));
        }
        _queue.Want(order.ToArray(), visible);

        var middle = ((_topInset + Height - _bottomInset) / 2f - _oy) / _scale;
        var page = PageAt(middle) + 1;
        if (_oy >= _topInset - 1) page = 1;
        if (page != _current) { _current = page; Owner?.RaiseCurrentPageChanged(page); }

        RemoveCallbacks(_settle);
        PostDelayed(_settle, 90);
    }

    private int BaseDpi(int i)
    {
        var (pw, _) = PreviewGeometry.RotatedSize(_pages[i]);
        return pw <= 0 ? 96 : Math.Clamp((int)Math.Round(72.0 * _slot[i].Width() / pw), 12, 400);
    }

    /// <summary>Movement has stopped: ask for a sharp picture of what is on screen, and read its text.</summary>
    private void Settled()
    {
        if (_queue is null || _slot.Length == 0) return;
        var patches = new List<PatchRequest>();
        if (_scale > 1.05f && !_grid)
        {
            var (first, last) = VisibleRange();
            float margin = 0.15f * Width;
            for (var i = first; i <= last; i++)
            {
                var s = _slot[i];
                var part = new RectF((-margin - _ox) / _scale, (-margin - _oy) / _scale, (Width + margin - _ox) / _scale, (Height + margin - _oy) / _scale);
                if (!part.Intersect(s)) continue;
                var (pw, ph) = PreviewGeometry.RotatedSize(_pages[i]);
                float kx = (float)pw / s.Width(), ky = (float)ph / s.Height();
                var rect = new System.Drawing.RectangleF((part.Left - s.Left) * kx, (part.Top - s.Top) * ky, part.Width() * kx, part.Height() * ky);
                if (rect.Width < 2 || rect.Height < 2) continue;
                patches.Add(new PatchRequest(i + 1, rect, (int)Math.Round(72 * _scale / kx)));
            }
        }
        _queue.WantPatches(patches.ToArray());
        if (!_grid && _current > 0) LoadChars(_current);
    }

    // ------------------------------------------------------------------ moving about

    public void GoToPage(int page)
    {
        if (_slot.Length == 0) return;
        _scroller.ForceFinished(true);
        _oy = _topInset - _slot[Math.Clamp(page, 1, _slot.Length) - 1].Top * _scale;
        Clamp(); Moved(); ShowThumb();
    }

    public void ShowHit(PdfHit hit)
    {
        if (hit.Page < 1 || hit.Page > _slot.Length || ToContent(hit.Page - 1, hit.Left, hit.Bottom, hit.Width, hit.Height) is not { } r) return;
        _scroller.ForceFinished(true);
        _oy = _topInset + (Height - _topInset - _bottomInset) / 3f - r.CenterY() * _scale;
        _ox = Width / 2f - r.CenterX() * _scale;
        Clamp(); Moved();
    }

    private void ZoomAnimated(float target, float fx, float fy)
    {
        var from = _scale;
        var cx = (fx - _ox) / from; var cy = (fy - _oy) / from;
        var a = ValueAnimator.OfFloat(from, target)!;
        a.SetDuration(220);
        a.SetInterpolator(new Android.Views.Animations.DecelerateInterpolator());
        a.Update += (_, e) =>
        {
            _scale = (float)e.Animation.AnimatedValue!;
            _ox = fx - cx * _scale; _oy = fy - cy * _scale;
            Clamp(); Moved();
        };
        a.Start();
    }

    // ------------------------------------------------------------------ drawing

    protected override void OnDraw(Canvas canvas)
    {
        base.OnDraw(canvas);
        if (_slot.Length == 0) return;
        var (first, last) = VisibleRange();
        var saved = canvas.Save();
        canvas.Translate(_ox, _oy);
        canvas.Scale(_scale, _scale);
        List<int>? finished = null;
        for (var i = first; i <= last; i++)
        {
            if (_pageDrag && i == _dragPage) { _fill.Color = Color.Argb(255, 40, 40, 40); canvas.DrawRect(_slot[i], _fill); continue; }
            var gen = DrawPage(canvas, i, _slot[i]);
            foreach (var (id, p) in _pending)
            {
                if (p.Mark.Page != i + 1) continue;
                if (gen >= p.NeedGen) (finished ??= []).Add(id);
                else DrawMark(canvas, p.Mark);
            }
            foreach (var m in _marks) if (m.Page == i + 1) DrawMark(canvas, m);
            for (var h = 0; h < _hits.Count; h++)
                if (_hits[h] is var x && x.Page == i + 1 && ToContent(i, x.Left, x.Bottom, x.Width, x.Height) is { } r)
                    canvas.DrawRect(r, h == _currentHit ? _hitNow : _hit);
            if (_grid) DrawGridExtras(canvas, i);
        }
        if (finished is not null) foreach (var id in finished) _pending.Remove(id);
        DrawSelection(canvas);
        DrawStroke(canvas);
        if (_pageDrag) DrawPageDrag(canvas);
        canvas.RestoreToCount(saved);
        DrawThumb(canvas);
    }

    /// <summary>Draws one page and returns the document version its picture came from.</summary>
    private int DrawPage(Canvas canvas, int i, RectF at)
    {
        canvas.DrawRect(at, _white);
        if (_queue is not { } q) return 0;
        lock (q.Sync)
        {
            if (q.Peek(i + 1) is not { } e) return 0;
            if (e.Failed)
            {
                _text.TextSize = 14 * _dp; _text.Color = Color.Gray;
                canvas.DrawText("This page can't be shown", at.CenterX(), at.CenterY(), _text);
                return e.Gen;
            }
            canvas.DrawBitmap(e.Bitmap, null, at, _bitmapPaint);
            if (_scale > 1.05f && q.PeekPatch(i + 1) is { Failed: false } patch && patch.Gen >= e.Gen)
            {
                var (pw, ph) = PreviewGeometry.RotatedSize(_pages[i]);
                float kx = at.Width() / (float)pw, ky = at.Height() / (float)ph;
                canvas.DrawBitmap(patch.Bitmap, null, new RectF(at.Left + patch.Part.Left * kx, at.Top + patch.Part.Top * ky,
                    at.Left + patch.Part.Right * kx, at.Top + patch.Part.Bottom * ky), _bitmapPaint);
            }
            return e.Gen;
        }
    }

    private void DrawGridExtras(Canvas canvas, int i)
    {
        var s = _slot[i];
        var on = _selectedPages.Contains(i + 1);
        _text.TextSize = 12 * _dp; _text.Color = on ? Color.White : Color.Argb(255, 170, 170, 170);
        canvas.DrawText($"{i + 1}", s.CenterX(), s.Bottom + 16 * _dp, _text);
        if (!on) return;
        _line.SetStyle(Paint.Style.Stroke); _line.Color = _handle.Color; _line.StrokeWidth = 3 * _dp;
        canvas.DrawRect(s, _line);
        var (x, y, r) = (s.Right - 14 * _dp, s.Top + 14 * _dp, 10 * _dp);
        canvas.DrawCircle(x, y, r, _handle);
        _line.Color = Color.White; _line.StrokeWidth = 2 * _dp;
        canvas.DrawLine(x - r * .45f, y, x - r * .1f, y + r * .38f, _line);
        canvas.DrawLine(x - r * .1f, y + r * .38f, x + r * .5f, y - r * .35f, _line);
    }

    private void DrawMark(Canvas canvas, PdfMark m)
    {
        var color = new Color(unchecked((int)m.Argb));
        var perPoint = _slot[m.Page - 1].Width() / (float)PreviewGeometry.RotatedSize(_pages[m.Page - 1]).Width;
        _line.SetStyle(Paint.Style.Stroke); _line.Color = color;
        _line.StrokeWidth = m.LineWidth * perPoint; _line.StrokeCap = Paint.Cap.Round; _line.StrokeJoin = Paint.Join.Round;
        _fill.Color = color;
        foreach (var b in m.Boxes)
        {
            if (ToContent(m.Page - 1, b.Left, b.Top, b.Width, b.Height) is not { } r) continue; // Top is the PDF bottom here
            switch (m.Style)
            {
                case PdfMarkStyle.Fill:
                    // like real highlighter ink: the words under it stay black
                    if (OperatingSystem.IsAndroidVersionAtLeast(29)) _fill.BlendMode = Android.Graphics.BlendMode.Multiply;
                    canvas.DrawRect(r, _fill);
                    if (OperatingSystem.IsAndroidVersionAtLeast(29)) _fill.BlendMode = null;
                    break;
                case PdfMarkStyle.Frame: canvas.DrawRect(r, _line); break;
                case PdfMarkStyle.Underline: canvas.DrawLine(r.Left, r.Bottom, r.Right, r.Bottom, _line); break;
                case PdfMarkStyle.Strike: canvas.DrawLine(r.Left, r.CenterY(), r.Right, r.CenterY(), _line); break;
            }
        }
        if (m.Points is { Count: > 1 } points)
        {
            using var path = new Path();
            for (var k = 0; k < points.Count; k++)
            {
                if (ToContent(m.Page - 1, points[k].X, points[k].Y, 0, 0) is not { } p) continue;
                if (k == 0) path.MoveTo(p.Left, p.Top); else path.LineTo(p.Left, p.Top);
            }
            canvas.DrawPath(path, _line);
        }
    }

    // ------------------------------------------------------------------ coordinates

    /// <summary>A PDF user-space box in content coordinates.</summary>
    private RectF? ToContent(int i, float left, float bottom, float width, float height)
    {
        if (i < 0 || i >= _pages.Count) return null;
        var s = _slot[i];
        var info = _pages[i];
        var r = PreviewGeometry.ToPreview(new SignaturePlacement
        {
            PageNumber = i + 1, Left = left, Bottom = bottom, Width = width, Height = height,
            PageWidth = info.Width, PageHeight = info.Height, Source = default,
        }, info, s.Width(), s.Height());
        return new RectF(s.Left + (float)r.Left, s.Top + (float)r.Top, s.Left + (float)(r.Left + r.Width), s.Top + (float)(r.Top + r.Height));
    }

    private System.Drawing.PointF ToPdf(int i, float cx, float cy)
    {
        var s = _slot[i];
        var (x, y) = PreviewGeometry.FromPreview(cx - s.Left, cy - s.Top, _pages[i], s.Width(), s.Height());
        return new System.Drawing.PointF(x, y);
    }

    private PointF FromScreen(float x, float y) => new((x - _ox) / _scale, (y - _oy) / _scale);

    /// <summary>The page under a content point, or -1.</summary>
    private int HitPage(PointF c)
    {
        if (_slot.Length == 0) return -1;
        var first = PageAt(c.Y);
        for (var i = first; i < Math.Min(first + _columns, _slot.Length); i++)
            if (_slot[i].Contains(c.X, c.Y)) return i;
        return -1;
    }

    // ------------------------------------------------------------------ debug (adb)

    internal void DebugZoom(float s, float x, float y)
    {
        var c = FromScreen(x, y);
        _scale = Math.Clamp(s, MinScale, MaxScale);
        _ox = x - c.X * _scale; _oy = y - c.Y * _scale;
        Clamp(); Moved();
    }

    internal string DebugDump()
    {
        var (f, l) = VisibleRange();
        return $"zoom={_scale:0.##} off=({_ox:0},{_oy:0}) page={_current}/{_pages.Count} visible={f + 1}-{l + 1} grid={_grid} " +
               $"selection={(_selPage > 0 ? $"p{_selPage} \"{SelectedText().Text}\"" : "none")} pending={_pending.Count} {_queue?.Stats()}";
    }
}
