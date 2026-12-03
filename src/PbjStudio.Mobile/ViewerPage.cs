using KcsPdfSigner.Core;
using KcsPdfSigner.Core.Documents;

namespace PbjStudio.Mobile;

/// <summary>Shows every page of a PDF, one under the other, rendered with PDFium. Search, share and Multi-Sign in the toolbar.</summary>
public sealed class ViewerPage : ContentPage
{
    private readonly Doc _doc;
    private ToolsPage? _tools;
    private int _pageCount;
    private string _path => _doc.Path;
    private string? _password { get => _doc.Password; set => _doc.Password = value; }
    private readonly VerticalStackLayout _pages = new() { Spacing = 8, Padding = new Thickness(8) };
    private readonly Label _status = new() { TextColor = Colors.White, Margin = new Thickness(12, 6) };
    private bool _loaded;

    public ViewerPage(string path)
    {
        _doc = new Doc(path);
        Title = Path.GetFileName(path);
        BackgroundColor = Colors.Black;
        var grid = new Grid { RowDefinitions = [new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Star)] };
        grid.Add(_status, 0, 0);
        grid.Add(new ScrollView { Content = _pages }, 0, 1);
        Content = grid;
        ToolbarItems.Add(new ToolbarItem("Tools", null, async () =>
        {
            _tools = new ToolsPage(_doc, _pageCount);
            await Navigation.PushAsync(_tools);
        }));
        ToolbarItems.Add(new ToolbarItem("Search", null, async () => await SearchAsync()));
        ToolbarItems.Add(new ToolbarItem("Undo", null, async () => { if (_doc.CanUndo) { _doc.Undo(); await RenderAsync(); } else await DisplayAlertAsync("Undo", "Nothing to undo.", "OK"); }) { Order = ToolbarItemOrder.Secondary });
        ToolbarItems.Add(new ToolbarItem("Redo", null, async () => { if (_doc.CanRedo) { _doc.Redo(); await RenderAsync(); } else await DisplayAlertAsync("Redo", "Nothing to redo.", "OK"); }) { Order = ToolbarItemOrder.Secondary });
        ToolbarItems.Add(new ToolbarItem("Share", null, async () => await ShareAsync()));
        ToolbarItems.Add(new ToolbarItem("Info", null, async () => await InfoAsync()));
        ToolbarItems.Add(new ToolbarItem("Multi-Sign (DSC)", null, async () => await HomePage.ShowDscMessage(this)) { Order = ToolbarItemOrder.Secondary });
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (_tools is { Changed: true }) { _tools = null; await RenderAsync(); return; }
        if (_loaded) return;
        _loaded = true;
        if (PdfInfoReader.NeedsPassword(_path))
        {
            _password = await Ask.TextAsync(this, "Password", "This PDF is protected. Type its password.", "Open", password: true);
            if (_password is null) { await Navigation.PopAsync(); return; }
        }
        await RenderAsync();
    }

    private async Task RenderAsync()
    {
        _pages.Children.Clear();
        try
        {
            var info = await Task.Run(() => PdfInfoReader.Read(_path, _password));
            var bytes = await File.ReadAllBytesAsync(_path);
            _pageCount = info.PageCount;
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
        var text = await Ask.TextAsync(this, "Search", "Find text in this PDF", "Find");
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
