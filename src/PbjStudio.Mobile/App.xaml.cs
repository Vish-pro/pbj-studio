using Microsoft.Maui.Controls.PlatformConfiguration;
using Microsoft.Maui.Controls.PlatformConfiguration.AndroidSpecific;
using Application = Microsoft.Maui.Controls.Application;

namespace PbjStudio.Mobile;

public partial class App : Application
{
	public App()
	{
		AppDomain.CurrentDomain.UnhandledException += (_, e) => Preferences.Set("lastcrash", e.ExceptionObject?.ToString() ?? "");
		// the page gets shorter for the keyboard instead of sliding up under the clock
		On<Microsoft.Maui.Controls.PlatformConfiguration.Android>().UseWindowSoftInputModeAdjust(WindowSoftInputModeAdjust.Resize);
		try { InitializeComponent(); }
		catch (Exception ex) { _startError = ex; }
	}

	private Exception? _startError;

	protected override Window CreateWindow(IActivationState? activationState)
	{
		var last = Preferences.Get("lastcrash", "");
		Preferences.Remove("lastcrash");
		try
		{
			if (_startError is not null) throw _startError;
			var shell = new AppShell();
			_ = new HomePage(); // build it now so a start-up error is caught here
			if (last.Length > 0) return new Window(ErrorPage("The app closed last time. Please send a screenshot of this:", last));
			return new Window(shell);
		}
		catch (Exception ex)
		{
			return new Window(ErrorPage("PB&J Studio could not start. Please send a screenshot of this:", ex.ToString()));
		}
	}

	private static ContentPage ErrorPage(string title, string details) => new()
	{
		BackgroundColor = Microsoft.Maui.Graphics.Colors.Black,
		Content = new ScrollView
		{
			Content = new VerticalStackLayout
			{
				Padding = 20, Spacing = 12,
				Children =
				{
					new Label { Text = title, TextColor = Microsoft.Maui.Graphics.Colors.White, FontSize = 18 },
					new Label { Text = details, TextColor = Microsoft.Maui.Graphics.Colors.White, FontSize = 12 },
				},
			},
		},
	};
}
