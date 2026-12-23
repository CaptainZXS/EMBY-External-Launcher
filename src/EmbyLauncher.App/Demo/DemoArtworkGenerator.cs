#if DEV_BUILD
using System.Collections.Concurrent;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace EmbyLauncher.App.Demo;

/// <summary>
/// Deterministic procedural artwork for the Demo Mode library. Posters,
/// backdrops, episode stills and album art are composed from cinematic dark
/// palettes, layered geometric scenes and the item's own title, so every tile
/// in the running application has distinct, consistent artwork without any
/// external or copyrighted media.
/// </summary>
public static class DemoArtworkGenerator
{
    private static readonly BlockingCollection<Action> RenderQueue = new();
    private static readonly object QueueInit = new();
    private static bool _started;

    static DemoArtworkGenerator()
    {
        lock (QueueInit)
        {
            if (_started) return;
            _started = true;
            var thread = new Thread(RenderLoop)
            {
                IsBackground = true,
                Name = "DemoArtworkRenderer"
            };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }
    }

    private static void RenderLoop()
    {
        foreach (var action in RenderQueue.GetConsumingEnumerable())
        {
            try { action(); }
            catch (Exception ex) { App.Logger?.Warning("Demo", "Artwork rendering failed: " + ex.Message); }
        }
    }

    /// <summary>Renders artwork on a dedicated STA thread (WPF visuals are thread-affine).</summary>
    public static byte[] Render(string itemId, string title, string subtitle, string kind)
    {
        var completion = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        RenderQueue.Add(() =>
        {
            try
            {
                var bytes = RenderCore(itemId, title, subtitle, kind);
                completion.SetResult(bytes);
            }
            catch (Exception ex)
            {
                completion.SetException(ex);
            }
        });
        return completion.Task.GetAwaiter().GetResult();
    }

    private sealed record Palette(Color Top, Color Bottom, Color Glow, Color Accent, int Scene);

    private static readonly Palette[] Palettes =
    {
        new(Color.FromRgb(10, 26, 40), Color.FromRgb(4, 8, 14), Color.FromRgb(58, 156, 196), Color.FromRgb(108, 207, 101), 0),
        new(Color.FromRgb(22, 16, 48), Color.FromRgb(6, 5, 14), Color.FromRgb(124, 106, 226), Color.FromRgb(180, 170, 255), 1),
        new(Color.FromRgb(8, 34, 28), Color.FromRgb(3, 9, 8), Color.FromRgb(70, 190, 150), Color.FromRgb(108, 207, 101), 2),
        new(Color.FromRgb(38, 18, 14), Color.FromRgb(8, 4, 3), Color.FromRgb(214, 118, 70), Color.FromRgb(255, 176, 110), 3),
        new(Color.FromRgb(30, 12, 34), Color.FromRgb(8, 4, 10), Color.FromRgb(196, 84, 140), Color.FromRgb(255, 150, 190), 4),
        new(Color.FromRgb(8, 18, 38), Color.FromRgb(2, 5, 12), Color.FromRgb(64, 118, 214), Color.FromRgb(140, 190, 255), 5)
    };

    private static byte[] RenderCore(string itemId, string title, string subtitle, string kind)
    {
        var (width, height) = kind switch
        {
            "Backdrop" or "Library" => (1280, 720),
            "Thumb" or "Episode" => (640, 360),
            "Square" => (600, 600),
            _ => (500, 750)
        };
        return RenderBitmap(width, height, itemId, title, subtitle, kind);
    }

