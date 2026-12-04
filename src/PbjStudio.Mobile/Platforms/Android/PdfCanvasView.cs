using Android.Content;
using Android.Graphics;
using Android.OS;
using Android.Util;
using Android.Views;
using Android.Widget;
using KcsPdfSigner.Core;
using PbjStudio.Mobile.Controls;
using Color = Android.Graphics.Color;
using View = Android.Views.View;
using Paint = Android.Graphics.Paint;
using RectF = Android.Graphics.RectF;
using PointF = Android.Graphics.PointF;

namespace PbjStudio.Mobile;

/// <summary>
/// Native page stack. Content coordinates: pages are stacked top to bottom, each as wide as the view
/// at scale 1. Screen = content * Scale + (OffsetX, OffsetY). Only visible pages are drawn, from the
/// bitmap cache; everything else is the black background.
/// </summary>
public class PdfCanvasView : View
{
    internal static WeakReference<PdfCanvasView>? Current;

    private const float GapDp = 8f;

    private readonly GestureDetector _gestures;
    private readonly OverScroller _scroller;
    private readonly Paint _white = new() { Color = Color.White };
    private readonly Paint _bitmapPaint = new(PaintFlags.FilterBitmap);
    private readonly Paint _hitPaint = new() { Color = Color.Argb(110, 255, 214, 0) };
    private readonly Paint _framePaint = new(PaintFlags.AntiAlias) { Color = Color.Argb(255, 0, 122, 255), StrokeWidth = 4f };
    private readonly Paint _areaFill = new() { Color = Color.Argb(50, 0, 122, 255) };
    private readonly Paint _areaStroke = new(PaintFlags.AntiAlias) { Color = Color.Argb(255, 0, 122, 255), StrokeWidth = 3f };
    private readonly float _gap;

    private List<PdfPageInfo> _pages = [];
    private float[] _top = [];     // content y of each page's top
    private float[] _height = [];  // content height of each page
    private float _contentWidth, _contentHeight;
    private PageRenderQueue? _queue;
    private byte[]? _bytes;
    private string? _path, _password;
    private int _loadToken;
    private int _current = 1;

    // Zoom state (pinch gestures arrive in a later step).
    internal float Scale = 1f, OffsetX, OffsetY;
    internal float MinScale = 1f, MaxScale = 5f;

    // Area drawing
    private int _areaPage;
    private PointF? _areaStart, _areaEnd;

    private IReadOnlyCollection<int> _selected = Array.Empty<int>();
    private IReadOnlyList<PdfHit> _hits = Array.Empty<PdfHit>();

    public PdfCanvasMode Mode { get; set; }

    public IReadOnlyCollection<int> SelectedPages { get => _selected; set { _selected = value; Invalidate(); } }
    public IReadOnlyList<PdfHit> SearchHits { get => _hits; set { _hits = value; Invalidate(); } }

    public event Action<int, System.Drawing.PointF>? PageTapped;
    public event Action<int>? CurrentPageChanged;
    public event Action<int, IReadOnlyList<System.Drawing.RectangleF>, string>? TextSelected;
    public event Action<int, System.Drawing.RectangleF>? AreaDrawn;

    public int PageCount => _pages.Count;
    public int CurrentPageNumber => _current;

    public PdfCanvasView(Context? context) : base(context)
    {
        SetBackgroundColor(Color.Black);
        _gap = TypedValue.ApplyDimension(ComplexUnitType.Dip, GapDp, Resources!.DisplayMetrics);
        _scroller = new OverScroller(context);
        _gestures = new GestureDetector(context, new Gestures(this));
        Current = new WeakReference<PdfCanvasView>(this);
    }

    // ------------------------------------------------------------------ loading

    public void Load(string path, string? password)
    {
        _path = path; _password = password;
        StartLoad(resetView: true);
    }

    public void Reload()
    {
        if (_path is not null) StartLoad(resetView: false);
    }

    private void StartLoad(bool resetView)
    {
        var token = ++_loadToken;
        var path = _path!; var pwd = _password;
        Task.Run(() =>
        {
            try
            {
                var bytes = File.ReadAllBytes(path);
                var infos = new List<PdfPageInfo>();
                var props = new iText.Kernel.Pdf.ReaderProperties();
                if (pwd is not null) props.SetPassword(System.Text.Encoding.UTF8.GetBytes(pwd));
                using var pdf = new iText.Kernel.Pdf.PdfDocument(new iText.Kernel.Pdf.PdfReader(path, props));
                for (var n = 1; n <= pdf.GetNumberOfPages(); n++) infos.Add(PageGeometry.Describe(pdf.GetPage(n), n));
                Post(() => { if (token == _loadToken) Apply(bytes, infos, resetView); });
            }
            catch (Exception ex) { Log.Warn("PBJVIEW", $"load failed: {ex.Message}"); }
        });
    }

