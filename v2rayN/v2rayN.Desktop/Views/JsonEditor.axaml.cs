using System.Xml;
using AvaloniaEdit.Highlighting;
using AvaloniaEdit.Highlighting.Xshd;
using v2rayN.Desktop.Common;

namespace v2rayN.Desktop.Views;

public partial class JsonEditor : UserControl
{
    private static readonly Lazy<IHighlightingDefinition> SHighlightingDark =
        new(() => BuildHighlighting(dark: true), isThreadSafe: true);

    private static readonly Lazy<IHighlightingDefinition> SHighlightingLight =
        new(() => BuildHighlighting(dark: false), isThreadSafe: true);

    public static readonly StyledProperty<string> TextProperty =
        AvaloniaProperty.Register<JsonEditor, string>(nameof(Text), defaultValue: string.Empty);

    public string Text
    {
        get => GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public JsonEditor()
    {
        InitializeComponent();

        ApplyThemeHighlighting();
        ActualThemeVariantChanged += (_, _) => ApplyThemeHighlighting();
        Editor.TextArea.TextView.Options.EnableHyperlinks = false;
        Editor.Loaded += (_, _) =>
        {
            if (Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(Editor).OfType<ScrollViewer>().FirstOrDefault() is { } sv)
            {
                CdsMotion.AttachScrollFade(sv, Editor);
            }
        };

        Editor.TextChanged += (_, _) =>
        {
            if (Text != Editor.Text)
            {
                SetCurrentValue(TextProperty, Editor.Text);
            }
        };

        this.GetObservable(TextProperty).Subscribe(text =>
        {
            if (Editor.Text != text)
            {
                Editor.Text = text ?? string.Empty;
            }
        });

        if (Design.IsDesignMode)
        {
            Text = "{\n  \"key\": \"value\",\n  \"number\": 123,\n  \"boolean\": true,\n  \"nullValue\": null\n}";
        }
    }

    private void ApplyThemeHighlighting()
    {
        var isDark = ActualThemeVariant != ThemeVariant.Light;
        Editor.SyntaxHighlighting = isDark ? SHighlightingDark.Value : SHighlightingLight.Value;
    }

    private static IHighlightingDefinition BuildHighlighting(bool dark)
    {
        var keyColor = dark ? "#9CDCFE" : "#0451A5";
        var strColor = dark ? "#CE9178" : "#A31515";
        var numColor = dark ? "#B5CEA8" : "#098658";
        var kwColor = dark ? "#569CD6" : "#0000FF";
        var xshd = $"""
            <?xml version="1.0"?>
            <SyntaxDefinition name="JSON" xmlns="http://icsharpcode.net/sharpdevelop/syntaxdefinition/2008">
              <Color name="Key" foreground="{keyColor}" />
              <Color name="String" foreground="{strColor}" />
              <Color name="Number" foreground="{numColor}" />
              <Color name="Keyword" foreground="{kwColor}" fontWeight="bold" />
              <RuleSet>
                <Rule color="Key">"([^"\\]|\\.)*"(?=\s*:)</Rule>
                <Rule color="String">"([^"\\]|\\.)*"</Rule>
                <Rule color="Number">-?(?:0|[1-9][0-9]*)(?:\.[0-9]+)?(?:[eE][+-]?[0-9]+)?</Rule>
                <Keywords color="Keyword">
                  <Word>true</Word>
                  <Word>false</Word>
                  <Word>null</Word>
                </Keywords>
              </RuleSet>
            </SyntaxDefinition>
            """;
        using var reader = XmlReader.Create(new StringReader(xshd));
        return HighlightingLoader.Load(reader, HighlightingManager.Instance);
    }

    private void FormatJson_Click(object? sender, RoutedEventArgs e)
    {
        // fork: only replace the text when it parses; a parse failure used to come back as null and wipe the editor
        // (JsonUtils.ParseJson returns null on error and Serialize(null) returns ""), losing half-written input.
        var text = Editor.Text;
        if (string.IsNullOrWhiteSpace(text) || text.Trim() == "null")
        {
            return;
        }

        try
        {
            var obj = JsonUtils.ParseJson(text);
            var formatted = obj is null ? string.Empty : JsonUtils.Serialize(obj, indented: true, nullValue: true);
            if (formatted.IsNullOrEmpty())
            {
                NoticeManager.Instance.Enqueue(ForkText.JsonFormatFailed);
                return;
            }

            Editor.Text = formatted;
        }
        catch
        {
            NoticeManager.Instance.Enqueue(ForkText.JsonFormatFailed);
        }
    }

    private void Copy_Click(object? sender, RoutedEventArgs e) => Editor.Copy();

    private void Paste_Click(object? sender, RoutedEventArgs e) => Editor.Paste();

    private void SelectAll_Click(object? sender, RoutedEventArgs e) => Editor.SelectAll();
}
