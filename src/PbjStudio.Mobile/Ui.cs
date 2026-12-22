namespace PbjStudio.Mobile;

/// <summary>Shared look: black background, white lines, one tap style.</summary>
public static class Ui
{
    public static readonly Color Panel = Color.FromRgb(0x16, 0x16, 0x16);
    public static readonly Color Raised = Color.FromRgb(0x26, 0x26, 0x26);
    public static readonly Color Soft = Color.FromRgb(0xA8, 0xA8, 0xA8);

    public static void HideKeyboard()
    {
#if ANDROID
        if (Platform.CurrentActivity?.Window is { } w) new AndroidX.Core.View.SoftwareKeyboardControllerCompat(w.DecorView).Hide();
#endif
    }

    public static T OnTap<T>(this T view, Func<Task> action) where T : View
    {
        var tap = new TapGestureRecognizer();
        tap.Tapped += async (_, _) =>
        {
            _ = Flash(view);
            await action();
        };
        view.GestureRecognizers.Add(tap);
        return view;
    }

    private static async Task Flash(View v)
    {
        var was = v.Opacity;
        v.Opacity = was * .45;
        await v.FadeToAsync(was, 180);
    }

    /// <summary>An icon on its own, 48 units square so it is easy to hit.</summary>
    public static ContentView IconButton(string icon, string says, Func<Task> action, double size = 21)
    {
        var path = Icons.Make(icon, Colors.White, size);
        path.VerticalOptions = LayoutOptions.Center;
        if (icon == "More") path.Fill = Brush.White;
        var v = new ContentView { Content = path, WidthRequest = 46, HeightRequest = 48, BackgroundColor = Colors.Transparent };
        SemanticProperties.SetDescription(v, says);
        return v.OnTap(action);
    }

    /// <summary>An icon with its name underneath, for the bars and the tools panel.</summary>
    public static Border Tile(string text, string icon, Func<Task> action, double width = 66)
    {
        var tile = new Border
        {
            Content = new VerticalStackLayout
            {
                Spacing = 5, VerticalOptions = LayoutOptions.Center,
                Children = { Icons.Make(icon, Colors.White, 21), new Label { Text = text, TextColor = Colors.White, FontSize = 11, HorizontalTextAlignment = TextAlignment.Center, LineBreakMode = LineBreakMode.NoWrap } },
            },
            WidthRequest = width, HeightRequest = 58, Padding = new Thickness(2, 6), StrokeThickness = 0, BackgroundColor = Colors.Transparent,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 10 },
        };
        SemanticProperties.SetDescription(tile, text);
        return tile.OnTap(action);
    }

    /// <summary>Chosen tiles turn white with black drawing.</summary>
    public static void SetOn(Border tile, bool on)
    {
        tile.BackgroundColor = on ? Colors.White : Colors.Transparent;
        if (tile.Content is not VerticalStackLayout v) return;
        ((Microsoft.Maui.Controls.Shapes.Path)v.Children[0]).Stroke = on ? Colors.Black : Colors.White;
        ((Label)v.Children[1]).TextColor = on ? Colors.Black : Colors.White;
    }

    public static Button Solid(string text) => new() { Text = text, BackgroundColor = Colors.White, TextColor = Colors.Black, CornerRadius = 10, HeightRequest = 48, FontSize = 15 };
    public static Button Outline(string text) => new() { Text = text, BackgroundColor = Colors.Transparent, TextColor = Colors.White, BorderColor = Color.FromRgb(0x70, 0x70, 0x70), BorderWidth = 1, CornerRadius = 10, HeightRequest = 48, FontSize = 15 };
}
