using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Provider;
using Android.Views;
using AndroidX.Core.View;

namespace PbjStudio.Mobile;

[Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = true, Exported = true, LaunchMode = LaunchMode.SingleTask, WindowSoftInputMode = SoftInput.AdjustResize,
    ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
[IntentFilter([Intent.ActionView], Categories = [Intent.CategoryDefault, Intent.CategoryBrowsable], DataSchemes = ["content"], DataMimeType = "application/pdf", Label = "PB&J Studio")]
[IntentFilter([Intent.ActionSend], Categories = [Intent.CategoryDefault], DataMimeType = "application/pdf", Label = "PB&J Studio")]
public class MainActivity : MauiAppCompatActivity
{
    private const int SaveRequest = 4711;
    private static TaskCompletionSource<Android.Net.Uri?>? _save;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        if (Window is { } w && WindowCompat.GetInsetsController(w, w.DecorView) is { } bars)
        {
            bars.AppearanceLightStatusBars = false; // white clock and icons on the black app
            bars.AppearanceLightNavigationBars = false;
        }
        if (savedInstanceState is null) TakePdf(Intent);
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        TakePdf(intent);
    }

    /// <summary>"Open with" or "Share to" PB&amp;J Studio from WhatsApp, Drive, Files, mail...</summary>
    private void TakePdf(Intent? intent)
    {
#pragma warning disable CA1422, CS0618
        var uri = intent?.Action switch
        {
            Intent.ActionView => intent.Data,
            Intent.ActionSend => intent.GetParcelableExtra(Intent.ExtraStream) as Android.Net.Uri,
            _ => null,
        };
#pragma warning restore CA1422, CS0618
        if (uri?.Scheme != ContentResolver.SchemeContent) return; // only files another app chose to hand over
        Incoming.Take(async () =>
        {
            var name = "Document.pdf";
            using (var c = ContentResolver!.Query(uri, [IOpenableColumns.DisplayName], null, null, null))
                if (c is not null && c.MoveToFirst() && c.GetString(0) is { Length: > 0 } n) name = n;
            if (!name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) name += ".pdf";
            await using var s = ContentResolver.OpenInputStream(uri) ?? throw new IOException("The file could not be read.");
            return await Recent.CopyIn(s, name);
        });
    }

    /// <summary>Android's own "save where?" screen. Returns false when the user goes back.</summary>
    public static async Task<bool> SaveCopyAsync(string path, string type = "application/pdf")
    {
        var activity = Platform.CurrentActivity ?? throw new InvalidOperationException("The app is not on screen.");
        var intent = new Intent(Intent.ActionCreateDocument);
        intent.AddCategory(Intent.CategoryOpenable);
        intent.SetType(type);
        intent.PutExtra(Intent.ExtraTitle, System.IO.Path.GetFileName(path));
        _save?.TrySetResult(null);
        _save = new TaskCompletionSource<Android.Net.Uri?>();
        activity.StartActivityForResult(intent, SaveRequest);
        if (await _save.Task is not { } uri) return false;
        await using var source = File.OpenRead(path);
        await using var target = activity.ContentResolver!.OpenOutputStream(uri, "wt") ?? throw new IOException("That place can't be written to.");
        await source.CopyToAsync(target);
        return true;
    }

    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        if (requestCode == SaveRequest) _save?.TrySetResult(resultCode == Result.Ok ? data?.Data : null);
    }
}
