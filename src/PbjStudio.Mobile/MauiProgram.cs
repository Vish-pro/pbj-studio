using Microsoft.Extensions.Logging;

namespace PbjStudio.Mobile;

public static class MauiProgram
{
	public static MauiApp CreateMauiApp()
	{
		KcsPdfSigner.Core.Documents.PdfOcrOps.Engine = new AndroidOcrEngine();
		var builder = MauiApp.CreateBuilder();
		builder
			.UseMauiApp<App>()
			.ConfigureFonts(fonts =>
			{
				fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
				fonts.AddFont("OpenSans-Semibold.ttf", "OpenSansSemibold");
			})
			.ConfigureMauiHandlers(h => h.AddHandler<Controls.PdfCanvas, PdfCanvasHandler>());

#if DEBUG
		builder.Logging.AddDebug();
#endif

		var app = builder.Build();
		_ = OcrPage.PrepareLanguagesAsync(); // a failure is reported by OcrPage, which tries again
		return app;
	}
}
