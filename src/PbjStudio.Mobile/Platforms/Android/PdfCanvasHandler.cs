using Microsoft.Maui.Handlers;
using Microsoft.Maui.Platform;
using PbjStudio.Mobile.Controls;

namespace PbjStudio.Mobile;

public class PdfCanvasHandler : ViewHandler<PdfCanvas, PdfCanvasView>
{
    public static readonly IPropertyMapper<PdfCanvas, PdfCanvasHandler> PropertyMapper =
        new PropertyMapper<PdfCanvas, PdfCanvasHandler>(ViewHandler.ViewMapper)
        {
            [nameof(PdfCanvas.Mode)] = (h, v) => h.PlatformView.Mode = v.Mode,
            [nameof(PdfCanvas.GridMode)] = (h, v) => h.PlatformView.GridMode = v.GridMode,
            [nameof(PdfCanvas.Night)] = (h, v) => h.PlatformView.Night = v.Night,
            [nameof(PdfCanvas.SelectedPages)] = (h, v) => h.PlatformView.SelectedPages = v.SelectedPages,
            [nameof(PdfCanvas.SearchHits)] = (h, v) => h.PlatformView.SearchHits = v.SearchHits,
            [nameof(PdfCanvas.CurrentHit)] = (h, v) => h.PlatformView.CurrentHit = v.CurrentHit,
            [nameof(PdfCanvas.Marks)] = (h, v) => h.PlatformView.Marks = v.Marks,
            [nameof(PdfCanvas.TopInset)] = MapInsets,
            [nameof(PdfCanvas.BottomInset)] = MapInsets,
        };

    public static readonly CommandMapper<PdfCanvas, PdfCanvasHandler> CommandMapper =
        new(ViewCommandMapper)
        {
            [nameof(PdfCanvas.Load)] = (h, v, _) => h.PlatformView.Load(v.Path!, v.Password),
            [nameof(PdfCanvas.Reload)] = (h, v, _) => h.PlatformView.Reload(v.Password),
            [nameof(PdfCanvas.GoToPage)] = (h, v, a) => { if (a is int n) h.PlatformView.GoToPage(n); },
            [nameof(PdfCanvas.ShowHit)] = (h, v, a) => { if (a is PdfHit hit) h.PlatformView.ShowHit(hit); },
            [nameof(PdfCanvas.ClearSelection)] = (h, v, _) => h.PlatformView.ClearSelection(),
            [nameof(PdfCanvas.BeginPending)] = (h, v, a) => { if (a is ValueTuple<int, PdfMark> t) h.PlatformView.BeginPending(t.Item1, t.Item2); },
            [nameof(PdfCanvas.EndPending)] = (h, v, a) => { if (a is ValueTuple<int, bool> t) h.PlatformView.EndPending(t.Item1, t.Item2); },
        };

    public PdfCanvasHandler() : base(PropertyMapper, CommandMapper) { }

    private static void MapInsets(PdfCanvasHandler h, PdfCanvas v) =>
        h.PlatformView.SetInsets(h.Context.ToPixels(v.TopInset), h.Context.ToPixels(v.BottomInset));

    protected override PdfCanvasView CreatePlatformView() => new(Context);

    protected override void ConnectHandler(PdfCanvasView view)
    {
        base.ConnectHandler(view);
        view.Owner = VirtualView;
        if (VirtualView.Path is { } p) view.Load(p, VirtualView.Password);
    }

    protected override void DisconnectHandler(PdfCanvasView view)
    {
        view.Owner = null;
        view.Release();
        base.DisconnectHandler(view);
    }
}
