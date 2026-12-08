using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using static PartitionEditor.Branding.Animator;

namespace PartitionEditor.Branding;

// ============================================================================================
// Partition Editor: slate squircle, a disk bar split into colored partitions and a resize slider.
// ============================================================================================
public sealed class PartitionEditorLogo : BrandLogo
{
    public override string Name => "Partition Editor";
    public override string Subtitle => "SAFE DISK PARTITIONING";
    public override string Tagline => "See every change before it happens.";
    public override Color A => C(0xFF475569);
    public override Color B => C(0xFF0F172A);
    public override Color Glow => C(0xFF3B82F6);

    static readonly (double x, double w, uint a, uint b)[] Segs =
        [(44, 82, 0xFF60A5FA, 0xFF2563EB), (134, 44, 0xFF34D399, 0xFF059669), (186, 26, 0xFFFBBF24, 0xFFD97706)];
    const double SegY = 90, SegH = 64, TrackY = 186, Knob = 126;

    protected override void DrawGlyph(DrawingGroup g, bool detailed)
    {
        if (!detailed)
        {
            Fill(g, Grad(Segs[0].a, Segs[0].b), RR(36, 64, 96, 128, 14));
            Fill(g, Grad(Segs[1].a, Segs[1].b), RR(140, 64, 80, 128, 14));
            return;
        }
        for (int i = 0; i < 3; i++) Fill(g, Solid(0x8CFFFFFF), Circle(50 + i * 17, 54, 6));
        foreach (var s in Segs) Fill(g, Grad(s.a, s.b, 90), RR(s.x, SegY, s.w, SegH, 12));
        Fill(g, Solid(0x40FFFFFF), RR(44, TrackY, 168, 8, 4));
        Fill(g, Grad(0xFF60A5FA, 0xFF2563EB, 0), RR(44, TrackY, Knob - 44, 8, 4));
        Fill(g, Solid(0xFFFFFFFF), Circle(Knob, TrackY + 4, 14));
        Fill(g, Solid(0xFF2563EB), Circle(Knob, TrackY + 4, 6));
    }

    public override void BuildGlyph(Canvas c, Animator a)
    {
        for (int i = 0; i < 3; i++)
        {
            var d = Shape(c, Circle(50 + i * 17, 54, 6), Solid(0x8CFFFFFF), null, 0, null, 0);
            a.Add(d, "Opacity", 0, 1, 0.30 + i * 0.06, 0.2);
        }
        double[] begins = [0.36, 0.56, 0.72];
        for (int i = 0; i < 3; i++)
        {
            var s = Segs[i];
            var seg = Shape(c, RR(s.x, SegY, s.w, SegH, 12), Grad(s.a, s.b, 90), null, 0, new ScaleTransform(0, 1, s.x, SegY));
            a.Add(seg, "RenderTransform.ScaleX", 0, 1, begins[i], 0.45, Back(0.6));
        }
        // scan line sweeps the disk once
        var host = new Canvas { Width = Size, Height = Size, Clip = RR(44, SegY, 168, SegH, 12) };
        c.Children.Add(host);
        var scan = Shape(host, RR(0, SegY - 10, 18, SegH + 20, 0), F(new LinearGradientBrush(
            [new GradientStop(Color.FromArgb(0, 255, 255, 255), 0), new GradientStop(Color.FromArgb(0xB0, 255, 255, 255), 0.5), new GradientStop(Color.FromArgb(0, 255, 255, 255), 1)], 0)),
            null, 0, new TranslateTransform(20, 0), 0);
        a.Add(scan, "Opacity", 0, 1, 1.05, 0.05);
        a.Add(scan, "RenderTransform.X", 20, 220, 1.05, 0.5, InOut);
        a.Add(scan, "Opacity", null, 0, 1.50, 0.1);

        // the slider: track fades in, knob slides from the right to resize the first partition
        var track = Shape(c, RR(44, TrackY, 168, 8, 4), Solid(0x40FFFFFF), null, 0, null, 0);
        a.Add(track, "Opacity", 0, 1, 0.55, 0.3);
        var fill = Shape(c, RR(44, TrackY, Knob - 44, 8, 4), Grad(0xFF60A5FA, 0xFF2563EB, 0), null, 0, new ScaleTransform(168 / (Knob - 44.0), 1, 44, TrackY), 0);
        var knob = Layer(c, new TranslateTransform(212 - Knob, 0), 0);
        Shape(knob, Circle(Knob, TrackY + 4, 14), Solid(0xFFFFFFFF));
        Shape(knob, Circle(Knob, TrackY + 4, 6), Solid(0xFF2563EB));
        a.Add(fill, "Opacity", 0, 1, 0.70, 0.2);
        a.Add(knob, "Opacity", 0, 1, 0.70, 0.2);
        a.Add(knob, "RenderTransform.X", 212 - Knob, 0, 0.85, 0.6, Back(0.7));
        a.Add(fill, "RenderTransform.ScaleX", 168 / (Knob - 44.0), 1, 0.85, 0.6, Back(0.7));
    }
}
