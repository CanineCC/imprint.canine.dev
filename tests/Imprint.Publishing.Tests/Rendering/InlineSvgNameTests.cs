using Imprint.Rendering;

namespace Imprint.Publishing.Tests.Rendering;

/// <summary>A drawing inside an element that has the name is not a second, unnamed image.</summary>
public sealed class InlineSvgNameTests
{
    [Theory]
    [InlineData("<svg viewBox=\"0 0 1 1\" role=\"img\"><g role=\"img\"/></svg>",
        "<svg viewBox=\"0 0 1 1\"><g role=\"img\"/></svg>")]
    [InlineData("<svg role='img' aria-label='a > b' width=\"2\"></svg>", "<svg width=\"2\"></svg>")]
    [InlineData("<svg></svg>", "<svg></svg>")]
    [InlineData("not a drawing", "not a drawing")]
    public void The_root_gives_up_its_own_role_and_name(string svg, string expected) =>
        Assert.Equal(expected, InlineSvgName.InsideNamed(svg));
}
