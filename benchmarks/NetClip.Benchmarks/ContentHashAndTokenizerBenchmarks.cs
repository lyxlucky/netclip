using BenchmarkDotNet.Attributes;
using NetClip.Core.Models;
using NetClip.Core.Services;

namespace NetClip.Benchmarks;

[MemoryDiagnoser]
public class ContentHashAndTokenizerBenchmarks
{
    private string _smallText = string.Empty;
    private string _largeText = string.Empty;
    private string _csharpSample = string.Empty;

    [GlobalSetup]
    public void Setup()
    {
        _smallText = new string('A', 4 * 1024);
        _largeText = string.Concat(Enumerable.Repeat("NetClip zero-LOH streaming SHA-256 hashing benchmark line.\n", 8000));
        _csharpSample = string.Concat(Enumerable.Repeat(
            "public async Task<int> ExecuteAsync(string query) { // comment\n  return query == \"ok\" ? 12345 : 0;\n}\n",
            80));
    }

    [Benchmark]
    public string Hash_4KB_Text() => ContentHashHelper.ComputeTextHash(_smallText);

    [Benchmark]
    public string Hash_Large_Text() => ContentHashHelper.ComputeTextHash(_largeText);

    [Benchmark]
    public int Tokenize_CSharp_Code() => SyntaxTokenizer.Tokenize(_csharpSample, SemanticClipKind.Code).Count;
}
