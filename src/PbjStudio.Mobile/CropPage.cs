using KcsPdfSigner.Core.Scanning;

namespace PbjStudio.Mobile;

/// <summary>Drag the four corners onto the corners of the page. Corners are shares (0 to 1) of the picture.</summary>
public sealed class CropPage : ContentPage, IDrawable
{
    private readonly TaskCompletionSource<PageQuad?> _result = new();
    private readonly GraphicsView _overlay = new();
    private readonly PointD[] _corners;
    private double _width = 1, _height = 1;
    private int _held = -1;

    /// <summary>The corners chosen, or null when the user went back.</summary>
    public Task<PageQuad?> Result => _result.Task;

    public CropPage(string file, PageQuad start)
    {
        BackgroundColor = Colors.Black;
        SafeAreaEdges = SafeAreaEdges.All;
        _corners = start.Corners;
#if ANDROID
        var bounds = new Android.Graphics.BitmapFactory.Options { InJustDecodeBounds = true };
        Android.Graphics.BitmapFactory.DecodeFile(file, bounds);
        _width = Math.Max(1, bounds.OutWidth);
        _height = Math.Max(1, bounds.OutHeight);
#endif
        _overlay.Drawable = this;
        _overlay.StartInteraction += (_, e) => Grab(e.Touches[0]);
        _overlay.DragInteraction += (_, e) => Pull(e.Touches[0]);
        _overlay.EndInteraction += (_, _) => { _held = -1; _overlay.Invalidate(); };

        var picture = new Grid { Children = { new Image { Source = ImageSource.FromFile(file), Aspect = Aspect.AspectFit, Margin = Edge }, _overlay } };

        var cancel = Ui.Outline("Cancel");
        var whole = Ui.Outline("Whole photo");
        var done = Ui.Solid("Done");
        cancel.Clicked += async (_, _) => await CloseAsync(null);
        done.Clicked += async (_, _) => await CloseAsync(new PageQuad(_corners[0], _corners[1], _corners[2], _corners[3]));
        whole.Clicked += (_, _) =>
        {
            _corners[0] = new(0, 0); _corners[1] = new(1, 0); _corners[2] = new(1, 1); _corners[3] = new(0, 1);
            _overlay.Invalidate();
        };
        var buttons = new Grid { ColumnDefinitions = [new(), new(), new()], ColumnSpacing = 8, Padding = new Thickness(12, 8), BackgroundColor = Ui.Panel };
        buttons.Add(cancel, 0); buttons.Add(whole, 1); buttons.Add(done, 2);

        var page = new Grid { RowDefinitions = [new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto)] };
        page.Add(new Label { Text = "Drag the dots to the corners of the page", TextColor = Colors.White, FontSize = 15, HorizontalTextAlignment = TextAlignment.Center, Padding = 12 }, 0, 0);
        page.Add(picture, 0, 1);
        page.Add(buttons, 0, 2);
        Content = page;
    }

    // Room around the picture, so a dot on its very edge can still be touched.
    private const float Edge = 24;

    private async Task CloseAsync(PageQuad? quad)
    {
        if (_result.Task.IsCompleted) return;
        _result.SetResult(quad);
        await Navigation.PopModalAsync();
    }

    protected override bool OnBackButtonPressed()
    {
        _ = CloseAsync(null);
        return true;
    }

    /// <summary>Where the picture is drawn inside the view.</summary>
    private RectF Fit(double viewWidth, double viewHeight)
    {
        var w = Math.Max(1, viewWidth - 2 * Edge);
        var h = Math.Max(1, viewHeight - 2 * Edge);
        var scale = Math.Min(w / _width, h / _height);
        return new RectF((float)((viewWidth - _width * scale) / 2), (float)((viewHeight - _height * scale) / 2), (float)(_width * scale), (float)(_height * scale));
    }

    private PointF Screen(PointD p, RectF box) => new(box.X + (float)p.X * box.Width, box.Y + (float)p.Y * box.Height);

    private void Grab(PointF touch)
    {
        var box = Fit(_overlay.Width, _overlay.Height);
        _held = Enumerable.Range(0, 4).MinBy(i => Screen(_corners[i], box).Distance(touch));
        if (Screen(_corners[_held], box).Distance(touch) > 60) _held = -1;
    }

    private void Pull(PointF touch)
    {
        if (_held < 0) return;
        var box = Fit(_overlay.Width, _overlay.Height);
        _corners[_held] = new(Math.Clamp((touch.X - box.X) / box.Width, 0, 1), Math.Clamp((touch.Y - box.Y) / box.Height, 0, 1));
        _overlay.Invalidate();
    }

    public void Draw(ICanvas canvas, RectF view)
    {
        var box = Fit(view.Width, view.Height);
        var points = _corners.Select(p => Screen(p, box)).ToArray();
        var outline = new PathF();
        outline.MoveTo(points[0]);
        for (var i = 1; i < 4; i++) outline.LineTo(points[i]);
        outline.Close();
        canvas.StrokeColor = Colors.Black;
        canvas.StrokeSize = 5;
        canvas.DrawPath(outline);
        canvas.StrokeColor = Colors.White;
        canvas.StrokeSize = 2;
        canvas.DrawPath(outline);
        for (var i = 0; i < 4; i++)
        {
            canvas.FillColor = i == _held ? Color.FromRgba(255, 255, 255, 90) : Colors.White;
            canvas.FillCircle(points[i], i == _held ? 22 : 12);
            canvas.StrokeColor = Colors.Black;
            canvas.StrokeSize = 2;
            canvas.DrawCircle(points[i], i == _held ? 22 : 12);
        }
    }
}
