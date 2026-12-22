#if DEBUG
using Android.Content;
using Android.Util;

namespace PbjStudio.Mobile;

/// <summary>
/// Debug-only remote control for the page canvas, for use over adb:
/// adb shell am broadcast -a space.truevith.pbjstudio.DBG --es cmd "open work/x.pdf"
/// Commands: open &lt;path relative to AppDataDirectory&gt;, page n, zoom s x y, dump. Output goes to logcat tag PBJVIEW.
/// </summary>
public class DebugReceiver : BroadcastReceiver
{
    public const string Action = "space.truevith.pbjstudio.DBG";

    public static void Register(Context context)
    {
        var filter = new IntentFilter(Action);
        var receiver = new DebugReceiver();
        if (OperatingSystem.IsAndroidVersionAtLeast(33))
            context.RegisterReceiver(receiver, filter, ReceiverFlags.Exported);
        else
            context.RegisterReceiver(receiver, filter);
    }

    public override void OnReceive(Context? context, Intent? intent)
    {
        var cmd = intent?.GetStringExtra("cmd")?.Trim();
        if (string.IsNullOrEmpty(cmd)) return;
        if (PbjStudio.Mobile.PdfCanvasView.Current is null || !PbjStudio.Mobile.PdfCanvasView.Current.TryGetTarget(out var view))
        {
            Log.Info("PBJVIEW", "no PdfCanvasView attached");
            return;
        }
        var parts = cmd.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        var arg = parts.Length > 1 ? parts[1] : "";
        view.Post(() =>
        {
            try
            {
                switch (parts[0])
                {
                    case "open":
                        view.Load(Path.Combine(FileSystem.AppDataDirectory, arg), null);
                        Log.Info("PBJVIEW", $"open {arg}");
                        break;
                    case "page":
                        view.GoToPage(int.Parse(arg));
                        break;
                    case "zoom":
                        var z = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                        var ci = System.Globalization.CultureInfo.InvariantCulture;
                        view.DebugZoom(float.Parse(z[0], ci), z.Length > 1 ? float.Parse(z[1], ci) : 0, z.Length > 2 ? float.Parse(z[2], ci) : 0);
                        break;
                    case "dump":
                        Log.Info("PBJVIEW", view.DebugDump());
                        break;
                    default:
                        Log.Info("PBJVIEW", $"unknown cmd '{cmd}'");
                        break;
                }
            }
            catch (Exception ex) { Log.Warn("PBJVIEW", $"cmd '{cmd}' failed: {ex.Message}"); }
        });
        if (parts[0] == "open" || parts[0] == "page" || parts[0] == "zoom")
            view.PostDelayed(() => Log.Info("PBJVIEW", view.DebugDump()), 1500);
    }
}
#endif
