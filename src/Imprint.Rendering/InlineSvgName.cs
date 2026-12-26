using System.Text.RegularExpressions;

namespace Imprint.Rendering;

/// <summary>
/// An inlined drawing that says <c>role="img"</c> about itself but carries no name is an unnamed image to a screen
/// reader, also when the element around it has the name (WCAG 1.1.1, found on ascertain.canine.dev). Where the wrapper
/// is the image, the drawing inside it is not one too.
/// </summary>
public static partial class InlineSvgName
{
    /// <summary>The drawing as the inside of an element that already has the role and the name.</summary>
    public static string InsideNamed(string svg)
    {
        ArgumentNullException.ThrowIfNull(svg);
        var root = RootTag().Match(svg);
        if (!root.Success)
        {
            return svg;
        }

        return svg[..root.Index] + OwnRoleAndName().Replace(root.Value, "") + svg[(root.Index + root.Length)..];
    }

    // An attribute value may hold a '>', so quoted values are stepped over whole.
    [GeneratedRegex("""<svg\b(?:"[^"]*"|'[^']*'|[^>"'])*>""")]
    private static partial Regex RootTag();

    [GeneratedRegex("""\s(?:role|aria-label|aria-labelledby)\s*=\s*(?:"[^"]*"|'[^']*')""")]
    private static partial Regex OwnRoleAndName();
}
