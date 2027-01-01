using FsCheck.Xunit;
using TranscribeCppSharp.Dictation.Desktop;
using Xunit;

namespace TranscribeCppSharp.Dictation.Tests;

/// <summary>Example tests for the X11 event layout constants.</summary>
public class X11LayoutTests
{
    [Fact]
    public void KeycodeOffsetMatchesLp64AndIlp32XKeyEventLayouts()
    {
        Assert.Equal(84, X11Layout.KeycodeOffset(8));
        Assert.Equal(52, X11Layout.KeycodeOffset(4));
        Assert.Equal(192, X11Layout.EventBufferSize(8));
        Assert.Equal(96, X11Layout.EventBufferSize(4));
    }

    [Fact]
    public void OtherPointerSizesAreRejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => X11Layout.KeycodeOffset(2));
        Assert.Throws<ArgumentOutOfRangeException>(() => X11Layout.EventBufferSize(0));
    }
}

/// <summary>Properties of the X11 layout helper for arbitrary pointer sizes.</summary>
public class X11LayoutProperties
{
    [Property(MaxTest = 300)]
    public bool KeycodeFieldAlwaysFitsInsideTheEventBuffer(int pointerSize)
    {
        if (pointerSize is 4 or 8)
        {
            int offset = X11Layout.KeycodeOffset(pointerSize);
            int size = X11Layout.EventBufferSize(pointerSize);
            Assert.True(offset > 0);
            Assert.True(offset + sizeof(int) <= size);
            return true;
        }

        Assert.Throws<ArgumentOutOfRangeException>(() => X11Layout.KeycodeOffset(pointerSize));
        if (pointerSize != 0)
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => X11Layout.EventBufferSize(pointerSize));
        }

        return true;
    }
}
