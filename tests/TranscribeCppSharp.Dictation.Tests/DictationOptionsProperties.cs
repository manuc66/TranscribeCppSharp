using System.Globalization;
using FsCheck.Xunit;
using TranscribeCppSharp.Dictation.Desktop;
using Xunit;

namespace TranscribeCppSharp.Dictation.Tests;

/// <summary>Properties of flag parsing: never throws, always returns a usable configuration.</summary>
public class DictationOptionsProperties
{
    [Property(MaxTest = 300)]
    public bool ParseNeverThrowsAndKeepsInvariants(string?[]? args, string? modelEnvironment)
    {
        DictationOptions options = DictationOptions.Parse(args ?? [], modelEnvironment);

        Assert.NotNull(options.ModelPath);
        Assert.InRange(options.UtteranceSeconds, 0, 60);
        Assert.True(Enum.IsDefined(options.Mode));
        if (modelEnvironment is not null)
        {
            Assert.Equal(modelEnvironment, options.ModelPath);
        }

        return true;
    }

    [Property(MaxTest = 200)]
    public bool KnownFlagsAreOrderIndependent(int seed)
    {
        string model = ((seed & 0x7FFFFFFF) % 2) == 0 ? "a.gguf" : "b.gguf";
        string utterance = ((seed >> 3) & 0x7FFFFFFF) % 2 == 0 ? "30" : "0";
        bool cpu = ((seed >> 5) & 1) == 1;
        bool noPaste = ((seed >> 6) & 1) == 1;
        bool noHistory = ((seed >> 7) & 1) == 1;
        string config = ((seed >> 8) & 1) == 1 ? "/tmp/a.json" : "/tmp/b.json";

        List<string[]> chunks = [["--model", model], ["--utterance", utterance], ["--config", config]];
        if (cpu)
        {
            chunks.Add(["--cpu"]);
        }

        if (noPaste)
        {
            chunks.Add(["--no-paste"]);
        }

        if (noHistory)
        {
            chunks.Add(["--no-history"]);
        }

        DictationOptions forward = DictationOptions.Parse(chunks.SelectMany(c => c).ToArray());
        chunks.Reverse();
        DictationOptions reversed = DictationOptions.Parse(chunks.SelectMany(c => c).ToArray());

        Assert.Equal(forward, reversed);
        Assert.Equal(model, forward.ModelPath);
        Assert.Equal(int.Parse(utterance, CultureInfo.InvariantCulture), forward.UtteranceSeconds);
        Assert.Equal(cpu, forward.CpuOnly);
        Assert.Equal(!noPaste, forward.AutoPaste);
        Assert.Equal(!noHistory, forward.History);
        Assert.Equal(config, forward.ConfigPath);
        return true;
    }
}
