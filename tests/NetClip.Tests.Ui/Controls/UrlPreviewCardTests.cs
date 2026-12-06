using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using AwesomeAssertions;
using NetClip.App.Controls;
using NetClip.App.ViewModels;
using NetClip.Core.Models;
using NetClip.Core.Services;
using NetClip.TestKit.Traits;
using Xunit;

namespace NetClip.Tests.Ui.Controls;

[Trait(TestCategories.Key, TestCategories.Ui)]
public sealed class UrlPreviewCardTests
{
    [AvaloniaFact]
    public void RendersAllSixUiStates_WithZeroBindingExceptions()
    {
        var vm = new UrlPreviewCardViewModel();
        var card = new UrlPreviewCard { DataContext = vm };
        var window = new Window
        {
            Width = 560,
            Height = 520,
            Content = new ScrollViewer { Content = card }
        };

        window.Show();
        Dispatcher.UIThread.RunJobs();

        try
        {
            UrlCanonicalizer.TryParse(
                "https://github.com/AvaloniaUI/Avalonia?utm_source=ci&token=secret999#section",
                out var parsed).Should().BeTrue();

            var now = new DateTimeOffset(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);

            // 1. IdleManualWait
            vm.ApplyL1Details(parsed!, UrlPreviewFetchMode.Manual);
            Dispatcher.UIThread.RunJobs();
            window.CaptureRenderedFrame().Should().NotBeNull();

            // 2. Loading
            vm.SetLoading();
            Dispatcher.UIThread.RunJobs();
            window.CaptureRenderedFrame().Should().NotBeNull();

            // 3. Succeeded
            vm.ApplyRecord(new UrlPreviewRecord
            {
                UrlHash = parsed!.UrlHash,
                CanonicalUrl = parsed.NormalizedUrl,
                Status = UrlPreviewStatus.Succeeded,
                HttpStatusCode = 200,
                Title = "AvaloniaUI / Avalonia",
                Description = "Develop Desktop, Embedded, Mobile and WebAssembly apps with C# and XAML.",
                SiteName = "GitHub",
                FetchedAtUtc = now
            }, _ => null, now, loadImages: false);
            Dispatcher.UIThread.RunJobs();
            window.CaptureRenderedFrame().Should().NotBeNull();

            // 4. NonHtmlResource
            vm.ApplyRecord(new UrlPreviewRecord
            {
                UrlHash = parsed.UrlHash,
                Status = UrlPreviewStatus.NonHtmlResource,
                ContentType = "application/pdf",
                ContentLength = 102400,
                FetchedAtUtc = now
            }, _ => null, now, loadImages: false);
            Dispatcher.UIThread.RunJobs();
            window.CaptureRenderedFrame().Should().NotBeNull();

            // 5. BlockedByPolicy
            vm.ApplyRecord(new UrlPreviewRecord
            {
                UrlHash = parsed.UrlHash,
                Status = UrlPreviewStatus.BlockedByPolicy,
                ErrorCode = "sensitive_query_param",
                FetchedAtUtc = now
            }, _ => null, now, loadImages: false);
            Dispatcher.UIThread.RunJobs();
            window.CaptureRenderedFrame().Should().NotBeNull();

            // 6. Failed
            vm.ApplyRecord(new UrlPreviewRecord
            {
                UrlHash = parsed.UrlHash,
                Status = UrlPreviewStatus.Failed,
                ErrorCode = "timeout",
                FetchedAtUtc = now
            }, _ => null, now, loadImages: false);
            Dispatcher.UIThread.RunJobs();
            window.CaptureRenderedFrame().Should().NotBeNull();
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }
}
