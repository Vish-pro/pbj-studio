namespace PbjStudio.Mobile;

/// <summary>A page that can ask inside itself (a box above its bottom bar) instead of opening a new screen.</summary>
public interface IInlineAsk
{
    Task<string?> AskInlineAsync(string title, string message, string accept, bool password, bool numeric);
}

/// <summary>Black-and-white text question. Android's own prompt drew white text on white.</summary>
public static class Ask
{
    public static Task<string?> TextAsync(Page owner, string title, string message, string accept, bool password = false, bool numeric = false)
    {
        if (owner is IInlineAsk inline) return inline.AskInlineAsync(title, message, accept, password, numeric);
        var done = new TaskCompletionSource<string?>();
        var entry = new Entry
        {
            IsPassword = password, TextColor = Colors.White, BackgroundColor = Color.FromRgb(0x22, 0x22, 0x22),
            PlaceholderColor = Color.FromRgba(255, 255, 255, 120), Placeholder = password ? "Password" : "Type here",
            FontSize = 18, HeightRequest = 52,
        };
        ContentPage? page = null;
        var closing = false;
        async void Finish(string? value)
        {
            if (closing) return;
            closing = true;
            await owner.Navigation.PopModalAsync(); // close first, so a next question can open safely
            done.TrySetResult(value);
        }
        var ok = new Button { Text = accept, BackgroundColor = Colors.White, TextColor = Colors.Black, CornerRadius = 0 };
        var cancel = new Button { Text = "Cancel", BackgroundColor = Colors.Black, TextColor = Colors.White, BorderColor = Colors.White, BorderWidth = 1, CornerRadius = 0 };
        ok.Clicked += (_, _) => Finish(entry.Text ?? "");
        cancel.Clicked += (_, _) => Finish(null);
        entry.Completed += (_, _) => Finish(entry.Text ?? "");
        page = new ContentPage
        {
            BackgroundColor = Colors.Black,
            Content = new VerticalStackLayout
            {
                Padding = 24, Spacing = 16,
                Children =
                {
                    new Label { Text = title, TextColor = Colors.White, FontSize = 22, FontAttributes = FontAttributes.Bold },
                    new Label { Text = message, TextColor = Colors.White, FontSize = 16 },
                    entry,
                    new Grid { ColumnDefinitions = [new ColumnDefinition(), new ColumnDefinition()], ColumnSpacing = 12, Children = { cancel, ok } },
                },
            },
        };
        Grid.SetColumn(ok, 1);
        page.Appearing += (_, _) => entry.Focus();
        owner.Navigation.PushModalAsync(page);
        return done.Task;
    }
}
