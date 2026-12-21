using AwAUI.Router;
using AwAUI.Svg;
using AwAUI.UI;

namespace StudyBible.AppHost;

// Shared screen chrome of the reader pages (Stage 3 M3): the 44x44 up arrow that walks the
// hierarchical up table (StudyBibleRoutes.UpLocation) and the page header it sits in. The
// icons are inline SVG documents parsed once — AwAUI 0.2.26 ships no icon set of its own.
internal static class ScreenChrome
{
    private const string SvgOpen = "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 24 24\" width=\"24\" height=\"24\">";
    private const string SvgStroke = "fill=\"none\" stroke=\"currentColor\" stroke-width=\"2\" stroke-linecap=\"round\" stroke-linejoin=\"round\">";

    private static readonly SvgDocument ArrowUpIcon = SvgDocument.Parse(
        SvgOpen + "<path d=\"M12 20V5\" " + SvgStroke + "</path>"
        + "<path d=\"M5 11l7-7 7 7\" " + SvgStroke + "</path></svg>");

    private static readonly SvgDocument GearIcon = SvgDocument.Parse(
        SvgOpen + "<circle cx=\"12\" cy=\"12\" r=\"3.2\" " + SvgStroke + "</circle>"
        + "<path d=\"M12 3.2v2M12 18.8v2M3.2 12h2M18.8 12h2M5.8 5.8l1.4 1.4M16.8 16.8l1.4 1.4"
        + "M18.2 5.8l-1.4 1.4M7.2 16.8l-1.4 1.4\" " + SvgStroke + "</path></svg>");

    private static readonly SvgDocument PlayIcon = SvgDocument.Parse(
        SvgOpen + "<path d=\"M8 5.5l11 6.5-11 6.5z\" fill=\"currentColor\"></path></svg>");

      private static readonly SvgDocument BookIcon = SvgDocument.Parse(
        SvgOpen + "<path d=\"M4 19.5A2.5 2.5 0 0 1 6.5 17H20\" " + SvgStroke + "</path>"
        + "<path d=\"M6.5 2H20v20H6.5A2.5 2.5 0 0 1 4 19.5v-15A2.5 2.5 0 0 1 6.5 2z\" " + SvgStroke + "</path></svg>");

      /// <summary>Open-book mark of the search omnibox reference card.</summary>
      public static SvgDocument BookIconDocument => BookIcon;

    /// <summary>44x44 up arrow: hierarchical back from a page, the caller picks the table.</summary>
    public static Node UpButton(Router router, string routeName, string book, string translation,
        int chapter, string label) => new Div
    {
        Class = "sb-icon-button",
        AriaLabel = label,
        Children = new NodeList { new Icon { Document = ArrowUpIcon, Size = "20", Label = label } },
        OnClick = ev =>
        {
            _ = router.GoAsync(StudyBibleRoutes.UpLocation(routeName, book, translation, chapter));
        },
    };

    /// <summary>44x44 gear button that opens the settings screen.</summary>
    public static Node SettingsButton(Router router, string label) => new Div
    {
        Class = "sb-icon-button",
        AriaLabel = label,
        Children = new NodeList { new Icon { Document = GearIcon, Size = "20", Label = label } },
        OnClick = ev => { _ = router.GoAsync(StudyBibleRoutes.SettingsPath); },
    };

    /// <summary>Play mark of the Continue card.</summary>
    public static Node PlayGlyph() => new Icon { Document = PlayIcon, Size = "16" };

    /// <summary>Page header: with an up arrow the icon sits left of the title column.</summary>
    public static Node Header(Node? up, string title, string subtitle)
    {
        var column = new Div
        {
            Class = "sb-header-text",
            Children =
            {
                new Text(title) { Class = "sb-title" },
                new Text(subtitle) { Class = "sb-subtitle" },
            },
        };
        var header = new Div { Class = "sb-header" };
        if (up is not null)
        {
            header.Children.Add(up);
        }
        header.Children.Add(column);
        return header;
    }
}
