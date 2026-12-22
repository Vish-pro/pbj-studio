using Android.Content;
using Android.Graphics;
using Android.Views;
using Android.Widget;
using KcsPdfSigner.Core.Documents;
using PbjStudio.Mobile.Controls;
using Color = Android.Graphics.Color;
using Paint = Android.Graphics.Paint;
using Path = Android.Graphics.Path;
using PointF = Android.Graphics.PointF;
using RectF = Android.Graphics.RectF;
using View = Android.Views.View;

namespace PbjStudio.Mobile;

/// <summary>Fingers: scroll, fling, pinch, double tap, hold to select text, handles, drawing, page dragging, quick scroll.</summary>
public partial class PdfCanvasView
{
    private enum Drag { None, Waiting, Mark, Extend, Area, Ink, Page, Thumb, Swallow }

    private GestureDetector _gestures = null!;
    private float _span; // distance between the fingers
    private OverScroller _scroller = null!;
    private Java.Lang.Runnable _settle = null!, _hideThumb = null!, _edge = null!;

    private Drag _drag;
    private bool _multi, _moved, _touching;
    private PointF _last = new(), _down = new(), _finger = new();
    private PdfCanvasMode _mode;

    // text selection: page (1-based) and two ends, each a line and a character
    private readonly Dictionary<int, List<PageCharLine>> _chars = new();
    private readonly HashSet<int> _charsLoading = [];
    private int _selPage;
    private (int Line, int Char) _anchor, _focus;
    private (int Line, int Char)? _wordStart, _wordEnd;
    private PointF? _holdAt;

    // drawing
    private int _drawPage = -1;
    private readonly List<PointF> _stroke = [];

    // page grid
    private bool _pageDrag => _drag == Drag.Page;
    private int _dragPage = -1, _dropBefore = -1;

    // quick-scroll thumb
    private bool _thumbShown;

    public PdfCanvasMode Mode { set { _mode = value; CancelDrag(); if (value != PdfCanvasMode.Pan) ClearSelection(); } }

    private void InitTouch(Context context)
    {
        _scroller = new OverScroller(context);
        _gestures = new GestureDetector(context, new Taps(this));
        _settle = new Java.Lang.Runnable(Settled);
        _hideThumb = new Java.Lang.Runnable(() => { if (_drag != Drag.Thumb) { _thumbShown = false; Invalidate(); } });
        _edge = new Java.Lang.Runnable(EdgeScroll);
    }

    // ------------------------------------------------------------------ touch entry

    public override bool OnTouchEvent(MotionEvent? e)
    {
        if (e is null || _slot.Length == 0) return true;
        _touching = e.ActionMasked is not (MotionEventActions.Up or MotionEventActions.Cancel);
        switch (e.ActionMasked)
        {
            case MotionEventActions.Down:
                _multi = false; _moved = false;
                _down = new PointF(e.GetX(), e.GetY()); _finger = new PointF(e.GetX(), e.GetY());
                _drag = StartDrag();
                if (_drag != Drag.None) { _scroller.ForceFinished(true); return true; }
                break;

            case MotionEventActions.PointerDown when !_grid:
                if (!_multi)
                {
                    _multi = true;
                    CancelDrag();
                    var cancel = MotionEvent.Obtain(e)!;
                    cancel.Action = MotionEventActions.Cancel;
                    _gestures.OnTouchEvent(cancel);
                    cancel.Recycle();
                }
                _last = Centre(e, -1); _span = Span(e, -1);
                return true;

            case MotionEventActions.PointerUp when _multi:
                _last = Centre(e, e.ActionIndex); _span = Span(e, e.ActionIndex);
                return true;

            case MotionEventActions.Move when _multi:
                var c = Centre(e, -1);
                var span = Span(e, -1);
                var to = _span > 8 * _dp && span > 8 * _dp ? Math.Clamp(_scale * span / _span, MinScale, MaxScale) : _scale;
                // what was between the fingers stays between the fingers
                _ox = c.X - (_last.X - _ox) * to / _scale; _oy = c.Y - (_last.Y - _oy) * to / _scale;
                _scale = to; _last = c; _span = span;
                Clamp(); Moved();
                return true;

            case MotionEventActions.Up or MotionEventActions.Cancel when _multi:
                _multi = false;
                return true;
        }
        if (_drag != Drag.None)
        {
            _finger = new PointF(e.GetX(), e.GetY());
            if (!_moved && Math.Abs(_finger.X - _down.X) + Math.Abs(_finger.Y - _down.Y) > 8 * _dp) _moved = true;
            if (e.ActionMasked == MotionEventActions.Move) DragMove(e);
            else if (e.ActionMasked == MotionEventActions.Up) DragEnd();
            else if (e.ActionMasked == MotionEventActions.Cancel) CancelDrag();
            return true;
        }
        _gestures.OnTouchEvent(e);
        return true;
    }

