using Microsoft.Maui.Handlers;
using PbjStudio.Mobile.Controls;

namespace PbjStudio.Mobile;

public class PdfCanvasHandler : ViewHandler<PdfCanvas, PdfCanvasView>
{
    public static readonly IPropertyMapper<PdfCanvas, PdfCanvasHandler> PropertyMapper =
        new PropertyMapper<PdfCanvas, PdfCanvasHandler>(ViewHandler.ViewMapper)
        {
            [nameof(PdfCanvas.Mode)] = (h, v) => h.PlatformView.Mode = v.Mode,
            [nameof(PdfCanvas.SelectedPages)] = (h, v) => h.PlatformView.SelectedPages = v.SelectedPages,
            [nameof(PdfCanvas.SearchHits)] = (h, v) => h.PlatformView.SearchHits = v.SearchHits,
        };

    public static readonly CommandMapper<PdfCanvas, PdfCanvasHandler> CommandMapper =
        new(ViewCommandMapper)
        {
            [nameof(PdfCanvas.Load)] = (h, v, _) => h.PlatformView.Load(v.Path!, v.Password),
            [nameof(PdfCanvas.Reload)] = (h, v, _) => h.PlatformView.Reload(),
            [nameof(PdfCanvas.GoToPage)] = (h, v, a) => { if (a is int n) h.PlatformView.GoToPage(n); },
        };

    public PdfCanvasHandler() : base(PropertyMapper, CommandMapper) { }

    protected override PdfCanvasView CreatePlatformView() => new(Context);

    protected override void ConnectHandler(PdfCanvasView view)
    {
        base.ConnectHandler(view);
        view.PageTapped += OnTapped;
        view.AreaDrawn += OnArea;
        view.TextSelected += OnText;
        view.CurrentPageChanged += OnCurrent;
        view.Mode = VirtualView.Mode;
        view.SelectedPages = VirtualView.SelectedPages;
        view.SearchHits = VirtualView.SearchHits;
        if (VirtualView.Path is { } p) view.Load(p, VirtualView.Password);
    }

    protected override void DisconnectHandler(PdfCanvasView view)
    {
        view.PageTapped -= OnTapped;
        view.AreaDrawn -= OnArea;
        view.TextSelected -= OnText;
        view.CurrentPageChanged -= OnCurrent;
        view.Release();
        base.DisconnectHandler(view);
    }

    private void OnTapped(int page, System.Drawing.PointF pt) => VirtualView?.RaisePageTapped(page, pt);
    private void OnArea(int page, System.Drawing.RectangleF r) => VirtualView?.RaiseAreaDrawn(page, r);
    private void OnText(int page, IReadOnlyList<System.Drawing.RectangleF> b, string t) => VirtualView?.RaiseTextSelected(page, b, t);
    private void OnCurrent(int page) => VirtualView?.RaiseCurrentPageChanged(page);
}
