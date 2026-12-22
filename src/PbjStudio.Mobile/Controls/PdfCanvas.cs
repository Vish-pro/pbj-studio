using System.Drawing;
using PointF = System.Drawing.PointF;

namespace PbjStudio.Mobile.Controls;

/// <summary>What one finger does. Two fingers always pan and zoom.</summary>
public enum PdfCanvasMode { Pan, MarkText, DrawArea, Ink, Place }

public enum PdfMarkStyle { Fill, Underline, Strike, Frame, Ink }

/// <summary>A rectangle on a page, in unrotated PDF user-space points (origin bottom-left).</summary>
public readonly record struct PdfHit(int Page, float Left, float Bottom, float Width, float Height);

/// <summary>Something drawn over a page before (or instead of) being saved into the PDF.</summary>
public sealed record PdfMark(int Page, PdfMarkStyle Style, uint Argb, IReadOnlyList<RectangleF> Boxes, IReadOnlyList<PointF>? Points = null, float LineWidth = 1.5f);

/// <summary>
/// One native view that shows every page of a PDF: scrolling, pinch zoom, text selection, drawing and
/// the page grid. The work is in Platforms/Android/PdfCanvasView.cs; this is the C# side the pages use.
/// </summary>
public class PdfCanvas : View
{
    private PdfCanvasMode _mode;
    private bool _grid, _night;
    private IReadOnlyCollection<int> _selectedPages = Array.Empty<int>();
    private IReadOnlyList<PdfHit> _searchHits = Array.Empty<PdfHit>();
    private IReadOnlyList<PdfMark> _marks = Array.Empty<PdfMark>();
    private int _currentHit = -1;
    private double _topInset, _bottomInset;
    private int _nextPending;

    public string? Path { get; private set; }
    public string? Password { get; private set; }
    public int CurrentPage { get; internal set; } = 1;

    public PdfCanvasMode Mode { get => _mode; set { _mode = value; Handler?.UpdateValue(nameof(Mode)); } }
    /// <summary>Pages as a grid (tap to select, hold and drag to move) instead of one long column.</summary>
    public bool GridMode { get => _grid; set { _grid = value; Handler?.UpdateValue(nameof(GridMode)); } }
    /// <summary>White text on black pages, for reading at night. Only the display changes.</summary>
    public bool Night { get => _night; set { _night = value; Handler?.UpdateValue(nameof(Night)); } }
    public IReadOnlyCollection<int> SelectedPages { get => _selectedPages; set { _selectedPages = value.ToArray(); Handler?.UpdateValue(nameof(SelectedPages)); } }
    public IReadOnlyList<PdfHit> SearchHits { get => _searchHits; set { _searchHits = value; Handler?.UpdateValue(nameof(SearchHits)); } }
    public int CurrentHit { get => _currentHit; set { _currentHit = value; Handler?.UpdateValue(nameof(CurrentHit)); } }
    /// <summary>Marks waiting for a decision, for example areas to redact.</summary>
    public IReadOnlyList<PdfMark> Marks { get => _marks; set { _marks = value.ToArray(); Handler?.UpdateValue(nameof(Marks)); } }
    /// <summary>Room (device-independent units) kept free above and below the pages for the bars.</summary>
    public double TopInset { get => _topInset; set { if (_topInset == value) return; _topInset = value; Handler?.UpdateValue(nameof(TopInset)); } }
    public double BottomInset { get => _bottomInset; set { if (_bottomInset == value) return; _bottomInset = value; Handler?.UpdateValue(nameof(BottomInset)); } }

    /// <summary>A tap: page and PDF point. Page 0 means outside every page.</summary>
    public event Action<int, PointF>? PageTapped;
    /// <summary>Hold on a spot without text.</summary>
    public event Action<int, PointF>? PageHeld;
    public event Action<int>? CurrentPageChanged;
    /// <summary>Page, one box per selected line, and the text. Page 0 means the selection was cleared.</summary>
    public event Action<int, IReadOnlyList<RectangleF>, string>? TextSelected;
    public event Action<int, RectangleF>? AreaDrawn;
    public event Action<int, IReadOnlyList<PointF>>? InkDrawn;
    /// <summary>Page dragged in the grid: page number, and the page it now goes before (count + 1 = last).</summary>
    public event Action<int, int>? PageDragged;
    public event Action<string>? LoadFailed;

    public void Load(string path, string? password)
    {
        Path = path; Password = password;
        Handler?.Invoke(nameof(Load), null);
    }

    /// <summary>Re-reads the file after an edit, keeping zoom and position.</summary>
    public void Reload(string? password)
    {
        Password = password;
        Handler?.Invoke(nameof(Reload), null);
    }

    public void GoToPage(int page) => Handler?.Invoke(nameof(GoToPage), page);
    public void ShowHit(PdfHit hit) => Handler?.Invoke(nameof(ShowHit), hit);
    public void ClearSelection() => Handler?.Invoke(nameof(ClearSelection), null);

    /// <summary>Draws a mark at once while the PDF is being saved; ends with <see cref="EndPending"/>.</summary>
    public int BeginPending(PdfMark mark)
    {
        var id = ++_nextPending;
        Handler?.Invoke(nameof(BeginPending), (id, mark));
        return id;
    }

    /// <summary>saved: keep the mark until the page is redrawn from the file. Otherwise drop it now.</summary>
    public void EndPending(int id, bool saved) => Handler?.Invoke(nameof(EndPending), (id, saved));

    internal void RaisePageTapped(int page, PointF pt) => PageTapped?.Invoke(page, pt);
    internal void RaisePageHeld(int page, PointF pt) => PageHeld?.Invoke(page, pt);
    internal void RaiseAreaDrawn(int page, RectangleF r) => AreaDrawn?.Invoke(page, r);
    internal void RaiseInkDrawn(int page, IReadOnlyList<PointF> p) => InkDrawn?.Invoke(page, p);
    internal void RaisePageDragged(int page, int before) => PageDragged?.Invoke(page, before);
    internal void RaiseLoadFailed(string message) => LoadFailed?.Invoke(message);
    internal void RaiseTextSelected(int page, IReadOnlyList<RectangleF> boxes, string text) => TextSelected?.Invoke(page, boxes, text);
    internal void RaiseCurrentPageChanged(int page) { CurrentPage = page; CurrentPageChanged?.Invoke(page); }
}
