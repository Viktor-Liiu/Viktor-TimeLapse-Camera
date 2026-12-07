using System;
using System.Linq;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Viktor;

/// <summary>Deterministic camera-free regression tests. No timers, filesystem or live devices.</summary>
internal static class DetectorTests
{
    static void Check(bool pass, string name)
    {
        if (!pass) throw new InvalidOperationException("Smart detection: " + name);
    }

    static int Scene(int x, int y) => 32 + ((x/8 + y/12*13) % 145);
    static int Detail(int x, int y) => x >= 244 && x < 264 && y >= 166 && y < 186 ? 235 : Scene(x, y);

    static BitmapSource Frame(Func<int,int,int> intensity, int width = 640, int height = 480, bool bgr = false)
    {
        int channels = bgr ? 4 : 1;
        var data = new byte[width * height * channels];
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            int i = (y * width + x) * channels;
            data[i] = (byte)Math.Clamp(intensity(x,y), 0, 255);
            if (bgr) { data[i+1] = data[i+2] = data[i]; data[i+3] = 255; }
        }
        var image = BitmapSource.Create(width, height, 96, 96,
            bgr ? PixelFormats.Bgr32 : PixelFormats.Gray8, null, data, width * channels);
        image.Freeze();
        return image;
    }

    static SmartResult Compare(BitmapSource first, BitmapSource second, SmartOptions? options = null)
    {
        var detector = new SmartDetector(options ?? new());
        Check(detector.Compare(first).Changed, "first eligible frame");
        detector.Accept();
        return detector.Compare(second);
    }

    public static void Run()
    {
        var a = Frame(Scene);
        var b = Frame(Detail);
        var same = Compare(a, a);
        Check(!same.Changed && same.Score == 0 && same.ActiveTiles == 48 && same.Tiles.Length == 0, "static frame");
        var local = Compare(a, b);
        Check(local.Changed && local.Tiles.Contains(19), "small change in row 2 column 3");
        Check(!Compare(a, b, new() { Local = false }).Changed, "global area weighting");
        Check(Compare(a, Frame(Detail, bgr: true)).Score == local.Score, "camera Bgr32 and Gray8 agree");

        var brighter = Frame((x,y) => Scene(x,y) + 34);
        Check(!Compare(a, brighter).Changed, "global offset compensation");
        Check(Compare(a, brighter, new() { IgnoreLighting = false }).Changed, "offset compensation off");
        Check(!Compare(a, Frame((x,y) => (int)(Scene(x,y) * 1.13 + 10))).Changed, "exposure gain");
        Check(Compare(a, Frame((x,y) => 255 - Scene(x,y))).Changed, "scene cut");

        Regions(a, b);
        Reference(a, b);
        Noise(a, b);
        Console.WriteLine("PASS smart detection, SSIM, exposure, region masks, reference tracking, calibration and noise");
    }

    static void Regions(BitmapSource a, BitmapSource b)
    {
        var options = new SmartOptions { Regions = new() { new(.375, 1d/3, .125, 1d/6, false) } };
        var inside = Compare(a, b, options);
        Check(inside.ActiveTiles == 1 && inside.Changed, "one-tile inclusion");
        options.Regions.Add(new(.375, 1d/3, .125, 1d/6, true));
        Check(!SmartDetector.HasArea(options.Regions), "empty after exclusion");
        var empty = new SmartDetector(options).Compare(a);
        Check(empty.ActiveTiles == 0 && !empty.Changed, "empty mask never triggers");
        options.Regions.Add(new(0, 0, .05, .05, false));
        Check(SmartDetector.HasArea(options.Regions), "disjoint inclusion survives exclusion");
        var masked = Compare(a, b, options);
        Check(!masked.Changed && masked.Score == 0 && masked.ActiveTiles == 1, "exclusion takes precedence");
        Check(!SmartDetector.HasArea(new[] { new SmartRegion(0,0,.7,1,true),
            new SmartRegion(.6,0,.4,1,true) }), "overlapping exclusions cover the frame");

        // The rectangle cuts through downsample bins. Masking after downsampling
        // would let changed pixels contaminate neighboring visible areas.
        options.Regions = new() { new(244d/640, 166d/480, 20d/640, 20d/480, true) };
        Check(Compare(a, b, options).Score == 0, "no leakage from partially masked bins");
        options.Regions = new() { new(0,0,.5,1,false), new(.5,0,.5,1,false), new(.75,0,.25,1,true) };
        Check(Compare(a, b, options).ActiveTiles == 36, "inclusion union minus exclusions");
        options.Regions = new() { new(249d/640, 168d/480, 1d/640, 1d/480, false) };
        Check(Compare(a, b, options).Changed, "single source pixel inclusion");
    }

    static void Reference(BitmapSource a, BitmapSource b)
    {
        var detector = new SmartDetector(new());
        Check(detector.Compare(a).Changed && detector.Compare(b).Changed, "failed saves leave no baseline");
        detector.Accept();
        Check(!detector.Compare(b).Changed && detector.Compare(a).Changed && detector.Compare(a).Changed,
            "only the last accepted frame is the reference");
        detector.Accept();
        Check(!detector.Compare(a).Changed, "advance on acceptance");
        Check(detector.Compare(Frame(Scene, 641, 481)).Changed, "reset after size change");

        var thresholds = Enumerable.Range(1, 5).Select(n => Compare(a, b, new() { Sensitivity = n }).Threshold).ToArray();
        Check(thresholds.Distinct().Count() == 5 && thresholds.SequenceEqual(thresholds.OrderDescending()), "five sensitivity levels");
        var custom = Compare(a, b, new() { CustomThreshold = 95 });
        Check(custom.Threshold == 95 && !custom.Changed, "explicit threshold");
        var gradual = new SmartDetector(new());
        gradual.Compare(a);
        gradual.Accept();
        for (int i = 1; i <= 30; i++)
        {
            var step = Frame((x,y) => x >= 80 && x < 160 && y >= 80 && y < 160 ? Scene(x,y) + i : Scene(x,y));
            if (gradual.Compare(step).Changed) return;
        }
        throw new InvalidOperationException("Slow movement was absorbed into the noise floor.");
    }

    static void Noise(BitmapSource a, BitmapSource b)
    {
        var tracker = new SmartDetector(new());
        for (int i = 0; i < 31; i++)
        {
            var rng = new Random(i);
            var result = tracker.Compare(Frame((x,y) => Scene(x,y) + rng.Next(-18,19)));
            Check(i == 0 || !result.Changed, "seeded sensor noise");
            tracker.Accept();
        }
        var learned = tracker.Calibrate();
        Check(learned.Length == 48 && learned.All(n => n >= 0 && n <= 6) && learned.Max() > 0, "per-tile noise limits");
        var calibrated = new SmartOptions { Calibration = learned };
        Check(Compare(a, b, calibrated).Score < Compare(a, b).Score, "automatic mode applies calibration");
        var snapshot = calibrated.Copy();
        calibrated.Regions.Add(new(0,0,.5,.5,false));
        calibrated.Calibration[0] = 999;
        Check(snapshot.Regions.Count == 0 && snapshot.Calibration[0] != 999, "defensive settings copy");
        var corrupt = new SmartOptions { Calibration = Enumerable.Repeat(1000d,48).ToArray() };
        var replacement = Frame((x,y) => x < 80 && y < 80 ? 255 : Scene(x,y));
        Check(Compare(a, replacement, corrupt).Changed, "oversized calibration cannot suppress real motion");
    }
}
