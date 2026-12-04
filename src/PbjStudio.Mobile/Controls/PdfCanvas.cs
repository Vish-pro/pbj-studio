using System.Drawing;
using PointF = System.Drawing.PointF;

namespace PbjStudio.Mobile.Controls;

public enum PdfCanvasMode { Pan, DrawArea }

/// <summary>A highlighted rectangle on a page, in unrotated PDF user-space points (origin bottom-left).</summary>
public readonly record struct PdfHit(int Page, float Left, float Bottom, float Width, float Height);

/// <summary>
/// One native view that shows every page of a PDF in a vertical scroll. Pages are rendered lazily
/// by a single background worker. The heavy lifting is in Platforms/Android/PdfCanvasView.cs.
/// </summary>
public class PdfCanvas : View
{
    private PdfCanvasMode _mode;
    private IReadOnlyCollection<int> _selectedPages = Array.Empty<int>();
    private IReadOnlyList<PdfHit> _searchHits = Array.Empty<PdfHit>();

    public string? Path { get; private set; }
    public string? Password { get; private set; }
    public int CurrentPage { get; internal set; } = 1;

    public PdfCanvasMode Mode
    {
        get => _mode;
        set { _mode = value; Handler?.UpdateValue(nameof(Mode)); }
    }

    /// <summary>1-based page numbers drawn with a selection frame.</summary>
    public IReadOnlyCollection<int> SelectedPages
    {
        get => _selectedPages;
        set { _selectedPages = value ?? Array.Empty<int>(); Handler?.UpdateValue(nameof(SelectedPages)); }
    }

    public IReadOnlyList<PdfHit> SearchHits
    {
        get => _searchHits;
        set { _searchHits = value ?? Array.Empty<PdfHit>(); Handler?.UpdateValue(nameof(SearchHits)); }
    }

    /// <summary>A tap on a page; the point is in unrotated PDF user space.</summary>
    public event Action<int, PointF>? PageTapped;
    public event Action<int>? CurrentPageChanged;
    /// <summary>Page, one box per selected line (PDF user space), and the selected text.</summary>
    public event Action<int, IReadOnlyList<RectangleF>, string>? TextSelected;
    /// <summary>Page and the drawn rectangle in PDF user space (X = left, Y = bottom).</summary>
    public event Action<int, RectangleF>? AreaDrawn;

    public void Load(string path, string? password)
    {
        Path = path;
        Password = password;
        Handler?.Invoke(nameof(Load), null);
    }

    /// <summary>Re-reads the file (after an edit), keeping zoom and position.</summary>
    public void Reload() => Handler?.Invoke(nameof(Reload), null);

    public void GoToPage(int page) => Handler?.Invoke(nameof(GoToPage), page);

    internal void RaisePageTapped(int page, PointF pt) => PageTapped?.Invoke(page, pt);
    internal void RaiseAreaDrawn(int page, RectangleF r) => AreaDrawn?.Invoke(page, r);
    internal void RaiseTextSelected(int page, IReadOnlyList<RectangleF> boxes, string text) => TextSelected?.Invoke(page, boxes, text);
    internal void RaiseCurrentPageChanged(int page)
    {
        if (page == CurrentPage) return;
        CurrentPage = page;
        CurrentPageChanged?.Invoke(page);
    }
}
