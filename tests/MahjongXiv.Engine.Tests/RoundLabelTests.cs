using MahjongXiv.Engine;
using Xunit;

namespace MahjongXiv.Engine.Tests;

public class RoundLabelTests
{
    [Theory]
    [InlineData("East 1", 0, 1)]
    [InlineData("South 3", 1, 3)]
    [InlineData("East-2", 0, 2)]
    [InlineData("East: 4", 0, 4)]
    [InlineData("East Round", 0, -1)]
    [InlineData("South Round", 1, -1)]
    [InlineData("  West 2  ", 2, 2)]
    [InlineData("south 4", 1, 4)]
    [InlineData("east round", 0, -1)]
    public void Parses_SupportedFormats(string text, int wind, int kyoku)
    {
        Assert.True(RoundLabel.TryParse(text, out int w, out int k));
        Assert.Equal(wind, w);
        Assert.Equal(kyoku, k);
    }

    [Fact]
    public void DigitOutsideOneToFour_ParsesWindButNoKyoku()
    {
        Assert.True(RoundLabel.TryParse("East 7", out int w, out int k));
        Assert.Equal(0, w);
        Assert.Equal(-1, k);

        Assert.True(RoundLabel.TryParse("South 12", out w, out k));
        Assert.Equal(1, w);
        Assert.Equal(-1, k);
    }

    [Theory]
    [InlineData("East")]
    [InlineData("South")]
    [InlineData("Eastern")]
    [InlineData("East ")]
    [InlineData("East player")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void Rejects_BareWindsAndNonLabels(string? text)
    {
        Assert.False(RoundLabel.TryParse(text, out int w, out int k));
        Assert.Equal(-1, w);
        Assert.Equal(-1, k);
    }
}
