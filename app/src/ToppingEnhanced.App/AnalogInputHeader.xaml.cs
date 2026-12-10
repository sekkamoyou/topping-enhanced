using System.Windows;
using System.Windows.Controls;

namespace ToppingEnhanced.App;

internal partial class AnalogInputHeader : Grid
{
    public AnalogInputHeader(FrameworkElement title)
    {
        InitializeComponent();
        TitleHost.Child = title;
    }
}
