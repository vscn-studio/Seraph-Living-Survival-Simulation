using Cairo;
using Seraph.Core.Framework;
using Seraph.Network;

namespace Seraph.Client;

// Original 100-unit Cairo silhouettes. The same paths define the rim and the
// clipping boundary, so the transparent spaces stay open at every GUI scale.
internal static class DigestionIcons
{
    // At low volumes the narrow outlets would hide most of a height-based
    // layer. Integrate each silhouette once, then look up the filled area.
    private static readonly double[] StomachArea = MeasureArea(Stomach);
    private static readonly double[] ColonArea = MeasureArea(Colon);

    private static double[] MeasureArea(Action<Context> outline)
    {
        using var mask = new ImageSurface(Format.A8, 100, 100);
        using var c = new Context(mask);
        outline(c);
        c.SetSourceRGB(1, 1, 1);
        c.Fill();
        mask.Flush();
        var pixels = mask.Data;
        var area = new double[101];
        for (var h = 1; h <= 100; h++)
        {
            area[h] = area[h - 1];
            for (var x = 0; x < 100; x++)
                area[h] += pixels[(100 - h) * mask.Stride + x];
        }
        return area;
    }

    private static double SurfaceY(double[] area, double fraction)
    {
        if (!double.IsFinite(fraction) || fraction <= 0) return 100;
        if (fraction >= 1) return 0;
        var target = area[^1] * fraction;
        var index = Array.BinarySearch(area, target);
        if (index >= 0) return 100 - index;
        var lower = ~index - 1;
        return 100 - lower - (target - area[lower]) / (area[lower + 1] - area[lower]);
    }

    internal static void Draw(Context c, double cx, double size, bool stomach, ServerSnapshot? snapshot)
    {
        if (size <= 0) return;
        c.Save();
        c.NewPath();
        c.Translate(cx - size / 2, 0);
        c.Scale(size / 100, size / 100);
        c.LineJoin = LineJoin.Round;
        c.LineCap = LineCap.Round;
        if (stomach) Stomach(c); else Colon(c);
        c.SetSourceRGBA(.085, .06, .04, .85);
        c.LineWidth = 6;
        c.StrokePreserve();
        c.SetSourceRGB(.85, .76, .59);
        c.LineWidth = 3.4;
        c.StrokePreserve();
        c.Clip();
        c.SetSourceRGBA(.14, .115, .085, .84);
        c.Paint();

        if (snapshot is not null)
        {
            if (stomach)
            {
                var maximum = Math.Max(1, snapshot.GutMaximumG);
                var bottom = 100d;
                var total = 0d;
                foreach (var (key, grams) in CharacterPanelIntegration.StomachContents(snapshot))
                {
                    if (grams <= 0) continue;
                    total += grams;
                    var top = SurfaceY(StomachArea, total / maximum);
                    if (key == "water") c.SetSourceRGB(.15, .55, .75);
                    else if (key == "residue") c.SetSourceRGB(.45, .58, .6);
                    else
                    {
                        var color = CharacterPanelIntegration.Color(Nutrients.All[Nutrients.IndexOf(key)].Color);
                        c.SetSourceRGB(color[0], color[1], color[2]);
                    }
                    c.Rectangle(0, top, 100, bottom - top);
                    c.Fill();
                    bottom = top;
                }
            }
            else
            {
                var top = SurfaceY(ColonArea, snapshot.BowelUnits / 5000);
                c.SetSourceRGB(.72, .46, .22);
                c.Rectangle(0, top, 100, 100 - top);
                c.Fill();
            }
        }

        c.SetSourceRGBA(1, .9, .69, .66);
        c.LineWidth = 2.4;
        if (stomach)
        {
            c.MoveTo(58, 24); c.CurveTo(72, 15, 87, 24, 86, 40);
            c.MoveTo(84, 48); c.LineTo(83, 51);
            c.MoveTo(31, 65); c.CurveTo(28, 69, 27, 73, 28, 78);
            c.MoveTo(45, 80); c.CurveTo(54, 83, 64, 80, 71, 74);
        }
        else
        {
            // Short folds mark the pouches without closing the bowel lumen.
            foreach (var y in new[] { 26, 43, 60 })
            {
                c.MoveTo(6, y); c.CurveTo(10, y + 3, 13, y + 3, 16, y + 2);
                c.MoveTo(94, y - 3); c.CurveTo(90, y, 87, y, 84, y - 1);
            }
            c.MoveTo(29, 10); c.CurveTo(31, 13, 30, 17, 28, 20);
            c.MoveTo(44, 13); c.LineTo(43, 21);
            c.MoveTo(59, 12); c.LineTo(60, 20);
            c.MoveTo(74, 8); c.CurveTo(72, 12, 73, 15, 75, 18);
            c.MoveTo(73, 69); c.CurveTo(71, 72, 71, 75, 73, 79);
        }
        c.Stroke();
        c.Restore();
    }

    private static void Stomach(Context c)
    {
        c.MoveTo(25, 4);
        c.LineTo(39, 4);
        c.CurveTo(38, 17, 40, 23, 48, 25);
        c.CurveTo(68, 2, 98, 16, 95, 44);
        c.CurveTo(93, 70, 76, 91, 52, 90);
        c.CurveTo(36, 90, 30, 80, 21, 80);
        c.CurveTo(16, 80, 17, 88, 17, 96);
        c.LineTo(5, 96);
        c.CurveTo(4, 79, 6, 66, 22, 66);
        c.CurveTo(25, 60, 31, 57, 38, 58);
        c.CurveTo(37, 49, 40, 43, 44, 39);
        c.CurveTo(28, 34, 24, 23, 25, 4);
        c.ClosePath();
    }

    private static void Colon(Context c)
    {
        c.MoveTo(12, 80);
        c.CurveTo(4, 78, 2, 67, 7, 60);
        c.CurveTo(2, 56, 3, 47, 7, 43);
        c.CurveTo(3, 39, 3, 30, 7, 26);
        c.CurveTo(1, 10, 15, 1, 29, 10);
        c.CurveTo(33, 7, 41, 8, 44, 13);
        c.CurveTo(47, 10, 55, 10, 59, 12);
        c.CurveTo(62, 7, 68, 6, 74, 8);
        c.CurveTo(88, -2, 99, 10, 93, 23);
        c.CurveTo(98, 27, 98, 36, 93, 40);
        c.CurveTo(97, 44, 97, 53, 93, 57);
        c.CurveTo(98, 70, 88, 84, 73, 79);
        c.CurveTo(68, 82, 61, 77, 58, 82);
        c.CurveTo(56, 86, 60, 91, 59, 96);
        c.LineTo(46, 96);
        c.CurveTo(47, 88, 39, 83, 44, 72);
        c.CurveTo(48, 63, 57, 60, 65, 63);
        c.CurveTo(75, 64, 73, 60, 77, 56);
        c.CurveTo(74, 51, 74, 44, 77, 40);
        c.CurveTo(74, 36, 74, 30, 76, 26);
        c.CurveTo(72, 30, 66, 31, 62, 29);
        c.CurveTo(58, 34, 48, 35, 44, 32);
        c.CurveTo(38, 34, 30, 31, 26, 27);
        c.CurveTo(28, 33, 28, 39, 24, 43);
        c.CurveTo(28, 48, 28, 56, 24, 60);
        c.CurveTo(30, 67, 27, 76, 18, 80);
        c.CurveTo(18, 86, 24, 86, 23, 92);
        c.CurveTo(16, 92, 11, 86, 12, 80);
        c.ClosePath();
    }
}
