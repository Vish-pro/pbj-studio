using KcsPdfSigner.Core;
using KcsPdfSigner.Core.Documents;

namespace PbjStudio.Mobile;

/// <summary>Shows every page of a PDF, one under the other, rendered with PDFium. Search, share and Multi-Sign in the toolbar.</summary>
public sealed class ViewerPage : ContentPage
{
    private readonly string _path;
    private string? _password;
    private readonly VerticalStackLayout _pages = new() { Spacing = 8, Padding = new Thickness(8) };
    private readonly Label _status = new() { TextColor = Colors.White, Margin = new Thickness(12, 6) };
    private bool _loaded;

    public ViewerPage(string path)
    {
        _path = path;
        Title = Path.GetFileName(path);
        BackgroundColor = Colors.Black;
        var grid = new Grid { RowDefinitions = [new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Star)] };
        grid.Add(_status, 0, 0);
        grid.Add(new ScrollView { Content = _pages }, 0, 1);
        Content = grid;
        ToolbarItems.Add(new ToolbarItem("Search", null, async () => await SearchAsync()));
        ToolbarItems.Add(new ToolbarItem("Share", null, async () => await ShareAsync()));
        ToolbarItems.Add(new ToolbarItem("Info", null, async () => await InfoAsync()));
        ToolbarItems.Add(new ToolbarItem("Multi-Sign (DSC)", null, async () => await HomePage.ShowDscMessage(this)) { Order = ToolbarItemOrder.Secondary });
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (_loaded) return;
        _loaded = true;
        try
        {
            if (PdfInfoReader.NeedsPassword(_path))
            {
                _password = await DisplayPromptAsync("Password", "This PDF is protected. Type its password.", "Open", "Cancel");
                if (_password is null) { await Navigation.PopAsync(); return; }
            }
            var info = await Task.Run(() => PdfInfoReader.Read(_path, _password));
            var bytes = await File.ReadAllBytesAsync(_path);
            _status.Text = $"{info.PageCount} page(s)";
            for (var page = 1; page <= info.PageCount; page++)
            {
                var n = page;
                var png = await Task.Run(() => PdfPageRasterizer.RenderPng(bytes, n, 110, _password));
                _pages.Children.Add(new Image { Source = ImageSource.FromStream(() => new MemoryStream(png)), Aspect = Aspect.AspectFit, BackgroundColor = Colors.White });
                _status.Text = $"Page {n} of {info.PageCount}";
            }
            _status.Text = $"{info.PageCount} page(s)";
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync("Could not show the PDF", ex.Message, "OK");
        }
    }

    private async Task SearchAsync()
    {
        var text = await DisplayPromptAsync("Search", "Find text in this PDF", "Find", "Cancel");
        if (string.IsNullOrWhiteSpace(text)) return;
        try
        {
            var hits = await Task.Run(() => PdfTextSearch.Search(_path, text, password: _password));
            var pages = hits.Select(h => h.PageNumber).Distinct().ToList();
            await DisplayAlertAsync("Search", pages.Count == 0 ? $"\"{text}\" was not found."
                : $"Found {hits.Count} time(s), on page(s) {string.Join(", ", pages)}.", "OK");
        }
        catch (Exception ex) { await DisplayAlertAsync("Search", ex.Message, "OK"); }
    }

    private async Task InfoAsync()
    {
        try
        {
            var i = await Task.Run(() => PdfInfoReader.Read(_path, _password));
            await DisplayAlertAsync("Properties", $"Pages: {i.PageCount}\nTitle: {i.Title}\nAuthor: {i.Author}\nSize: {new FileInfo(_path).Length / 1024} KB\nPassword: {(i.IsEncrypted ? "yes" : "no")}", "OK");
        }
        catch (Exception ex) { await DisplayAlertAsync("Properties", ex.Message, "OK"); }
    }

    private Task ShareAsync() => Share.Default.RequestAsync(new ShareFileRequest { Title = Title, File = new ShareFile(_path, "application/pdf") });
}