    private void Apply(byte[] bytes, List<PdfPageInfo> infos, bool resetView)
    {
        // Remember position as page index + fraction so a reload with a different page count stays put.
        var anchor = (_pages.Count > 0 && !resetView) ? AnchorAtTop() : (0, 0f);
        _bytes = bytes;
        _pages = infos;
        Relayout();
        if (_queue is null) _queue = new PageRenderQueue(bytes, _password, () => PostInvalidate());
        else _queue.Reset(bytes);
        if (resetView) { Scale = 1f; OffsetX = 0; OffsetY = 0; }
        else RestoreAnchor(anchor);
        ClampOffsets();
        RequestRenders();
        Invalidate();
    }

    public void Release()
    {
        _loadToken++;
        _queue?.Dispose(); _queue = null;
        if (Current is not null && Current.TryGetTarget(out var c) && c == this) Current = null;
    }

    protected override void OnDetachedFromWindow()
    {
        base.OnDetachedFromWindow();
    }

    // ------------------------------------------------------------------ layout

    protected override void OnSizeChanged(int w, int h, int oldw, int oldh)
    {
        base.OnSizeChanged(w, h, oldw, oldh);
        if (_pages.Count == 0) return;
        var anchor = AnchorAtTop();
        Relayout();
        RestoreAnchor(anchor);
        ClampOffsets();
        RequestRenders();
    }

    private void Relayout()
    {
        var n = _pages.Count;
        _top = new float[n]; _height = new float[n];
        _contentWidth = Math.Max(1, Width);
        float y = 0;
        for (var i = 0; i < n; i++)
        {
            var (pw, ph) = PreviewGeometry.RotatedSize(_pages[i]);
            if (pw <= 0 || ph <= 0) { pw = 595; ph = 842; }
            _top[i] = y;
            _height[i] = (float)(_contentWidth * ph / pw);
            y += _height[i] + _gap;
        }
        _contentHeight = Math.Max(0, y - _gap);
    }

    private (int Index, float Fraction) AnchorAtTop()
    {
        if (_top.Length == 0) return (0, 0);
        var contentY = -OffsetY / Scale;
        var i = PageIndexAt(contentY);
        return (i, (contentY - _top[i]) / Math.Max(1f, _height[i]));
    }

    private void RestoreAnchor((int Index, float Fraction) a)
    {
        if (_top.Length == 0) return;
        var i = Math.Min(a.Index, _top.Length - 1);
        OffsetY = -(_top[i] + a.Fraction * _height[i]) * Scale;
    }

    private int PageIndexAt(float contentY)
    {
        var lo = 0; var hi = _top.Length - 1;
        while (lo < hi)
        {
            var mid = (lo + hi + 1) / 2;
            if (_top[mid] <= contentY) lo = mid; else hi = mid - 1;
        }
        return lo;
    }

    private void ClampOffsets()
    {
        var sw = _contentWidth * Scale;
        var sh = _contentHeight * Scale;
        OffsetX = sw <= Width ? (Width - sw) / 2f : Math.Clamp(OffsetX, Width - sw, 0f);
        OffsetY = sh <= Height ? 0f : Math.Clamp(OffsetY, Height - sh, 0f);
    }

    // ------------------------------------------------------------------ rendering requests

    private (int First, int Last) VisibleRange()
    {
        if (_top.Length == 0) return (0, -1);
        var y0 = -OffsetY / Scale;
        var y1 = (Height - OffsetY) / Scale;
        var first = PageIndexAt(y0);
        var last = PageIndexAt(y1);
        return (first, last);
    }

    private int DpiFor(int page)
    {
        var (pw, _) = PreviewGeometry.RotatedSize(_pages[page - 1]);
        if (pw <= 0) return 96;
        return Math.Clamp((int)Math.Round(72.0 * _contentWidth / pw), 36, 600);
    }

