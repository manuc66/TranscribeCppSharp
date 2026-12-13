using System.Diagnostics;
using TranscribeCppSharp.Interop;
using Xunit;

namespace TranscribeCppSharp.Interop.Tests;

/// <summary>
/// Nightly resource stress for the native model and session lifetime. The
/// normal test run does not set <c>TRANSCRIBE_STRESS</c>, so this is skipped
/// there; the stress workflow opts in.
/// </summary>
[Collection(nameof(NativeSessionStressTests))]
[Trait("Category", "Stress")]
public sealed class NativeSessionStressTests
{
    [SkippableFact]
    public void RepeatedModelAndSessionLoadsDoNotLeakHandles()
    {
        Skip.IfNot(
            Environment.GetEnvironmentVariable("TRANSCRIBE_STRESS") == "1",
            "Set TRANSCRIBE_STRESS=1 to run the native stress test.");
        Skip.IfNot(File.Exists(TestConfig.ModelPath), "Test model not present.");

        // Warm up allocators and native runtime caches before measuring.
        using (var model = Load())
        {
            using var session = model.CreateSession();
        }

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        int handlesBefore = HandleCount();
        long rssBefore = Process.GetCurrentProcess().WorkingSet64;

        for (int i = 0; i < 10; i++)
        {
            using var model = Load();
            using var session = model.CreateSession();
        }

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        int handlesAfter = HandleCount();
        long rssAfter = Process.GetCurrentProcess().WorkingSet64;

        if (handlesBefore >= 0 && handlesAfter >= 0)
        {
            Assert.True(
                handlesAfter <= handlesBefore + 32,
                $"handle count grew from {handlesBefore} to {handlesAfter}");
        }

        // Native allocator caches are allowed to keep some memory; a leaked
        // model/session per iteration would be far larger than this bound.
        Assert.True(
            rssAfter <= rssBefore + (512L * 1024 * 1024),
            $"working set grew from {rssBefore} to {rssAfter}");
    }

    private static Model Load()
        => Model.Load(TestConfig.ModelPath, p => p.WithBackend(BackendRequest.BackendCpu));

    private static int HandleCount()
    {
        if (OperatingSystem.IsWindows())
        {
            return Process.GetCurrentProcess().HandleCount;
        }

        return OperatingSystem.IsLinux() && Directory.Exists("/proc/self/fd")
            ? Directory.GetFiles("/proc/self/fd").Length
            : -1;
    }

    [CollectionDefinition(nameof(NativeSessionStressTests), DisableParallelization = true)]
    public sealed class NativeSessionStressGroup
    {
    }
}
