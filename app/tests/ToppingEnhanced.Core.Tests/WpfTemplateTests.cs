using System.Xml.Linq;
using Xunit;

namespace ToppingEnhanced.Core.Tests;

public sealed class WpfTemplateTests
{
    private static readonly XNamespace Presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    [Fact]
    public void MouseButtonsUseNonFocusableStylesAndHoverIsIndependentOfFocus()
    {
        var design = Read("Design");
        var styles = design.Descendants(Presentation + "Style")
            .Where(style => style.Attribute("TargetType") is not null).ToArray();
        var buttonStyles = styles.Where(style => Target(style) is "Button" or "ToggleButton").ToArray();
        Assert.NotEmpty(buttonStyles);
        Assert.All(buttonStyles, style =>
        {
            Assert.Equal("False", FindSetter(style, "Focusable", styles));
            Assert.NotNull(FindStyleSetter(style, "Template", styles));
        });
        foreach (string type in new[] { "Button", "ToggleButton" })
            Assert.Single(buttonStyles, style => Target(style) == type && style.Attribute(Xaml + "Key") is null);
        Assert.All(design.Descendants().Where(element => element.Name.LocalName is "Button" or "ToggleButton" or "RepeatButton"), element =>
            Assert.True(element.Attribute("Style") is not null || element.Attribute("Template") is not null ||
                element.Elements().Any(child => child.Name.LocalName.EndsWith(".Template", StringComparison.Ordinal))));

        var controlTemplates = design.Descendants(Presentation + "ControlTemplate").Where(template =>
            Target(template) is "ButtonBase" or "Button" or "ToggleButton" or "RepeatButton" or "local:GainSlider");
        Assert.All(controlTemplates, template => Assert.DoesNotContain(template.Descendants(), IsFocusTrigger));
        Assert.All(buttonStyles, style => Assert.DoesNotContain(style.Descendants(), IsFocusTrigger));
        Assert.All(styles.Where(style => Target(style) == "local:GainSlider"), style =>
            Assert.Equal("{x:Null}", FindSetter(style, "FocusVisualStyle", styles)));

        var window = Read("MainWindow");
        Assert.DoesNotContain(window.Descendants(), element =>
            element.Name.LocalName is "Button" or "ToggleButton" && (string?)element.Attribute("Focusable") == "True");
    }

    [Fact]
    public void MainCaptionExemptsTheTwoMenusAndThreeCaptionButtonsFromNativeChrome()
    {
        var window = Read("MainWindow");
        var chrome = Assert.Single(window.Descendants(Presentation + "WindowChrome"));
        Assert.Equal("44", (string?)chrome.Attribute("CaptionHeight"));
        Assert.Equal("6", (string?)chrome.Attribute("ResizeBorderThickness"));
        Assert.Equal("0", (string?)chrome.Attribute("GlassFrameThickness"));
        Assert.Equal("0", (string?)chrome.Attribute("CornerRadius"));
        Assert.Equal("0", (string?)window.Root!.Attribute("BorderThickness"));

        var caption = Assert.Single(window.Descendants(), element => (string?)element.Attribute(Xaml + "Name") == "CaptionBar");
        var controls = caption.Descendants().Where(element => element.Name.LocalName is "Button" or "ToggleButton").ToArray();
        Assert.Equal(new[] { "ModeButton", "SettingsButton", "MinimizeCaption", "MaximizeCaption", "CloseCaption" },
            controls.Select(control => (string?)control.Attribute(Xaml + "Name")));
        Assert.All(controls, control => Assert.Equal("Button", control.Name.LocalName));
        Assert.All(controls, control => Assert.Equal("True", (string?)control.Attribute("WindowChrome.IsHitTestVisibleInChrome")));
        Assert.DoesNotContain(caption.DescendantsAndSelf(), element => element.Attribute("MouseLeftButtonDown") is not null);
        Assert.Null(caption.Attribute("Padding"));
        Assert.Equal("24,0,0,0", (string?)caption.Elements(Presentation + "StackPanel").First().Attribute("Margin"));
        var captionStyle = Assert.Single(Read("Design").Descendants(Presentation + "Style"),
            style => (string?)style.Attribute(Xaml + "Key") == "CaptionButton");
        var styles = new[] { captionStyle };
        Assert.Equal("46", FindSetter(captionStyle, "Width", styles));
        Assert.Equal("Stretch", FindSetter(captionStyle, "VerticalAlignment", styles));
        Assert.Equal("0", FindSetter(captionStyle, "Margin", styles));
        Assert.Null(FindSetter(captionStyle, "Height", styles));
        Assert.Equal("0", (string?)Assert.Single(captionStyle.Descendants(Presentation + "Border")).Attribute("CornerRadius"));
    }

    [Fact]
    public void WindowDefaultsAndCenteredGridCapsMatchTheDesign()
    {
        var window = Read("MainWindow");
        Assert.Equal("1320", (string?)window.Root!.Attribute("Width"));
        Assert.Equal("800", (string?)window.Root.Attribute("Height"));
        Assert.Equal("1080", (string?)window.Root.Attribute("MinWidth"));
        Assert.Equal("640", (string?)window.Root.Attribute("MinHeight"));
        var buses = Assert.Single(window.Descendants(), element => (string?)element.Attribute(Xaml + "Name") == "BusFrame");
        Assert.Equal("1680", (string?)buses.Attribute("MaxWidth"));
        Assert.Equal("Center", (string?)buses.Attribute("HorizontalAlignment"));
        var tray = Assert.Single(window.Descendants(), element => (string?)element.Attribute(Xaml + "Name") == "HardwareHost");
        Assert.Null(tray.Attribute("MaxWidth"));
        Assert.Equal("Stretch", (string?)tray.Attribute("HorizontalContentAlignment"));
    }

    private static bool IsFocusTrigger(XElement item) => (string?)item.Attribute("Property") is
        "IsFocused" or "IsKeyboardFocused" or "IsKeyboardFocusWithin";

    private static string? Target(XElement item) => (string?)item.Attribute("TargetType");

    private static string? FindSetter(XElement style, string property, XElement[] styles) =>
        (string?)FindStyleSetter(style, property, styles)?.Attribute("Value");

    private static XElement? FindStyleSetter(XElement style, string property, XElement[] styles)
    {
        var setter = style.Elements(Presentation + "Setter").FirstOrDefault(s => (string?)s.Attribute("Property") == property);
        if (setter is not null) return setter;
        string? basedOn = (string?)style.Attribute("BasedOn");
        if (basedOn is null) return null;
        string key = basedOn["{StaticResource ".Length..^1];
        var inherited = key.StartsWith("{x:Type ", StringComparison.Ordinal)
            ? styles.Single(s => s.Attribute(Xaml + "Key") is null && Target(s) == key["{x:Type ".Length..^1])
            : styles.Single(s => (string?)s.Attribute(Xaml + "Key") == key);
        return FindStyleSetter(inherited, property, styles);
    }

    private static XDocument Read(string name)
    {
        using var stream = typeof(WpfTemplateTests).Assembly.GetManifestResourceStream($"Wpf.{name}.xaml")!;
        return XDocument.Load(stream);
    }
}
