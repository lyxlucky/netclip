using BenchmarkDotNet.Attributes;
using NetClip.Core.Models;
using NetClip.Core.Services;

namespace NetClip.Benchmarks;

[MemoryDiagnoser]
public class LatexAndUrlBenchmarks
{
    private const string ComplexLatex = @"$$\int_{-\infty}^{\infty} e^{-x^2}\,dx = \sqrt{\pi}, \quad \sum_{n=1}^{\infty} \frac{1}{n^2} = \frac{\pi^2}{6}$$";
    private const string TrackingUrl = "https://github.com/AvaloniaUI/Avalonia/issues/12345?utm_source=newsletter&utm_medium=email&fbclid=abc123&tab=readme#top";
    private ParsedUrlDetails _parsedUrl = null!;
    private AppSettings _settings = null!;

    [GlobalSetup]
    public void Setup()
    {
        UrlCanonicalizer.TryParse(TrackingUrl, out var parsed);
        _parsedUrl = parsed!;
        _settings = new AppSettings
        {
            UrlPreviewIgnoredDomains = ["mail.google.com", "*.corp.local", "internal.example.org"]
        };
    }

    [Benchmark]
    public bool Detect_LatexFormula() => LatexFormulaDetector.Analyze(ComplexLatex).HasLatex;

    [Benchmark]
    public bool Parse_And_Clean_Url() => UrlCanonicalizer.TryParse(TrackingUrl, out _);

    [Benchmark]
    public bool Evaluate_UrlPrivacyGuard() => UrlPrivacyGuard.Evaluate(_parsedUrl, _settings).Allowed;
}
