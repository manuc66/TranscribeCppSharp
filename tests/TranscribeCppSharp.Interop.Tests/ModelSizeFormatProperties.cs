using FsCheck;
using FsCheck.Xunit;
using TranscribeCppSharp.Models;
using Xunit;

namespace TranscribeCppSharp.Interop.Tests;

/// <summary>
/// Properties of the shared size formatter: unit choice and value follow the
/// binary thresholds for every byte count, not only the catalogue's sizes.
/// </summary>
/// <remarks>
/// Spec decisions (2026-12-12, see the local plan): base 1024 ("MB" means MiB);
/// zero or negative renders as "0 MB"; below 1 MiB the unit is KB even when the
/// value is under 1; a value only leaves a unit at exactly the next threshold
/// (1 MiB -> MB, 1 GiB -> GB); rounding to two decimals is display-only.
/// </remarks>
public class ModelSizeFormatProperties
{
    private const long Kibi = 1024;
    private const long Mebi = Kibi * 1024;
    private const long Gibi = Mebi * 1024;

    /// <summary>
    /// M2: below 1 MiB the unit is KB even when the value is under 1, so one
    /// byte renders as "0 KB". No catalogue entry is this small; the point is
    /// to pin the fallback explicitly instead of leaving it to chance.
    /// </summary>
    [Fact]
    public void OneByte_IsZeroKilobytes()
    {
        ModelSize size = ModelSizeFormat.Format(1);

        Assert.Equal("KB", size.Unit);
        Assert.Equal(1 / 1024d, size.Value);
        Assert.Equal("0 KB", size.ToString());
    }

    [Property(MaxTest = 500)]
    public bool UnitAndValue_FollowTheBinaryThresholds(long bytes)    {
        ModelSize size = ModelSizeFormat.Format(bytes);

        if (bytes <= 0)
        {
            Assert.Equal(0d, size.Value);
            Assert.Equal("MB", size.Unit);
        }
        else if (bytes < Mebi)
        {
            Assert.Equal("KB", size.Unit);
            Assert.Equal(bytes / (double)Kibi, size.Value);
        }
        else if (bytes < Gibi)
        {
            Assert.Equal("MB", size.Unit);
            Assert.Equal(bytes / (double)Mebi, size.Value);
        }
        else
        {
            Assert.Equal("GB", size.Unit);
            Assert.Equal(bytes / (double)Gibi, size.Value);
        }

        return true;
    }

    [Property(MaxTest = 300)]
    public bool NonZeroValues_StayInsideTheirUnitRange(long bytes)
    {
        if (bytes <= 0)
        {
            return true;
        }

        double value = ModelSizeFormat.Format(bytes).Value;

        Assert.True(value > 0, $"a positive byte count rendered as {value}");
        // The largest unit the formatter knows is GB, so above 1024 GiB the
        // value itself exceeds 1024; below that, it stays in [0, 1024).
        if (bytes < 1024 * Gibi)
        {
            Assert.True(value < 1024, $"a value below the next threshold rendered as {value}");
        }

        if (bytes >= Mebi)
        {
            Assert.True(value >= 1, $"the unit should leave the value at or above 1, got {value}");
        }

        return true;
    }

    /// <summary>
    /// The thresholds an off-by-one in the comparisons would move. A random
    /// <see cref="long"/> never lands on these, so they are listed explicitly.
    /// </summary>
    [Theory]
    [InlineData(0, "MB")]
    [InlineData(-1, "MB")]
    [InlineData(1, "KB")]
    [InlineData(1023, "KB")]
    [InlineData(1024, "KB")]
    [InlineData(1_048_575, "KB")]
    [InlineData(1_048_576, "MB")]       // exactly 1 MiB
    [InlineData(1_073_741_823, "MB")]   // 1 GiB - 1
    [InlineData(1_073_741_824, "GB")]   // exactly 1 GiB
    [InlineData(1_099_511_627_776, "GB")] // 1024 GiB: no TiB unit exists
    [InlineData(long.MaxValue, "GB")]
    public void UnitAtTheExactThresholds_IsTheNextUnit(long bytes, string expectedUnit)
        => Assert.Equal(expectedUnit, ModelSizeFormat.Format(bytes).Unit);

    [Property(MaxTest = 300)]
    public bool Display_NeverUsesMoreThanTwoDecimals(long bytes)
    {
        string text = ModelSizeFormat.Format(bytes).ToString();

        Assert.Matches(@"^\d+(\.\d{1,2})? (KB|MB|GB)$", text);
        return true;
    }
}
