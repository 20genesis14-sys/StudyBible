using System.Globalization;
using AwAUI.Svg;
using AwAUI.UI;
using StudyBible.Core;
using StudyBible.UI.AwAUI;

namespace StudyBible.AppHost;

// Read-aloud player of the reading screen (Stage 4 M5): the mini player of the Flutter
// reader (apps/studybible-flutter/lib/reader/reader_chrome.dart _ttsPlayer and
// _ttsBackendTag) — previous / pause-resume / next, the verse label with the active voice
// tag, stop, the start pill while idle and the honest notice when the platform has no
// speech engine. The bar is an absolute node of the reading screen, so mounting it leaves
// the verse feed and the Study split heights untouched.
internal static class TtsPlayerChrome
{
    private const string SvgOpen = "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 24 24\" width=\"24\" height=\"24\">";
    private const string SvgStroke = "fill=\"none\" stroke=\"currentColor\" stroke-width=\"2\" stroke-linecap=\"round\" stroke-linejoin=\"round\">";

    private static readonly SvgDocument VolumeIcon = SvgDocument.Parse(
        SvgOpen + "<path d=\"M4 9v6h4l5 4V5L8 9z\" " + SvgStroke + "</path>"
        + "<path d=\"M17 8.5a5 5 0 0 1 0 7\" " + SvgStroke + "</path></svg>");

    private static readonly SvgDocument PreviousIcon = SvgDocument.Parse(
        SvgOpen + "<path d=\"M7 6v12\" " + SvgStroke + "</path>"
        + "<path d=\"M19 6l-9 6 9 6z\" fill=\"currentColor\"></path></svg>");

    private static readonly SvgDocument NextIcon = SvgDocument.Parse(
        SvgOpen + "<path d=\"M17 6v12\" " + SvgStroke + "</path>"
        + "<path d=\"M5 6l9 6-9 6z\" fill=\"currentColor\"></path></svg>");

    private static readonly SvgDocument PlayIcon = SvgDocument.Parse(
        SvgOpen + "<path d=\"M8 5.5l11 6.5-11 6.5z\" fill=\"currentColor\"></path></svg>");

    private static readonly SvgDocument PauseIcon = SvgDocument.Parse(
        SvgOpen + "<path d=\"M8 5v14M16 5v14\" " + SvgStroke + "></path></svg>");

    private static readonly SvgDocument StopIcon = SvgDocument.Parse(
        SvgOpen + "<rect x=\"6\" y=\"6\" width=\"12\" height=\"12\" rx=\"1.5\" fill=\"currentColor\"></rect></svg>");

    private const string SvgCloseIcon = "M6 6l12 12M18 6L6 18";

    private static readonly SvgDocument CloseIcon = SvgDocument.Parse(
        SvgOpen + "<path d=\"" + SvgCloseIcon + "\" " + SvgStroke + "></path></svg>");

    /// <summary>
    /// The player node of the reading screen for the current player state. Reads
    /// <see cref="TtsReadAloud.View"/> so the reading screen rebuilds when the state changes,
    /// exactly like the other State cells of the shell.
    /// </summary>
    public static Node Build(TtsReadAloud tts)
    {
        TtsView view = tts.View.Value;
        if (!view.Active && !view.HasNotice)
        {
            return new Div
            {
                Class = "sb-tts-anchor",
                Children = { StartPill(tts) },
            };
        }
        if (!view.Active)
        {
            return new Div
            {
                Class = "sb-tts-anchor",
                Children = { Notice(tts, view) },
            };
        }
        return new Div
        {
            Class = "sb-tts-anchor",
            Children = { Bar(tts, view) },
        };
    }

    private static Node StartPill(TtsReadAloud tts)
    {
        string label = Localization.Tr("Читать вслух", "Read aloud");
        return new Div
        {
            Class = "sb-tts-start",
            AriaLabel = label,
            Children =
            {
                new Icon { Document = VolumeIcon, Size = "18", Label = label },
                new Text(label) { Class = "sb-muted", Style = "font-size:13px;color:var(--sb-text);" },
            },
            OnClick = _ => tts.Toggle(),
        };
    }

    private static Node Bar(TtsReadAloud tts, TtsView view)
    {
        var bar = new Div { Class = "sb-tts-bar" };
        bar.Children.Add(Button(PreviousIcon, Localization.Tr("Предыдущий стих", "Previous verse"),
            view.Index > 0, () => tts.Seek(-1), primary: false));
        bar.Children.Add(Button(view.Paused ? PlayIcon : PauseIcon,
            view.Paused ? Localization.Tr("Продолжить", "Resume") : Localization.Tr("Пауза", "Pause"),
            true,
            () =>
            {
                if (view.Paused)
                {
                    tts.Resume();
                }
                else
                {
                    tts.Pause();
                }
            }, primary: true));
        bar.Children.Add(Button(NextIcon, Localization.Tr("Следующий стих", "Next verse"),
            view.Index < view.Total - 1, () => tts.Seek(1), primary: false));
        bar.Children.Add(new Text(Label(view))
        {
            Class = "sb-tts-label",
        });
        bar.Children.Add(Button(StopIcon, Localization.Tr("Стоп", "Stop"), true, () => tts.Stop(), primary: false));
        return bar;
    }

    private static string Label(TtsView view)
    {
        if (view.Verse is not { } verse)
        {
            return string.Empty;
        }
        string label = Localization.Tr("стих ", "verse ") + verse.ToString(CultureInfo.InvariantCulture);
        return view.BackendId switch
        {
            TtsScript.NeuralBackendId => label + Localization.Tr(" · нейро", " · neural"),
            _ => label + Localization.Tr(" · сист.", " · sys"),
        };
    }

    private static Node Notice(TtsReadAloud tts, TtsView view)
    {
        string text = view.Notice switch
        {
            TtsNotice.NoEngine => Localization.Tr(
                "Синтез речи недоступен: проверьте TTS-движок и голос языка в настройках Android",
                "Speech synthesis unavailable: check the TTS engine and voice in Android settings"),
            _ => Localization.Tr(
                "Движок синтеза не принял текст — проверьте настройку голоса",
                "Speech engine rejected the text — check the voice setting"),
        };
        var row = new Div { Class = "sb-tts-notice" };
        row.Children.Add(new Text(text) { Class = "sb-tts-notice-text" });
        row.Children.Add(new Div
        {
            Class = "sb-tts-notice-action",
            AriaLabel = Localization.Tr("Повторить", "Retry"),
            Children = { new Text(Localization.Tr("Повторить", "Retry")) { Style = "font-size:13px;color:var(--sb-accent-text);" } },
            OnClick = _ => tts.StartChapter(),
        });
        row.Children.Add(Button(CloseIcon, Localization.Tr("Закрыть", "Dismiss"), true, () => tts.DismissNotice(), primary: false));
        return row;
    }

    private static Node Button(SvgDocument icon, string label, bool enabled, System.Action onClick, bool primary)
    {
        string classes = "sb-tts-btn" + (primary ? " primary" : string.Empty) + (enabled ? string.Empty : " off");
        return new Div
        {
            Class = classes,
            AriaLabel = label,
            Children = { new Icon { Document = icon, Size = "20", Label = label } },
            OnClick = enabled ? _ => onClick() : null,
        };
    }
}