    private static byte[] RenderBitmap(int width, int height, string itemId, string title, string subtitle, string kind)
    {
        var seed = StableHash(itemId);
        var palette = Palettes[seed % Palettes.Length];
        var random = new Random(seed);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var bounds = new Rect(0, 0, width, height);

            // Deep vertical gradient foundation.
            var background = new LinearGradientBrush(palette.Top, palette.Bottom, 90);
            dc.DrawRectangle(background, null, bounds);

            // Soft atmospheric glow.
            var glow = new RadialGradientBrush
            {
                Center = new Point(0.25 + random.NextDouble() * 0.5, 0.18 + random.NextDouble() * 0.3),
                GradientOrigin = new Point(0.25 + random.NextDouble() * 0.5, 0.15),
                RadiusX = 0.75,
                RadiusY = 0.75
            };
            glow.GradientStops.Add(new GradientStop(Color.FromArgb(150, palette.Glow.R, palette.Glow.G, palette.Glow.B), 0));
            glow.GradientStops.Add(new GradientStop(Color.FromArgb(40, palette.Glow.R, palette.Glow.G, palette.Glow.B), 0.45));
            glow.GradientStops.Add(new GradientStop(Color.FromArgb(0, palette.Glow.R, palette.Glow.G, palette.Glow.B), 1));
            dc.DrawRectangle(glow, null, bounds);

            var sceneSeed = random.Next();
            switch (palette.Scene)
            {
                case 0: DrawHorizon(dc, width, height, palette, sceneSeed); break;
                case 1: DrawOrbits(dc, width, height, palette, sceneSeed); break;
                case 2: DrawRidges(dc, width, height, palette, sceneSeed); break;
                case 3: DrawBeams(dc, width, height, palette, sceneSeed); break;
                case 4: DrawGridMoon(dc, width, height, palette, sceneSeed); break;
                default: DrawWaves(dc, width, height, palette, sceneSeed); break;
            }

            // Bottom readability gradient.
            var fade = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0.35),
                EndPoint = new Point(0, 1)
            };
            fade.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0, 0, 0), 0));
            fade.GradientStops.Add(new GradientStop(Color.FromArgb(140, 0, 0, 0), 0.6));
            fade.GradientStops.Add(new GradientStop(Color.FromArgb(235, 0, 0, 0), 1));
            dc.DrawRectangle(fade, null, bounds);

            // Vignette.
            var vignette = new RadialGradientBrush
            {
                Center = new Point(0.5, 0.48),
                GradientOrigin = new Point(0.5, 0.48),
                RadiusX = 0.78,
                RadiusY = 0.78
            };
            vignette.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0, 0, 0), 0.55));
            vignette.GradientStops.Add(new GradientStop(Color.FromArgb(150, 0, 0, 0), 1));
            dc.DrawRectangle(vignette, null, bounds);

            // The application overlays item titles and metadata on tiles and
            // heroes, so the artwork itself stays purely visual (no baked text)
            // to avoid duplicated or overlapping typography.

            // Subtle glass rim for collection/library cards.
            if (kind is "Backdrop" or "Library" or "Square")
            {
                var rim = new Pen(new SolidColorBrush(Color.FromArgb(26, 255, 255, 255)), 1.5);
                dc.DrawRectangle(null, rim, new Rect(0.75, 0.75, width - 1.5, height - 1.5));
            }

            // Fine film grain.
            for (var i = 0; i < 140; i++)
            {
                var x = random.NextDouble() * width;
                var y = random.NextDouble() * height;
                var alpha = (byte)(8 + random.Next(14));
                dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(alpha, 255, 255, 255)), null, new Rect(x, y, 1.5, 1.5));
            }
        }

        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    private static void DrawHorizon(DrawingContext dc, int w, int h, Palette p, int seed)
    {
        var rnd = new Random(seed);
        var horizon = h * (0.60 + rnd.NextDouble() * 0.08);
        var sunX = w * (0.30 + rnd.NextDouble() * 0.40);
        var sunR = Math.Min(w, h) * (0.20 + rnd.NextDouble() * 0.08);

        var sun = new RadialGradientBrush
        {
            Center = new Point(0.5, 0.45)
        };
        sun.GradientStops.Add(new GradientStop(Color.FromArgb(255, p.Glow.R, p.Glow.G, p.Glow.B), 0));
        sun.GradientStops.Add(new GradientStop(Color.FromArgb(180, p.Glow.R, p.Glow.G, p.Glow.B), 0.55));
        sun.GradientStops.Add(new GradientStop(Color.FromArgb(0, p.Glow.R, p.Glow.G, p.Glow.B), 1));
        dc.DrawEllipse(sun, null, new Point(sunX, horizon - sunR * 0.45), sunR * 1.9, sunR * 1.9);

        // Sun with horizontal cut lines (cinematic retro-sci-fi).
        var discBrush = new SolidColorBrush(Color.FromRgb(
            (byte)Math.Min(255, p.Glow.R + 90), (byte)Math.Min(255, p.Glow.G + 90), (byte)Math.Min(255, p.Glow.B + 90)));
        dc.DrawEllipse(discBrush, null, new Point(sunX, horizon - sunR * 0.5), sunR, sunR);
        var cutPen = new Pen(new SolidColorBrush(Color.FromRgb(6, 10, 16)), Math.Max(2, sunR * 0.045));
        for (var i = 0; i < 7; i++)
        {
            var y = horizon - sunR * 0.5 + sunR * (0.15 + i * 0.16);
            if (y > horizon) break;
            dc.DrawLine(cutPen, new Point(sunX - sunR, y), new Point(sunX + sunR, y));
        }

        // Ground plane with reflection band.
        dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(4, 7, 11)), null, new Rect(0, horizon, w, h - horizon));
        var reflect = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0), EndPoint = new Point(0, 1)
        };
        reflect.GradientStops.Add(new GradientStop(Color.FromArgb(70, p.Glow.R, p.Glow.G, p.Glow.B), 0));
        reflect.GradientStops.Add(new GradientStop(Color.FromArgb(0, p.Glow.R, p.Glow.G, p.Glow.B), 0.6));
        dc.DrawRectangle(reflect, null, new Rect(sunX - sunR * 0.7, horizon, sunR * 1.4, (h - horizon) * 0.7));

        // Distant ridge silhouette.
        var ridge = new StreamGeometry();
        using (var ctx = ridge.Open())
        {
            ctx.BeginFigure(new Point(0, horizon), true, true);
            var steps = 14;
            for (var i = 1; i <= steps; i++)
            {
                var x = w * i / steps;
                var y = horizon - rnd.NextDouble() * h * 0.09;
                ctx.LineTo(new Point(x, y), true, true);
            }
            ctx.LineTo(new Point(w, horizon), true, true);
        }
        ridge.Freeze();
        dc.DrawGeometry(new SolidColorBrush(Color.FromRgb(7, 12, 18)), null, ridge);
    }

    private static void DrawOrbits(DrawingContext dc, int w, int h, Palette p, int seed)
    {
        var rnd = new Random(seed);
        var cx = w * 0.5;
        var cy = h * 0.38;
        var baseR = Math.Min(w, h) * 0.16;
        var ringPen = new Pen(new SolidColorBrush(Color.FromArgb(120, p.Glow.R, p.Glow.G, p.Glow.B)), Math.Max(1.5, Math.Min(w, h) * 0.004));
        for (var i = 1; i <= 7; i++)
        {
            var r = baseR * (1 + i * 0.48);
            dc.PushTransform(new RotateTransform(-18 + rnd.NextDouble() * 12, cx, cy));
            dc.DrawEllipse(null, new Pen(ringPen.Brush, ringPen.Thickness)
            {
                Brush = new SolidColorBrush(Color.FromArgb((byte)Math.Max(20, 110 - i * 12), p.Glow.R, p.Glow.G, p.Glow.B))
            }, new Point(cx, cy), r, r * 0.42);
            dc.Pop();
        }
        var core = new RadialGradientBrush { Center = new Point(0.5, 0.5) };
        core.GradientStops.Add(new GradientStop(Color.FromArgb(255, p.Glow.R, p.Glow.G, p.Glow.B), 0));
        core.GradientStops.Add(new GradientStop(Color.FromArgb(200, p.Glow.R, p.Glow.G, p.Glow.B), 0.5));
        core.GradientStops.Add(new GradientStop(Color.FromArgb(0, p.Glow.R, p.Glow.G, p.Glow.B), 1));
        dc.DrawEllipse(core, null, new Point(cx, cy), baseR * 1.7, baseR * 1.7);
        dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(245, 250, 255)), null, new Point(cx, cy), baseR * 0.55, baseR * 0.55);

        for (var i = 0; i < 46; i++)
        {
            var x = rnd.NextDouble() * w;
            var y = rnd.NextDouble() * h * 0.7;
            var size = 1 + rnd.NextDouble() * 2.2;
            dc.DrawEllipse(new SolidColorBrush(Color.FromArgb((byte)(70 + rnd.Next(150)), 255, 255, 255)), null, new Point(x, y), size, size);
        }
    }

    private static void DrawRidges(DrawingContext dc, int w, int h, Palette p, int seed)
    {
        var rnd = new Random(seed);
        var layers = 4;
        for (var layer = 0; layer < layers; layer++)
        {
            var baseY = h * (0.44 + layer * 0.085);
            var geometry = new StreamGeometry();
            using (var ctx = geometry.Open())
            {
                ctx.BeginFigure(new Point(0, h), true, true);
                var steps = 18;
                var phase = rnd.NextDouble() * 6;
                for (var i = 0; i <= steps; i++)
                {
                    var x = w * i / steps;
                    var wave = Math.Sin(i * 0.55 + phase) * h * 0.045 + Math.Sin(i * 1.4 + phase * 2) * h * 0.022;
                    var y = baseY - Math.Abs(wave) - rnd.NextDouble() * h * 0.03;
                    ctx.LineTo(new Point(x, y), true, true);
                }
                ctx.LineTo(new Point(w, h), true, true);
            }
            geometry.Freeze();
            var color = Color.FromRgb(
                (byte)Math.Min(255, 6 + p.Glow.R * 0.10 * (layers - layer)),
                (byte)Math.Min(255, 10 + p.Glow.G * 0.10 * (layers - layer)),
                (byte)Math.Min(255, 16 + p.Glow.B * 0.10 * (layers - layer)));
            dc.DrawGeometry(new SolidColorBrush(color), null, geometry);
        }
        var moon = new RadialGradientBrush { Center = new Point(0.5, 0.5) };
        moon.GradientStops.Add(new GradientStop(Color.FromArgb(255, 230, 244, 255), 0));
        moon.GradientStops.Add(new GradientStop(Color.FromArgb(0, 230, 244, 255), 1));
        dc.DrawEllipse(moon, null, new Point(w * 0.72, h * 0.22), Math.Min(w, h) * 0.16, Math.Min(w, h) * 0.16);
        dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(235, 245, 252)), null, new Point(w * 0.72, h * 0.22), Math.Min(w, h) * 0.055, Math.Min(w, h) * 0.055);
    }

    private static void DrawBeams(DrawingContext dc, int w, int h, Palette p, int seed)
    {
        var rnd = new Random(seed);
        for (var i = 0; i < 26; i++)
        {
            var x = rnd.NextDouble() * w;
            var bw = w * (0.01 + rnd.NextDouble() * 0.035);
            var top = h * (0.12 + rnd.NextDouble() * 0.28);
            var alpha = (byte)(18 + rnd.Next(46));
            var brush = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0), EndPoint = new Point(0, 1)
            };
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(alpha, p.Glow.R, p.Glow.G, p.Glow.B), 0));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(alpha + 30), p.Glow.R, p.Glow.G, p.Glow.B), 0.7));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(alpha, p.Glow.R, p.Glow.G, p.Glow.B), 1));
            dc.DrawRectangle(brush, null, new Rect(x, top, bw, h - top));
        }
        var sunBrush = new RadialGradientBrush { Center = new Point(0.5, 0.5) };
        sunBrush.GradientStops.Add(new GradientStop(Color.FromArgb(220, p.Accent.R, p.Accent.G, p.Accent.B), 0));
        sunBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0, p.Accent.R, p.Accent.G, p.Accent.B), 1));
        dc.DrawEllipse(sunBrush, null, new Point(w * 0.5, h * 0.42), w * 0.30, w * 0.30);

        // City silhouette blocks.
        var rnd2 = new Random(seed ^ 0x5F3759DF);
        var x2 = 0.0;
        while (x2 < w)
        {
            var bw = w * (0.025 + rnd2.NextDouble() * 0.06);
            var bh = h * (0.12 + rnd2.NextDouble() * 0.34);
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(5, 8, 12)), null, new Rect(x2, h - bh, bw, bh));
            x2 += bw + w * 0.004;
        }
    }

    private static void DrawGridMoon(DrawingContext dc, int w, int h, Palette p, int seed)
    {
        var rnd = new Random(seed);
        var horizon = h * 0.62;
        var pen = new Pen(new SolidColorBrush(Color.FromArgb(70, p.Glow.R, p.Glow.G, p.Glow.B)), Math.Max(1, w * 0.0015));
        for (var i = 1; i <= 9; i++)
        {
            var y = horizon + (h - horizon) * Math.Pow(i / 9.0, 1.7);
            dc.DrawLine(pen, new Point(0, y), new Point(w, y));
        }
        for (var i = -8; i <= 8; i++)
        {
            dc.DrawLine(pen, new Point(w / 2.0 + i * w * 0.03, horizon), new Point(w / 2.0 + i * w * 0.16, h));
        }
        dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(4, 7, 11)), null, new Rect(0, horizon, w, h - horizon));
        for (var i = 1; i <= 9; i++)
        {
            var y = horizon + (h - horizon) * Math.Pow(i / 9.0, 1.7);
            dc.DrawLine(pen, new Point(0, y), new Point(w, y));
        }
        for (var i = -8; i <= 8; i++)
        {
            dc.DrawLine(pen, new Point(w / 2.0 + i * w * 0.03, horizon), new Point(w / 2.0 + i * w * 0.16, h));
        }

        var moonR = Math.Min(w, h) * 0.22;
        var halo = new RadialGradientBrush { Center = new Point(0.5, 0.5) };
        halo.GradientStops.Add(new GradientStop(Color.FromArgb(120, p.Glow.R, p.Glow.G, p.Glow.B), 0));
        halo.GradientStops.Add(new GradientStop(Color.FromArgb(0, p.Glow.R, p.Glow.G, p.Glow.B), 1));
        dc.DrawEllipse(halo, null, new Point(w * 0.5, h * 0.34), moonR * 2.4, moonR * 2.4);
        dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(236, 240, 246)), null, new Point(w * 0.5, h * 0.34), moonR, moonR);
        dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(214, 222, 232)), null,
            new Point(w * 0.5 + moonR * 0.28, h * 0.34 - moonR * 0.2), moonR * 0.22, moonR * 0.22);
        dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(214, 222, 232)), null,
            new Point(w * 0.5 - moonR * 0.35, h * 0.34 + moonR * 0.3), moonR * 0.14, moonR * 0.14);
        _ = rnd;
    }

    private static void DrawWaves(DrawingContext dc, int w, int h, Palette p, int seed)
    {
        var rnd = new Random(seed);
        for (var layer = 0; layer < 5; layer++)
        {
            var baseY = h * (0.42 + layer * 0.09);
            var geometry = new StreamGeometry();
            using (var ctx = geometry.Open())
            {
                ctx.BeginFigure(new Point(0, h), true, true);
                var phase = rnd.NextDouble() * 6;
                for (var i = 0; i <= 40; i++)
                {
                    var x = w * i / 40.0;
                    var y = baseY +
                            Math.Sin(i * 0.34 + phase) * h * (0.030 + layer * 0.006) +
                            Math.Sin(i * 0.9 + phase * 1.7) * h * 0.014;
                    ctx.LineTo(new Point(x, y), true, true);
                }
                ctx.LineTo(new Point(w, h), true, true);
            }
            geometry.Freeze();
            var color = Color.FromRgb(
                (byte)Math.Min(255, 5 + p.Glow.R * 0.07 * (layer + 1)),
                (byte)Math.Min(255, 9 + p.Glow.G * 0.07 * (layer + 1)),
                (byte)Math.Min(255, 15 + p.Glow.B * 0.07 * (layer + 1)));
            dc.DrawGeometry(new SolidColorBrush(color), null, geometry);
            var highlight = new Pen(new SolidColorBrush(Color.FromArgb((byte)(40 + layer * 12), p.Glow.R, p.Glow.G, p.Glow.B)), Math.Max(1, h * 0.002));
            dc.DrawGeometry(null, highlight, geometry);
        }
        var starRnd = new Random(seed ^ 0x2C1B3C6D);
        for (var i = 0; i < 60; i++)
        {
            var x = starRnd.NextDouble() * w;
            var y = starRnd.NextDouble() * h * 0.42;
            var s = 0.8 + starRnd.NextDouble() * 1.8;
            dc.DrawEllipse(new SolidColorBrush(Color.FromArgb((byte)(80 + starRnd.Next(150)), 255, 255, 255)), null, new Point(x, y), s, s);
        }
    }

    private static int StableHash(string text)
    {
        unchecked
        {
            var hash = 23;
            foreach (var c in text)
                hash = hash * 31 + c;
            return Math.Abs(hash);
        }
    }
}
#endif
