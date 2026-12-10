using System.Drawing;
using System.Windows.Forms;

namespace ToppingEnhanced.App;

internal sealed class DarkTrayRenderer : ToolStripProfessionalRenderer
{
    internal static Color Surface => Tone("PopupTone");
    internal static Color Text => Tone("TextTone");
    private static Color Hover => Tone("ControlHoverTone");

    private static Color Tone(string resource)
    {
        var color = ((System.Windows.Media.SolidColorBrush)MixerUi.Tone(resource)).Color;
        return Color.FromArgb(color.A, color.R, color.G, color.B);
    }

    public DarkTrayRenderer() : base(new Colors()) => RoundedEdges = false;

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs args)
    {
        args.TextColor = args.Item.Enabled ? Text : Tone("MutedTone");
        base.OnRenderItemText(args);
    }

    private sealed class Colors : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => Surface;
        public override Color MenuBorder => Tone("TrayBorderTone");
        public override Color SeparatorDark => Tone("HairlineTone");
        public override Color SeparatorLight => Tone("HairlineTone");
        public override Color MenuItemBorder => Hover;
        public override Color MenuItemSelected => Hover;
        public override Color MenuItemSelectedGradientBegin => Hover;
        public override Color MenuItemSelectedGradientEnd => Hover;
    }
}
