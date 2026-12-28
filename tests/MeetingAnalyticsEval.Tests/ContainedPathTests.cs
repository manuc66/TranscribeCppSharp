namespace MeetingAnalyticsEval.Tests;

using System;
using System.IO;
using TranscribeCppSharp.SharedSource;
using Xunit;

public sealed class ContainedPathTests
{
    [Fact]
    public void ResolveAllowsAnAudioFileInsideTheManifestDirectory()
    {
        string root = Path.GetFullPath(Path.Combine("corpus", "fr-en"));
        string expected = Path.Combine(root, "alice.wav");

        Assert.Equal(expected, ContainedPath.Resolve(root, "alice.wav"));
        Assert.Equal(expected, ContainedPath.Resolve(root, "./alice.wav"));
        Assert.Equal(expected, ContainedPath.Resolve(root, "sub/../alice.wav"));
    }

    [Theory]
    [InlineData("../outside.wav")]
    [InlineData("sub/../../outside.wav")]
    public void ResolveRefusesPathsThatClimbOutOfTheRoot(string relative)
    {
        string root = Path.GetFullPath(Path.Combine("corpus", "fr-en"));

        Assert.Throws<ArgumentException>(() => ContainedPath.Resolve(root, relative));
    }

    [Fact]
    public void ResolveRefusesRootedPaths()
    {
        string root = Path.GetFullPath(Path.Combine("corpus", "fr-en"));
        string outside = Path.Combine(Path.GetTempPath(), "outside.wav");

        Assert.Throws<ArgumentException>(() => ContainedPath.Resolve(root, outside));
    }

    [Fact]
    public void RequireUnderAcceptsAnEntryInsideTheRootAndRefusesOneOutside()
    {
        string root = Path.GetFullPath(Path.Combine("cache", "history"));
        string entry = Path.Combine(root, "20260101-000000-000.json");

        Assert.Equal(entry, ContainedPath.RequireUnder(root, entry));
        Assert.Throws<ArgumentException>(() =>
            ContainedPath.RequireUnder(root, Path.Combine(root, "..", "..", "secret.json")));
    }
}
