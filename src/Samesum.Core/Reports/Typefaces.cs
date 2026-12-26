using SkiaSharp;

namespace Samesum.Core.Reports;

/// <summary>Fonts for measuring text with. A font that is not installed comes back empty and measures every text as nothing.</summary>
internal static class Typefaces
{
    // Alike in width, then wide ones: too much room only looks loose, too little hides text.
    private static readonly string[] Substitutes = ["Liberation Sans", "Arial", "DejaVu Sans", "Verdana", "Noto Sans", "FreeSans"];

    public static SKTypeface Find(string? family, bool bold)
    {
        var style = bold ? SKFontStyle.Bold : SKFontStyle.Normal;
        foreach (string? name in Substitutes.Prepend(family).Concat(SKFontManager.Default.FontFamilies))
        {
            var face = SKTypeface.FromFamilyName(name, style);
            // “i” as well as “M”: a symbol font has glyphs, but not for letters.
            if (face is not null && face.ContainsGlyphs("Mi0")) return face;
            face?.Dispose();
        }
        throw new ReportException("No font with letters is installed on this computer, so the report's text cannot be measured. Install one, for example Liberation Sans.");
    }
}