    private static PointF Centre(MotionEvent e, int without)
    {
        float x = 0, y = 0; var n = 0;
        for (var i = 0; i < e.PointerCount; i++)
        {
            if (i == without) continue;
            x += e.GetX(i); y += e.GetY(i); n++;
        }
        return new PointF(x / Math.Max(1, n), y / Math.Max(1, n));
    }

    /// <summary>Average distance of the fingers from their centre: the page grows exactly as they spread.</summary>
    private static float Span(MotionEvent e, int without)
    {
        var c = Centre(e, without);
        float sum = 0; var n = 0;
        for (var i = 0; i < e.PointerCount; i++)
        {
            if (i == without) continue;
            sum += MathF.Sqrt((e.GetX(i) - c.X) * (e.GetX(i) - c.X) + (e.GetY(i) - c.Y) * (e.GetY(i) - c.Y)); n++;
        }
        return n > 1 ? sum / n : 0;
    }

    // ------------------------------------------------------------------ one-finger drags

    private Drag StartDrag()
    {
        if (_thumbShown && ThumbArea().Contains(_down.X, _down.Y)) { RemoveCallbacks(_hideThumb); return Drag.Thumb; }
        if (_grid) return Drag.None;
        var c = FromScreen(_down.X, _down.Y);
        var page = HitPage(c);
        if (_selPage > 0 && SelectionEnds() is (var start, var end))
        {
            // the handles hang below the ends of the selection
            float ds = Distance(_down, start), de = Distance(_down, end), reach = 26 * _dp;
            if (Math.Min(ds, de) < reach)
            {
                var (first, last) = Ordered();
                (_anchor, _focus) = ds < de ? (last, first) : (first, last);
                _wordStart = _wordEnd = null;
                return Drag.Extend;
            }
        }
        if (page < 0) return Drag.None;
        switch (_mode)
        {
            case PdfCanvasMode.DrawArea or PdfCanvasMode.Ink:
                _drawPage = page;
                _stroke.Clear(); _stroke.Add(c);
                return _mode == PdfCanvasMode.Ink ? Drag.Ink : Drag.Area;
            case PdfCanvasMode.MarkText:
                if (!_chars.TryGetValue(page + 1, out var lines)) { LoadChars(page + 1); return Drag.Waiting; }
                return BeginMark(page + 1, lines) ? Drag.Mark : Drag.None; // away from text: scroll as usual
        }
        return Drag.None;
    }

    private bool BeginMark(int page, List<PageCharLine> lines)
    {
        var c = FromScreen(_down.X, _down.Y);
        if (NearestChar(page, lines, c, 14 * _dp) is not { } at) return false;
        var (from, to) = WordAt(lines, at); // marks cover whole words
        _selPage = page; _anchor = from; _focus = to; _wordStart = from; _wordEnd = to;
        return true;
    }

