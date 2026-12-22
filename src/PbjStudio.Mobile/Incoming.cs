namespace PbjStudio.Mobile;

/// <summary>A PDF handed over by another app. It waits here until the home page is ready to open it.</summary>
public static class Incoming
{
    private static Func<Task<string>>? _waiting;
    private static bool _ready;

    public static void Take(Func<Task<string>> copyIn)
    {
        _waiting = copyIn;
        if (_ready) MainThread.BeginInvokeOnMainThread(async () => await OpenWaitingAsync());
    }

    /// <summary>Called by the home page once it is on screen.</summary>
    public static Task ReadyAsync() { _ready = true; return OpenWaitingAsync(); }

    private static async Task OpenWaitingAsync()
    {
        if (_waiting is not { } copyIn || Shell.Current is not { } shell) return;
        _waiting = null;
        try
        {
            var path = await copyIn();
            await shell.Navigation.PushAsync(new ViewerPage(path));
        }
        catch (Exception ex) { await shell.CurrentPage.DisplayAlertAsync("Could not open the PDF", ex.Message, "OK"); }
    }
}
