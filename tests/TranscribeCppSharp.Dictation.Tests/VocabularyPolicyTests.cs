using FsCheck.Xunit;
using TranscribeCppSharp.Dictation.Desktop;
using Xunit;

namespace TranscribeCppSharp.Dictation.Tests;

/// <summary>Example tests for deciding whether vocabulary terms are passed to the model.</summary>
public class VocabularyPolicyTests
{
    [Fact]
    public void NoConfiguredTermsMeansNothingToPassAndNoWarning()
    {
        VocabularyPlan plan = VocabularyPolicy.Decide([], modelSupportsVocabulary: false);

        Assert.Empty(plan.Terms);
        Assert.Null(plan.Warning);
    }

    [Fact]
    public void SupportedModelReceivesTheTerms()
    {
        VocabularyPlan plan = VocabularyPolicy.Decide(["OpenAI", "Manu"], modelSupportsVocabulary: true);

        Assert.Equal(["OpenAI", "Manu"], plan.Terms);
        Assert.Null(plan.Warning);
    }

    [Fact]
    public void UnsupportedModelGetsNoTermsAndAWarning()
    {
        VocabularyPlan plan = VocabularyPolicy.Decide(["OpenAI", "Manu"], modelSupportsVocabulary: false);

        Assert.Empty(plan.Terms);
        Assert.NotNull(plan.Warning);
        Assert.Contains("2", plan.Warning, StringComparison.Ordinal);
        Assert.Contains("ignores", plan.Warning, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>Properties of the vocabulary policy.</summary>
public class VocabularyPolicyProperties
{
    [Property(MaxTest = 200)]
    public bool TermsArePassedOnlyWhenConfiguredAndSupported(int countSeed, bool supported)
    {
        int count = (countSeed & 0x7FFFFFFF) % 5;
        string[] terms = Enumerable.Range(0, count).Select(i => "term" + i).ToArray();

        VocabularyPlan plan = VocabularyPolicy.Decide(terms, supported);

        Assert.Equal(supported ? terms : [], plan.Terms);
        Assert.Equal(count > 0 && !supported, plan.Warning is not null);
        return true;
    }
}