    private void DragMove(MotionEvent e)
    {
        switch (_drag)
        {
            case Drag.Waiting when HitPage(FromScreen(_down.X, _down.Y)) is >= 0 and var p && _chars.TryGetValue(p + 1, out var lines):
                _drag = BeginMark(p + 1, lines) ? Drag.Mark : Drag.Swallow;
                break;
            case Drag.Mark or Drag.Extend:
                ExtendTo(FromScreen(_finger.X, _finger.Y - (_drag == Drag.Extend && _wordStart is null ? 18 * _dp : 0)));
                PostEdge();
                break;
            case Drag.Area:
                if (_stroke.Count > 1) _stroke.RemoveAt(1);
                _stroke.Add(Inside(_drawPage, FromScreen(_finger.X, _finger.Y)));
                break;
            case Drag.Ink:
                for (var h = 0; h < e.HistorySize; h++) _stroke.Add(Inside(_drawPage, FromScreen(e.GetHistoricalX(h), e.GetHistoricalY(h))));
                _stroke.Add(Inside(_drawPage, FromScreen(_finger.X, _finger.Y)));
                break;
            case Drag.Page:
                FindDrop(); PostEdge();
                break;
            case Drag.Thumb:
                var room = Height - _topInset - _bottomInset - ThumbHeight;
                var f = Math.Clamp((_finger.Y - _topInset - ThumbHeight / 2) / Math.Max(1, room), 0, 1);
                _oy = _topInset - f * Math.Max(0, _contentHeight * _scale - (Height - _topInset - _bottomInset));
                Clamp(); Moved();
                break;
        }
        Invalidate();
    }