    private void RequestRenders()
    {
        if (_queue is null || _pages.Count == 0) return;
        var (first, last) = VisibleRange();
        var order = new List<int>();
        for (var i = first; i <= last; i++) order.Add(i + 1);
        if (last + 1 < _pages.Count) order.Add(last + 2);
        if (first - 1 >= 0) order.Add(first);
        var pages = _pages;
        var width = _contentWidth;
        _queue.Want(order.ToArray(), p => DpiFor(p));
        UpdateCurrent();
    }

    private void UpdateCurrent()
    {
        if (_top.Length == 0) return;
        var centre = (Height / 2f - OffsetY) / Scale;
        var page = PageIndexAt(centre) + 1;
        if (page == _current) return;
        _current = page;
        CurrentPageChanged?.Invoke(page);
    }

    public void GoToPage(int page)
    {
        if (_top.Length == 0) return;
        page = Math.Clamp(page, 1, _top.Length);
        _scroller.ForceFinished(true);
        OffsetY = -_top[page - 1] * Scale;
        ClampOffsets();
        RequestRenders();
        Invalidate();
    }

    // ------------------------------------------------------------------ drawing

    protected override void OnDraw(Canvas? canvas)
    {
        base.OnDraw(canvas);
        if (canvas is null) return;
        canvas.DrawColor(Color.Black);
        if (_pages.Count == 0) return;

        var (first, last) = VisibleRange();
        var q = _queue;
        var count = canvas.Save();
        canvas.Translate(OffsetX, OffsetY);
        canvas.Scale(Scale, Scale);

        for (var i = first; i <= last; i++)
        {
            var rect = new RectF(0, _top[i], _contentWidth, _top[i] + _height[i]);
            canvas.DrawRect(rect, _white);

            if (q is not null)
            {
                lock (q.Sync)
                {
                    var e = q.Peek(i + 1);
                    if (e is not null && !e.Bitmap.IsRecycled && e.Bitmap.Width > 1)
                        canvas.DrawBitmap(e.Bitmap, null, rect, _bitmapPaint);
                }
            }

            if (_hits.Count > 0)
            {
                foreach (var h in _hits)
                    if (h.Page == i + 1 && ToContentRect(i, h.Left, h.Bottom, h.Width, h.Height) is { } r)
                        canvas.DrawRect(r, _hitPaint);
            }

            if (_selected.Contains(i + 1))
            {
                _framePaint.SetStyle(Paint.Style.Stroke);
                canvas.DrawRect(rect, _framePaint);
            }
        }

        if (_areaStart is { } s && _areaEnd is { } en && _areaPage > 0)
        {
            var r = new RectF(Math.Min(s.X, en.X), Math.Min(s.Y, en.Y), Math.Max(s.X, en.X), Math.Max(s.Y, en.Y));
            canvas.DrawRect(r, _areaFill);
            _areaStroke.SetStyle(Paint.Style.Stroke);
            canvas.DrawRect(r, _areaStroke);
        }

        canvas.RestoreToCount(count);
    }

    /// <summary>A PDF user-space box as a rectangle in content coordinates.</summary>
    private RectF? ToContentRect(int index, float left, float bottom, float width, float height)
    {
        var info = _pages[index];
        var user = new iText.Kernel.Geom.Rectangle(left, bottom, width, height);
        var d = PageGeometry.UserToDisplay(info, user);
        var (dw, dh) = PageGeometry.DisplaySize(info);
        if (dw <= 0 || dh <= 0) return null;
        var sx = _contentWidth / dw; var sy = _height[index] / dh;
        return new RectF(d.GetLeft() * sx, _top[index] + (dh - d.GetTop()) * sy,
                         d.GetRight() * sx, _top[index] + (dh - d.GetBottom()) * sy);
    }

    // ------------------------------------------------------------------ touch

    private PointF ScreenToContent(float x, float y) => new((x - OffsetX) / Scale, (y - OffsetY) / Scale);

    private (float X, float Y) ContentToPdf(int index, float cx, float cy)
        => PreviewGeometry.FromPreview(cx, cy - _top[index], _pages[index], _contentWidth, _height[index]);

    public override bool OnTouchEvent(MotionEvent? e)
    {
        if (e is null) return false;
        if (Mode == PdfCanvasMode.DrawArea && _pages.Count > 0 && e.PointerCount == 1)
            return HandleDraw(e);
        return _gestures.OnTouchEvent(e) || base.OnTouchEvent(e);
    }

