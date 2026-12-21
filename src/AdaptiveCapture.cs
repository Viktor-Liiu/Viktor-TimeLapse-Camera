using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Viktor;

public sealed partial class CameraConfig
{
    public AdaptiveOptions Adaptive { get; set; } = new();
    public CameraHealthOptions HealthOptions { get; set; } = new();
    public List<CameraScene> Scenes { get; set; } = new();
}

public sealed record AdaptiveOptions
{
    public bool Enabled { get; set; }
    public bool Continuous { get; set; }
    public int Profile { get; set; } = 1;
    public int MinSeconds { get; set; } = 2;
    public int MaxSeconds { get; set; } = 300;
}

public sealed record CameraHealthOptions
{
    public bool Enabled { get; set; } = true;
    public int DarkLevel { get; set; } = 8;
    public int DarkSeconds { get; set; } = 90;
    public int FrozenSeconds { get; set; } = 180;
}

public sealed class CameraScene
{
    public string Name { get; set; } = "";
    public int Seconds { get; set; } = 60;
    public int Quality { get; set; } = 92;
    public SmartOptions Smart { get; set; } = new();
    public AdaptiveOptions Adaptive { get; set; } = new();
    public CameraHealthOptions Health { get; set; } = new();

    internal static readonly string[] Names = { "ad.sun", "ad.plants", "ad.art", "ad.sky", "ad.build", "ad.print" };

    internal static CameraScene BuiltIn(int index)
    {
        var scene = new CameraScene();
        var settings = index switch
        {
            // base, minimum, maximum, profile, sensitivity, forced minutes, ignore exposure
            0 => (10,  2,  60, 2, 4,  2, false),
            1 => (300,30,1800, 0, 5, 15, true),
            2 => (10,  2, 120, 2, 4,  5, true),
            3 => (5,   2,  60, 2, 3,  3, false),
            4 => (60, 10, 600, 0, 3, 10, true),
            _ => (10,  2, 120, 1, 4,  5, true)
        };
        var (seconds,min,max,profile,sensitivity,force,lighting) = settings;
        scene.Seconds = seconds;
        scene.Smart = new() { Enabled = true, Sensitivity = sensitivity, ForceMinutes = force, IgnoreLighting = lighting };
        scene.Adaptive = new() { Enabled = true, Profile = profile, MinSeconds = min, MaxSeconds = max };
        return scene;
    }
}

internal sealed class AdaptiveClock
{
    // Strong motion / motion / recently active / quiet / quiet for thirty minutes.
    static readonly int[][] Seconds = { new[]{5,15,60,180,600}, new[]{2,5,15,60,300}, new[]{2,3,5,20,120} };
    readonly AdaptiveOptions options;
    readonly SmartDetector motion;
    DateTime? started, lastMotion, strongest;
    public AdaptiveClock(AdaptiveOptions options, SmartOptions smart)
    {
        this.options = options with { };
        motion = new SmartDetector(smart);
    }
    int Bound(int seconds)
    {
        int min=Math.Clamp(options.MinSeconds,2,86400);
        return Math.Clamp(seconds,min,Math.Clamp(options.MaxSeconds,min,86400));
    }
    public int InitialSeconds => Bound(Seconds[Math.Clamp(options.Profile,0,2)][2]);
    public int Observe(BitmapSource normalized, DateTime now)
    {
        bool first=!started.HasValue;
        started ??= now;
        var observation = motion.Compare(normalized);
        motion.Accept();
        if (!first && observation.Changed)
        {
            lastMotion = now;
            if (observation.Score >= 2.5 * observation.Threshold) strongest = now;
        }
        var preset = Seconds[Math.Clamp(options.Profile,0,2)];
        int band = strongest.HasValue && (now-strongest.Value).TotalSeconds <= Math.Max(5,preset[0]*2) ? 0
            : lastMotion.HasValue && (now-lastMotion.Value).TotalSeconds <= Math.Max(12,preset[1]*2) ? 1
            : (now-(lastMotion??started.Value)).TotalMinutes < 2 ? 2
            : (now-(lastMotion??started.Value)).TotalMinutes < 30 ? 3 : 4;
        return Bound(preset[band]);
    }
}

internal sealed class CameraHealthTracker
{
    readonly CameraHealthOptions settings;
    byte[]? previous;
    DateTime darkSince, identicalSince;
    int darkSamples, identicalSamples;
    public CameraHealthTracker(CameraHealthOptions settings) => this.settings = settings with { };

    // Normalize both full images and the thumbnail signal onto the same lattice.
    public static BitmapSource Probe(BitmapSource frame)
    {
        var small = new TransformedBitmap(frame, new ScaleTransform(160d/frame.PixelWidth,120d/frame.PixelHeight));
        var gray = new FormatConvertedBitmap(small, PixelFormats.Gray8, null, 0);
        gray.Freeze();
        return gray;
    }

    public string Observe(BitmapSource probe, DateTime now)
    {
        if (!settings.Enabled) return "";
        var values=new byte[checked(probe.PixelWidth*probe.PixelHeight)];
        probe.CopyPixels(values,probe.PixelWidth,0);
        int dark=0;
        int threshold=Math.Clamp(settings.DarkLevel,1,64);
        foreach(var value in values) if(value<=threshold)dark++;
        if(dark >= values.Length*.98) { if(darkSamples==0)darkSince=now; darkSamples++; }
        else darkSamples=0;
        if(previous != null && previous.AsSpan().SequenceEqual(values)) identicalSamples++;
        else { identicalSince=now; identicalSamples=1; }
        previous=values;
        if(darkSamples>=3 && (now-darkSince).TotalSeconds>=Math.Clamp(settings.DarkSeconds,5,86400)) return "ad.dark";
        if(identicalSamples>=4 && (now-identicalSince).TotalSeconds>=Math.Clamp(settings.FrozenSeconds,10,86400))return "ad.frozen";
        return "";
    }
}
