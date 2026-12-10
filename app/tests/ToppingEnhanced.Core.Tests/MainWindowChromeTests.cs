using System.Windows;
using ToppingEnhanced.App;
using Xunit;

namespace ToppingEnhanced.Core.Tests;

public sealed class MainWindowChromeTests
{
    [Theory]
    [InlineData(1920, 1080, 1320, 800)]
    [InlineData(1280, 672, 1177, 640)]
    [InlineData(960, 560, 1080, 640)]
    public void FirstLaunchFitsSmallerWorkAreasWithinTheMinimum(double width, double height, double expectedWidth, double expectedHeight)
    {
        Assert.Equal(new Size(expectedWidth, expectedHeight),
            MainWindowChrome.InitialSize(new Size(1320, 800), new Size(1080, 640), new Size(width, height)));
    }

    [Theory]
    [InlineData(1, 8)]
    [InlineData(1.25, 10)]
    [InlineData(1.5, 12)]
    [InlineData(2, 16)]
    public void MaximizedInsetsRecoverTheExactPhysicalWorkArea(double scale, int overhang)
    {
        var work = new Int32Rect(-2560, 120, 2560, 1400);
        var client = new Int32Rect(work.X - overhang, work.Y - overhang,
            work.Width + 2 * overhang, work.Height + 2 * overhang);
        var dpi = new DpiScale(scale, scale);
        var margin = MainWindowChrome.ContentMargin(WindowState.Maximized, client, work, dpi);
        Assert.Equal(new Thickness(8), margin);
        Assert.Equal(work.X, client.X + margin.Left * scale);
        Assert.Equal(work.Y, client.Y + margin.Top * scale);
        Assert.Equal(work.X + work.Width, client.X + client.Width - margin.Right * scale);
        Assert.Equal(work.Y + work.Height, client.Y + client.Height - margin.Bottom * scale);
        Assert.Equal(default, MainWindowChrome.ContentMargin(WindowState.Normal, client, work, dpi));
        Assert.Equal(default, MainWindowChrome.ContentMargin(WindowState.Minimized, client, work, dpi));
    }

    [Fact]
    public void OnlyActualOverhangIsRemovedWhenTheWorkAreaHasAsymmetricEdges()
    {
        var client = new Int32Rect(72, -360, 1928, 1090);
        var work = new Int32Rect(80, -360, 1912, 1080);
        Assert.Equal(new Thickness(8, 0, 8, 10),
            MainWindowChrome.ContentMargin(WindowState.Maximized, client, work, new DpiScale(1, 1)));
        Assert.Equal(default, MainWindowChrome.ContentMargin(WindowState.Maximized, work, work, new DpiScale(1.25, 1.25)));
    }
}