    private void DragEnd()
    {
        var was = _drag;
        _drag = Drag.None;
        switch (was)
        {
            case Drag.Mark:
                if (_moved) RaiseSelection(); else { ClearSelection(); RaiseTap(); }
                break;
            case Drag.Extend: RaiseSelection(); break;
            case Drag.Area when _moved && _stroke.Count > 1:
            {
                var (a, b) = (ToPdf(_drawPage, _stroke[0].X, _stroke[0].Y), ToPdf(_drawPage, _stroke[1].X, _stroke[1].Y));
                var r = new System.Drawing.RectangleF(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));
                if (r is { Width: > 3, Height: > 3 }) Owner?.RaiseAreaDrawn(_drawPage + 1, r);
                break;
            }
            case Drag.Ink when _stroke.Count > 1:
                var i = _drawPage;
                Owner?.RaiseInkDrawn(i + 1, _stroke.Select(p => ToPdf(i, p.X, p.Y)).ToList());
                break;
            case Drag.Area or Drag.Ink or Drag.Waiting when !_moved: RaiseTap(); break;
            case Drag.Page:
                var (from, before) = (_dragPage + 1, _dropBefore + 1);
                _dragPage = _dropBefore = -1;
                if (before > 0 && before != from && before != from + 1) Owner?.RaisePageDragged(from, before);
                break;
            case Drag.Thumb: ShowThumb(); break;
        }
        _stroke.Clear();
        Invalidate();
    }

    private void CancelDrag()
    {
        if (_drag == Drag.Mark) ClearSelection();
        _drag = Drag.None;
        _stroke.Clear(); _dragPage = _dropBefore = -1;
        Invalidate();
    }

    private PointF Inside(int page, PointF p)
    {
        var s = _slot[page];
        return new PointF(Math.Clamp(p.X, s.Left, s.Right), Math.Clamp(p.Y, s.Top, s.Bottom));
    }

    private static float Distance(PointF a, PointF b) => MathF.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    /// <summary>Keeps scrolling while a drag is held near the top or bottom edge.</summary>
    private void PostEdge() { RemoveCallbacks(_edge); PostOnAnimation(_edge); }

    private void EdgeScroll()
    {
        if (_drag is not (Drag.Extend or Drag.Mark or Drag.Page) || !_moved) return;
        float zone = 56 * _dp, step = 7 * _dp, before = _oy;
        if (_finger.Y < _topInset + zone) _oy += step;
        else if (_finger.Y > Height - _bottomInset - zone) _oy -= step;
        else return;
        Clamp();
        if (_oy == before) return;
        Moved();
        if (_drag == Drag.Page) FindDrop(); else ExtendTo(FromScreen(_finger.X, _finger.Y));
        PostOnAnimation(_edge);
    }

    // ------------------------------------------------------------------ taps

    private void RaiseTap()
    {
        var c = FromScreen(_down.X, _down.Y);
        var i = HitPage(c);
        Owner?.RaisePageTapped(i + 1, i < 0 ? default : ToPdf(i, c.X, c.Y));
    }

    private sealed class Taps(PdfCanvasView v) : GestureDetector.SimpleOnGestureListener
    {
        public override bool OnDown(MotionEvent e) { v._scroller.ForceFinished(true); return true; }

        public override bool OnScroll(MotionEvent? e1, MotionEvent e2, float dx, float dy)
        {
            v._ox -= dx; v._oy -= dy;
            v.Clamp(); v.Moved(); v.ShowThumb();
            return true;
        }

        public override bool OnFling(MotionEvent? e1, MotionEvent e2, float vx, float vy)
        {
            var minX = (int)Math.Min(0, v.Width - v.Width * v._scale);
            var minY = (int)Math.Min(v._topInset, v.Height - v._bottomInset - v._contentHeight * v._scale);
            v._scroller.Fling((int)v._ox, (int)v._oy, (int)vx, (int)vy, minX, 0, minY, (int)v._topInset);
            v.PostInvalidateOnAnimation();
            return true;
        }

        private bool Instant => v._grid || v._mode != PdfCanvasMode.Pan;

        public override bool OnSingleTapUp(MotionEvent e) { if (Instant) v.RaiseTap(); return true; }

        public override bool OnSingleTapConfirmed(MotionEvent e)
        {
            if (Instant) return true;
            if (v._selPage > 0) v.ClearSelection(); else v.RaiseTap();
            return true;
        }

        public override bool OnDoubleTap(MotionEvent e)
        {
            if (Instant) return false;
            v.ZoomAnimated(v._scale > 1.4f ? 1f : 2.5f, e.GetX(), e.GetY());
            return true;
        }

        public override void OnLongPress(MotionEvent e)
        {
            var c = v.FromScreen(e.GetX(), e.GetY());
            var i = v.HitPage(c);
            if (i < 0) return;
            if (v._grid)
            {
                v.PerformHapticFeedback(FeedbackConstants.LongPress);
                v._dragPage = i; v._drag = Drag.Page; v._dropBefore = -1;
                v.Invalidate();
            }
            else if (v._mode == PdfCanvasMode.Pan)
            {
                v._holdAt = c;
                if (v._chars.ContainsKey(i + 1)) v.SelectWord(i + 1); else v.LoadChars(i + 1);
            }
        }
    }

    public override void ComputeScroll()
    {
        base.ComputeScroll();
        if (!_scroller.ComputeScrollOffset()) return;
        _ox = _scroller.CurrX; _oy = _scroller.CurrY;
        Clamp(); Moved(); ShowThumb();
        PostInvalidateOnAnimation();
    }

    // ------------------------------------------------------------------ text selection

    private void LoadChars(int page)
    {
        if (_chars.ContainsKey(page) || !_charsLoading.Add(page) || _path is null) return;
        var (token, path, pwd) = (_loadToken, _path, _password);
        Task.Run(() =>
        {
            List<PageCharLine> lines = [];
            try { lines = PdfTextRegions.ReadPageChars(path, page, pwd); }
            catch (Exception ex) { Android.Util.Log.Warn("PBJVIEW", $"text p{page}: {ex.Message}"); }
            Post(() =>
            {
                if (token != _loadToken) return;
                _charsLoading.Remove(page);
                _chars[page] = lines;
                if (_holdAt is { } at && HitPage(at) == page - 1) SelectWord(page);
            });
        });
    }

    private void SelectWord(int page)
    {
        if (_holdAt is not { } at) return;
        _holdAt = null;
        PerformHapticFeedback(FeedbackConstants.LongPress);
        var lines = _chars[page];
        if (NearestChar(page, lines, at, 16 * _dp) is not { } hit)
        {
            ClearSelection();
            Owner?.RaisePageHeld(page, ToPdf(page - 1, at.X, at.Y));
            return;
        }
        var (from, to) = WordAt(lines, hit);
        _selPage = page; _anchor = from; _focus = to; _wordStart = from; _wordEnd = to;
        // still holding: the same finger can go on to extend the selection
        if (_touching && !_multi) { _drag = Drag.Extend; _moved = false; }
        else RaiseSelection();
        Invalidate();
    }

    private static ((int, int) From, (int, int) To) WordAt(List<PageCharLine> lines, (int Line, int Char) at)
    {
        var text = lines[at.Line].Text;
        int a = at.Char, b = at.Char;
        while (a > 0 && !char.IsWhiteSpace(text[a - 1])) a--;
        while (b < text.Length - 1 && !char.IsWhiteSpace(text[b + 1])) b++;
        return ((at.Line, a), (at.Line, b));
    }

    /// <summary>The character closest to a content point, if within reach (screen pixels).</summary>
    private (int Line, int Char)? NearestChar(int page, List<PageCharLine> lines, PointF c, float reach)
    {
        var i = page - 1;
        var p = ToPdf(i, c.X, c.Y);
        var limit = reach / _scale * (float)KcsPdfSigner.Core.PreviewGeometry.RotatedSize(_pages[i]).Width / _slot[i].Width();
        (int, int)? best = null;
        var bestDistance = float.MaxValue;
        for (var l = 0; l < lines.Count; l++)
        {
            var boxes = lines[l].Boxes;
            for (var k = 0; k < boxes.Count && k < lines[l].Text.Length; k++)
            {
                if (boxes[k] is not { } b || char.IsWhiteSpace(lines[l].Text[k])) continue;
                var dx = Math.Max(0, Math.Max(b.Left - p.X, p.X - b.Left - b.Width));
                var dy = Math.Max(0, Math.Max(b.Bottom - p.Y, p.Y - b.Bottom - b.Height));
                var d = dx * dx + 6 * dy * dy; // stay on the line under the finger
                if (d < bestDistance) { bestDistance = d; best = (l, k); }
            }
        }
        return bestDistance <= limit * limit ? best : null;
    }

    private void ExtendTo(PointF content)
    {
        if (_selPage <= 0 || !_chars.TryGetValue(_selPage, out var lines)) return;
        if (NearestChar(_selPage, lines, Inside(_selPage - 1, content), 1e6f) is not { } hit) return;
        if (_wordStart is { } ws && _wordEnd is { } we)
        {
            // began as a whole word: keep that word, and grow by whole words
            var (from, to) = WordAt(lines, hit);
            if (Compare(hit, ws) < 0) { _anchor = we; _focus = from; }
            else { _anchor = ws; _focus = Compare(to, we) > 0 ? to : we; }
        }
        else _focus = hit;
        Invalidate();
    }

    private static int Compare((int Line, int Char) a, (int Line, int Char) b) => a.Line != b.Line ? a.Line.CompareTo(b.Line) : a.Char.CompareTo(b.Char);

    private ((int Line, int Char) First, (int Line, int Char) Last) Ordered() =>
        Compare(_anchor, _focus) <= 0 ? (_anchor, _focus) : (_focus, _anchor);

    private (List<System.Drawing.RectangleF> Boxes, string Text) SelectedText()
    {
        var boxes = new List<System.Drawing.RectangleF>();
        var text = new System.Text.StringBuilder();
        if (_selPage <= 0 || !_chars.TryGetValue(_selPage, out var lines)) return (boxes, "");
        var (first, last) = Ordered();
        for (var l = first.Line; l <= last.Line && l < lines.Count; l++)
        {
            var line = lines[l];
            var a = l == first.Line ? first.Char : 0;
            var b = Math.Min(l == last.Line ? last.Char : line.Text.Length - 1, line.Text.Length - 1);
            if (b < a) continue;
            if (text.Length > 0) text.Append('\n');
            text.Append(line.Text.AsSpan(a, b - a + 1).TrimEnd());
            System.Drawing.RectangleF? union = null;
            for (var k = a; k <= b && k < line.Boxes.Count; k++)
            {
                if (line.Boxes[k] is not { } x || char.IsWhiteSpace(line.Text[k])) continue;
                var r = new System.Drawing.RectangleF(x.Left, x.Bottom, x.Width, x.Height);
                union = union is { } u ? System.Drawing.RectangleF.Union(u, r) : r;
            }
            if (union is { } done) boxes.Add(done);
        }
        return (boxes, text.ToString());
    }

    private void RaiseSelection()
    {
        var (boxes, text) = SelectedText();
        if (boxes.Count == 0) { ClearSelection(); return; }
        Owner?.RaiseTextSelected(_selPage, boxes, text);
    }

    public void ClearSelection()
    {
        _holdAt = null;
        if (_selPage == 0) return;
        _selPage = 0;
        Invalidate();
        Owner?.RaiseTextSelected(0, [], "");
    }

    /// <summary>Screen positions of the two handles.</summary>
    private (PointF Start, PointF End)? SelectionEnds()
    {
        var (boxes, _) = SelectedText();
        if (boxes.Count == 0) return null;
        if (ToContent(_selPage - 1, boxes[0].Left, boxes[0].Top, boxes[0].Width, boxes[0].Height) is not { } a) return null;
        if (ToContent(_selPage - 1, boxes[^1].Left, boxes[^1].Top, boxes[^1].Width, boxes[^1].Height) is not { } b) return null;
        return (new PointF(a.Left * _scale + _ox - 7 * _dp, a.Bottom * _scale + _oy + 9 * _dp),
                new PointF(b.Right * _scale + _ox + 7 * _dp, b.Bottom * _scale + _oy + 9 * _dp));
    }

    private void DrawSelection(Canvas canvas)
    {
        if (_selPage <= 0 || _selPage > _slot.Length) return;
        foreach (var b in SelectedText().Boxes)
            if (ToContent(_selPage - 1, b.Left, b.Top, b.Width, b.Height) is { } r) canvas.DrawRect(r, _select);
        if (_mode != PdfCanvasMode.Pan || SelectionEnds() is not (var start, var end)) return;
        var saved = canvas.Save();
        canvas.Scale(1 / _scale, 1 / _scale); canvas.Translate(-_ox, -_oy); // back to screen units
        Teardrop(canvas, start, left: true);
        Teardrop(canvas, end, left: false);
        canvas.RestoreToCount(saved);
    }

    private void Teardrop(Canvas canvas, PointF at, bool left)
    {
        var r = 9 * _dp;
        canvas.DrawCircle(at.X, at.Y, r, _handle);
        if (left) canvas.DrawRect(at.X, at.Y - r, at.X + r, at.Y, _handle);
        else canvas.DrawRect(at.X - r, at.Y - r, at.X, at.Y, _handle);
    }

    // ------------------------------------------------------------------ drawing in progress

    private void DrawStroke(Canvas canvas)
    {
        if (_stroke.Count < 2) return;
        _line.SetStyle(Paint.Style.Stroke); _line.StrokeCap = Paint.Cap.Round; _line.StrokeJoin = Paint.Join.Round;
        if (_drag == Drag.Area)
        {
            var (a, b) = (_stroke[0], _stroke[1]);
            var r = new RectF(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));
            _line.Color = _handle.Color; _line.StrokeWidth = 2 * _dp / _scale;
            canvas.DrawRect(r, _select);
            canvas.DrawRect(r, _line);
            return;
        }
        using var path = new Path();
        path.MoveTo(_stroke[0].X, _stroke[0].Y);
        foreach (var p in _stroke.Skip(1)) path.LineTo(p.X, p.Y);
        _line.Color = Color.Argb(255, 20, 60, 200);
        _line.StrokeWidth = InkWidth * _slot[_drawPage].Width() / (float)KcsPdfSigner.Core.PreviewGeometry.RotatedSize(_pages[_drawPage]).Width;
        canvas.DrawPath(path, _line);
    }

    internal const float InkWidth = 2f;

    // ------------------------------------------------------------------ dragging a page in the grid

    private void FindDrop()
    {
        var c = FromScreen(_finger.X, _finger.Y);
        var first = PageAt(c.Y);
        _dropBefore = Math.Min(first + _columns, _slot.Length);
        for (var i = first; i < Math.Min(first + _columns, _slot.Length); i++)
            if (c.X < _slot[i].CenterX()) { _dropBefore = i; break; }
    }

    private void DrawPageDrag(Canvas canvas)
    {
        if (_dragPage < 0 || _dragPage >= _slot.Length) return;
        if (_dropBefore >= 0)
        {
            var gap = 6 * _dp;
            var atEnd = _dropBefore >= _slot.Length || (_dropBefore % _columns == 0 && _dropBefore > 0 && FromScreen(_finger.X, _finger.Y).Y < _slot[_dropBefore].Top);
            var s = _slot[atEnd ? _dropBefore - 1 : _dropBefore];
            var x = atEnd ? s.Right + gap : s.Left - gap;
            _line.SetStyle(Paint.Style.Stroke); _line.Color = _handle.Color; _line.StrokeWidth = 4 * _dp;
            canvas.DrawLine(x, s.Top, x, s.Bottom, _line);
        }
        var c = FromScreen(_finger.X, _finger.Y);
        var (w, h) = (_slot[_dragPage].Width(), _slot[_dragPage].Height());
        DrawPage(canvas, _dragPage, new RectF(c.X - w / 2, c.Y - h * .6f, c.X + w / 2, c.Y + h * .4f));
    }

    // ------------------------------------------------------------------ quick-scroll thumb

    private float ThumbHeight => 44 * _dp;

    private void ShowThumb()
    {
        if (_contentHeight * _scale < Height * 2.5f) return; // short document: not needed
        _thumbShown = true;
        RemoveCallbacks(_hideThumb);
        PostDelayed(_hideThumb, 1400);
        Invalidate();
    }

    private RectF ThumbArea()
    {
        var room = Height - _topInset - _bottomInset;
        var f = (_topInset - _oy) / Math.Max(1, _contentHeight * _scale - room);
        var y = _topInset + Math.Clamp(f, 0, 1) * (room - ThumbHeight);
        return new RectF(Width - 52 * _dp, y, Width, y + ThumbHeight);
    }

    private void DrawThumb(Canvas canvas)
    {
        if (!_thumbShown) return;
        var a = ThumbArea();
        _fill.Color = Color.Argb(235, 28, 28, 28);
        canvas.DrawRoundRect(new RectF(a.Left, a.Top, a.Right + 22 * _dp, a.Bottom), 22 * _dp, 22 * _dp, _fill);
        _line.SetStyle(Paint.Style.Stroke); _line.Color = Color.Argb(120, 255, 255, 255); _line.StrokeWidth = _dp;
        canvas.DrawRoundRect(new RectF(a.Left, a.Top, a.Right + 22 * _dp, a.Bottom), 22 * _dp, 22 * _dp, _line);
        _text.Color = Color.White; _text.TextSize = 14 * _dp;
        canvas.DrawText($"{_current}", a.CenterX() + 2 * _dp, a.CenterY() + 5 * _dp, _text);
    }
}
