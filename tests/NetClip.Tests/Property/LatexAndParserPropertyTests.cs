using AwesomeAssertions;
using CsCheck;
using NetClip.Core.Models;
using NetClip.Core.Services;
using NetClip.TestKit.Traits;
using Xunit;

namespace NetClip.Tests.Property;

[Trait(TestCategories.Key, TestCategories.Property)]
public sealed class LatexAndParserPropertyTests
{
    [Fact]
    public void LatexNormalizer_StripDelimiters_IsAlwaysIdempotent_AndNeverThrows()
    {
        Gen.String[0, 512].Sample(raw =>
        {
            var once = LatexNormalizer.StripDelimiters(raw);
            var twice = LatexNormalizer.StripDelimiters(once);
            twice.Should().Be(once);

            var wrapped = LatexNormalizer.WrapDisplay(raw);
            var strippedAgain = LatexNormalizer.StripDelimiters(wrapped);
            strippedAgain.Should().Be(once);
        }, iter: 250);
    }

    [Fact]
    public void LatexFormulaDetector_Analyze_NeverThrows_AndRespectsFormulaCountCap()
    {
        Gen.String[0, 2048].Sample(input =>
        {
            var result = LatexFormulaDetector.Analyze(input);
            result.Should().NotBeNull();
            result.Segments.Count(s => s.IsFormula).Should().BeLessThanOrEqualTo(LatexFormulaDetector.MaxEmbeddedFormulas);
        }, iter: 200);
    }

    [Fact]
    public void QueryPrefixParser_And_HotkeyParser_NeverThrowOnArbitraryStrings()
    {
        Gen.String[0, 256].Sample(input =>
        {
            var parsed = QueryPrefixParser.Parse(input, SearchMatchMode.Contains);
            parsed.Should().NotBeNull();

            HotkeyParser.TryParseGesture(input, out _, out _);
        }, iter: 250);
    }

    [Fact]
    public void SpecialPasteTransformer_NeverThrowsForAnyTransform_AndTrimUpperLowerAreIdempotent()
    {
        var allTransforms = Enum.GetValues<SpecialPasteTransform>();
        Gen.String[0, 256].Sample(input =>
        {
            foreach (var transform in allTransforms)
            {
                var transformed = SpecialPasteTransformer.Transform(input, transform);
                transformed.Should().NotBeNull();
            }

            // Idempotency invariants
            var trimmed = SpecialPasteTransformer.Transform(input, SpecialPasteTransform.TrimWhitespace);
            SpecialPasteTransformer.Transform(trimmed, SpecialPasteTransform.TrimWhitespace).Should().Be(trimmed);

            var upper = SpecialPasteTransformer.Transform(input, SpecialPasteTransform.UpperCase);
            SpecialPasteTransformer.Transform(upper, SpecialPasteTransform.UpperCase).Should().Be(upper);

            var lower = SpecialPasteTransformer.Transform(input, SpecialPasteTransform.LowerCase);
            SpecialPasteTransformer.Transform(lower, SpecialPasteTransform.LowerCase).Should().Be(lower);
        }, iter: 80);
    }

    [Fact]
    public void SyntaxTokenizer_PreservesBoundedTokenCount_AndNeverThrows()
    {
        var kinds = new[] { SemanticClipKind.Code, SemanticClipKind.Json, SemanticClipKind.Cli, SemanticClipKind.Text };
        Gen.Select(Gen.String[0, 2048], Gen.OneOf(kinds), Gen.Bool).Sample((text, kind, isDiff) =>
        {
            var tokens = SyntaxTokenizer.Tokenize(text, kind, isDiff);
            tokens.Should().NotBeNull();
            tokens.Count.Should().BeLessThanOrEqualTo(5010);
        }, iter: 150);
    }
}
