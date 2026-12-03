using Android.App;
using Android.Content.PM;
using Android.OS;
using Android.Views;

namespace PbjStudio.Mobile;

[Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = true, LaunchMode = LaunchMode.SingleTop, ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
public class MainActivity : MauiAppCompatActivity
{
    /// <summary>Set by the viewer: returns true while a two-finger pinch is going on.</summary>
    public static Func<MotionEvent, bool>? PinchHook;
    private bool _pinching;

    public override bool DispatchTouchEvent(MotionEvent? ev)
    {
        if (ev is not null && PinchHook is not null && PinchHook(ev))
        {
            if (!_pinching)
            {
                _pinching = true;
                var cancel = MotionEvent.Obtain(ev)!;
                cancel.Action = MotionEventActions.Cancel;
                base.DispatchTouchEvent(cancel);
                cancel.Recycle();
            }
            return true;
        }
        if (_pinching)
        {
            if (ev?.ActionMasked is MotionEventActions.Up or MotionEventActions.Cancel) _pinching = false;
            return true; // swallow the rest of this gesture
        }
        return base.DispatchTouchEvent(ev);
    }
}
