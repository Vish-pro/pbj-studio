using Android.App;
using Android.Runtime;

namespace PbjStudio.Mobile;

[Application]
public class MainApplication : MauiApplication
{
	public MainApplication(IntPtr handle, JniHandleOwnership ownership)
		: base(handle, ownership)
	{
	}

#if DEBUG
	public override void OnCreate()
	{
		base.OnCreate();
		DebugReceiver.Register(this);
	}
#endif

	protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();
}
