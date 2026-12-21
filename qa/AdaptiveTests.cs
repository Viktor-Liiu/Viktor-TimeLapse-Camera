using System;
using System.Linq;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Viktor;

internal static class AdaptiveTests
{
    public static void Run()
    {
        var start = new DateTime(2026, 1, 1, 12, 0, 0);
        var still = Frame(90);
        var movement = Frame(90, true);
        Intervals(start, still, movement);
        CameraHealth(start, still, movement);
        Presets();
        Console.WriteLine("PASS adaptive intervals, health warnings and scene preset persistence");
    }

    static void Intervals(DateTime start, BitmapSource still, BitmapSource movement)
    {
        var defaults = new CameraConfig();
        Require(!defaults.Adaptive.Enabled && !defaults.Adaptive.Continuous,
            "Legacy cameras keep fixed capture until adaptive capture is enabled.");
        int[][] bands = { new[]{5,15,60,180,600}, new[]{2,5,15,60,300}, new[]{2,3,5,20,120} };
        for (int i=0; i<bands.Length; i++)
        {
            int[] gaps = bands[i];
            var clock = new AdaptiveClock(new AdaptiveOptions { Profile=i, MaxSeconds=1800 }, new SmartOptions());
            Require(clock.InitialSeconds==gaps[2] && clock.Observe(still,start)==gaps[2], "Initial interval");
            Require(clock.Observe(still,start.AddMinutes(2))==gaps[3], "Two quiet minutes");
            Require(clock.Observe(still,start.AddMinutes(30))==gaps[4], "Thirty quiet minutes");
            var active = start.AddMinutes(31);
            Require(clock.Observe(movement,active)==gaps[0], "Fast response to local motion");
            Require(clock.Observe(movement,active.AddSeconds(Math.Max(5,gaps[0]*2)+1))==gaps[1],
                "Hold a short interval after motion");
            Require(clock.Observe(movement,active.AddMinutes(1))==gaps[2], "Recover from motion");
        }
        var bounded = new AdaptiveClock(new AdaptiveOptions { MinSeconds=12, MaxSeconds=40 }, new SmartOptions());
        bounded.Observe(still,start);
        Require(bounded.Observe(still,start.AddMinutes(35))==40, "Configured maximum");
        Require(bounded.Observe(movement,start.AddMinutes(36))==12, "Configured minimum");
        var clipped = new AdaptiveClock(new AdaptiveOptions { MinSeconds=-1, MaxSeconds=0, Profile=20 }, new SmartOptions());
        Require(clipped.InitialSeconds==2, "Out-of-range saved interval");
    }

    static void CameraHealth(DateTime start, BitmapSource still, BitmapSource movement)
    {
        var dim = Frame(2);
        var options = new CameraHealthOptions { DarkSeconds=15, FrozenSeconds=30 };
        var health = new CameraHealthTracker(options);
        Require(health.Observe(dim,start)=="", "One dark frame");
        Require(health.Observe(dim,start.AddSeconds(14))=="", "Short dark exposure");
        Require(health.Observe(dim,start.AddSeconds(15))=="ad.dark", "Sustained dark exposure");
        var t = start.AddMinutes(1);
        Require(health.Observe(still,t)=="", "Dark warning clears");
        Require(health.Observe(still,t.AddSeconds(10))=="", "Two identical frames");
        Require(health.Observe(still,t.AddSeconds(30))=="", "Fewer than four identical frames");
        Require(health.Observe(still,t.AddSeconds(31))=="ad.frozen", "Sustained identical frames");
        Require(health.Observe(movement,t.AddSeconds(32))=="", "New image clears frozen warning");
        health = new CameraHealthTracker(options with { Enabled=false });
        for(int n=0;n<6;n++)Require(health.Observe(dim,start.AddMinutes(n))=="", "Disabled health checks");
    }

    static void Presets()
    {
        Require(CameraScene.Names.Length==6, "Six built-in scenes");
        foreach (int i in Enumerable.Range(0,6))
        {
            var first = CameraScene.BuiltIn(i);
            var second = CameraScene.BuiltIn(i);
            Require(first.Adaptive.MinSeconds>=2 && first.Adaptive.MaxSeconds>=first.Adaptive.MinSeconds,
                "Scene interval range");
            first.Smart.Regions.Add(new SmartRegion(0.1,0.2,0.3,0.4,true));
            first.Adaptive.MinSeconds=99;
            Require(second.Smart.Regions.Count==0 && second.Adaptive.MinSeconds!=99,
                "Independent preset instances");
        }
        var sunset = CameraScene.BuiltIn(0);
        Require(!sunset.Smart.IgnoreLighting, "Preserve gradual sunset brightness changes");
        var camera = new CameraConfig { Id="synthetic", Key="camera-a" };
        sunset.Name="My sunset";
        sunset.Smart.Regions.Add(new SmartRegion(.2,.1,.4,.5,false));
        sunset.Smart.Calibration=Enumerable.Repeat(.15,48).ToArray();
        sunset.Health.FrozenSeconds=360;
        camera.Scenes.Add(sunset);
        var restored=JsonSerializer.Deserialize<CameraConfig>(JsonSerializer.Serialize(camera))!;
        var saved=restored.Scenes.Single();
        Require(saved.Name==sunset.Name && saved.Smart.Regions.SequenceEqual(sunset.Smart.Regions) &&
            saved.Smart.Calibration.SequenceEqual(sunset.Smart.Calibration) && saved.Health==sunset.Health &&
            saved.Adaptive==sunset.Adaptive && saved.Quality==sunset.Quality && saved.Seconds==sunset.Seconds,
            "Custom preset round trip");
        saved.Smart.Regions.Clear();
        Require(sunset.Smart.Regions.Count==1,"Editing a restored scene cannot change its source");
    }

    static BitmapSource Frame(byte gray,bool block=false)
    {
        const int width=160,height=120;
        var pixels=Enumerable.Repeat(gray,width*height).ToArray();
        if(block)
            for(int y=20;y<80;y++)Array.Fill(pixels,(byte)195,y*width+20,60);
        var frame=BitmapSource.Create(width,height,96,96,PixelFormats.Gray8,null,pixels,width);
        frame.Freeze();
        return frame;
    }

    static void Require(bool pass,string condition)
    {
        if(!pass)throw new InvalidOperationException("Adaptive capture regression: "+condition);
    }
}
