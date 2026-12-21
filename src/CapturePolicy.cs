using System;
using System.Linq;
using System.Text.Json.Serialization;
using System.Windows.Media.Imaging;

namespace Viktor;

// Immutable snapshots let the storage page and settings writer see consistent counters.
public sealed record CaptureTotals(long Saved=0, long Skipped=0, long SavedBytes=0, long SkippedBytes=0, long Forced=0)
{
    [JsonIgnore] public double Savings => SkippedBytes/(double)Math.Max(1, SavedBytes+SkippedBytes);
    public CaptureTotals Count(bool skip, bool forced, int bytes) =>
        skip ? this with { Skipped=Skipped+1, SkippedBytes=SkippedBytes+bytes }
             : this with { Saved=Saved+1, SavedBytes=SavedBytes+bytes, Forced=Forced+(forced?1:0) };
}

internal enum CaptureChoice { Save, Skip, Periodic }

internal sealed class CapturePolicy
{
    readonly SmartOptions options;
    readonly SmartDetector detector;
    DateTime? savedSlot;
    public DateTime? PeriodicDeadline => options.Enabled && options.ForceMinutes>0 ? savedSlot?.AddMinutes(Math.Min(10080,options.ForceMinutes)) : null;
    public SmartResult? Latest {get;private set;}

    public CapturePolicy(SmartOptions options)
    {
        this.options=options.Copy();
        detector=new SmartDetector(this.options.Enabled ? this.options : new SmartOptions());
    }

    public CaptureChoice Evaluate(BitmapSource frame, DateTime slot, bool manual)
    {
        var comparison=detector.Compare(frame);
        Latest=savedSlot==null ? null : comparison;
        if (!options.Enabled) return CaptureChoice.Save;
        // With no usable detection area, preserve the photo instead of silently dropping it.
        if (manual || savedSlot==null || comparison.ActiveTiles==0 || comparison.Changed) return CaptureChoice.Save;
        // Use the scheduled slot, so a camera warm-up delay cannot defer the periodic photo.
        if (options.ForceMinutes>0 && (slot-savedSlot.Value).TotalMinutes>=options.ForceMinutes)
            return CaptureChoice.Periodic;
        return CaptureChoice.Skip;
    }

    // Commit only after the new JPEG has been written successfully.
    public void Saved(DateTime slot)
    {
        detector.Accept();
        savedSlot=slot;
    }

    // Rectangles are expressed in the visible image's coordinate system. Map the
    // corners back through the old transform, then apply the new one.
    public static void UpdateGeometry(SmartOptions options,CameraConfig old,int rotation,bool flipX,bool flipY,string resolution)
    {
        bool moved=old.Rotate!=rotation || old.FlipX!=flipX || old.FlipY!=flipY;
        if (moved || old.Resolution!=resolution) options.Calibration=Array.Empty<double>();
        if (!moved) return;
        (double x,double y) Map(double x,double y)
        {
            for(int a=0;a<old.Rotate;a+=90)(x,y)=(y,1-x);
            if(old.FlipX!=flipX)x=1-x;
            if(old.FlipY!=flipY)y=1-y;
            for(int a=0;a<rotation;a+=90)(x,y)=(1-y,x);
            return (Math.Clamp(x,0,1),Math.Clamp(y,0,1));
        }
        options.Regions=options.Regions.Select(r=>{
            var a=Map(r.X,r.Y);var b=Map(r.X+r.Width,r.Y+r.Height);
            return new SmartRegion(Math.Min(a.x,b.x), Math.Min(a.y,b.y),Math.Abs(a.x-b.x),Math.Abs(a.y-b.y),r.Exclude);
        }).ToList();
    }
}