    private bool HandleDraw(MotionEvent e)
    {
        var c = ScreenToContent(e.GetX(), e.GetY());
        switch (e.ActionMasked)
        {
            case MotionEventActions.Down:
                _scroller.ForceFinished(true);
                _areaPage = PageIndexAt(c.Y) + 1;
                _areaStart = _areaEnd = Clamp(_areaPage - 1, c);
                Parent?.RequestDisallowInterceptTouchEvent(true);
                Invalidate();
                return true;
            case MotionEventActions.Move when _areaStart is not null:
                _areaEnd = Clamp(_areaPage - 1, c);
                Invalidate();
                return true;
            case MotionEventActions.Up when _areaStart is { } s && _areaEnd is { } en:
            {
                _areaEnd = Clamp(_areaPage - 1, c);
                en = _areaEnd!;
                var idx = _areaPage - 1;
                var a = ContentToPdf(idx, s.X, s.Y);
                var b = ContentToPdf(idx, en.X, en.Y);
                var rect = new System.Drawing.RectangleF(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));
                _areaStart = _areaEnd = null;
                Invalidate();
                if (rect.Width > 2 && rect.Height > 2) AreaDrawn?.Invoke(_areaPage, rect);
                return true;
            }
            case MotionEventActions.Cancel:
                _areaStart = _areaEnd = null;
                Invalidate();
                return true;
        }
        return true;
    }

    private PointF Clamp(int index, PointF p)
        => new(Math.Clamp(p.X, 0, _contentWidth), Math.Clamp(p.Y, _top[index], _top[index] + _height[index]));

    public override void ComputeScroll()
    {
        base.ComputeScroll();
        if (_scroller.ComputeScrollOffset())
        {
            OffsetX = -_scroller.CurrX;
            OffsetY = -_scroller.CurrY;
            ClampOffsets();
            RequestRenders();
            PostInvalidateOnAnimation();
        }
    }

    private sealed class Gestures(PdfCanvasView v) : GestureDetector.SimpleOnGestureListener
    {
        public override bool OnDown(MotionEvent e) { v._scroller.ForceFinished(true); return true; }

        public override bool OnScroll(MotionEvent? e1, MotionEvent e2, float dx, float dy)
        {
            v.OffsetX -= dx; v.OffsetY -= dy;
            v.ClampOffsets(); v.RequestRenders(); v.Invalidate();
            return true;
        }

        public override bool OnFling(MotionEvent? e1, MotionEvent e2, float vx, float vy)
        {
            var sw = (int)(v._contentWidth * v.Scale); var sh = (int)(v._contentHeight * v.Scale);
            var minX = 0; var maxX = Math.Max(0, sw - v.Width);
            var minY = 0; var maxY = Math.Max(0, sh - v.Height);
            v._scroller.Fling((int)-v.OffsetX, (int)-v.OffsetY, (int)-vx, (int)-vy, minX, maxX, minY, maxY);
            v.PostInvalidateOnAnimation();
            return true;
        }

        public override bool OnSingleTapUp(MotionEvent e)
        {
            if (v._pages.Count == 0) return false;
            var c = v.ScreenToContent(e.GetX(), e.GetY());
            var idx = v.PageIndexAt(c.Y);
            if (c.Y > v._top[idx] + v._height[idx] || c.X < 0 || c.X > v._contentWidth) return false;
            var p = v.ContentToPdf(idx, c.X, c.Y);
            v.PageTapped?.Invoke(idx + 1, new System.Drawing.PointF(p.X, p.Y));
            return true;
        }
    }

    // ------------------------------------------------------------------ debug

    internal void DebugSetZoom(float s, float x, float y)
    {
        Scale = Math.Clamp(s, MinScale, MaxScale); OffsetX = x; OffsetY = y;
        ClampOffsets(); RequestRenders(); Invalidate();
    }

    internal string DebugDump()
    {
        var (f, l) = VisibleRange();
        var ms = _queue?.LastRenderMs;
        var vis = string.Join(",", Enumerable.Range(f + 1, Math.Max(0, l - f + 1)));
        var times = ms is null ? "" : string.Join(" ", ms.OrderBy(k => k.Key).Select(k => $"p{k.Key}={k.Value}ms"));
        return $"zoom={Scale:0.##} off=({OffsetX:0},{OffsetY:0}) current={_current}/{_pages.Count} visible=[{vis}] " +
               $"cache={(_queue?.CachedBytes ?? 0) / 1048576}MB render: {times}";
    }
}
