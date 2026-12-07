using System;
using System.Buffers;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Viktor;

/// <summary>Coordinates in the displayed, already rotated and mirrored image, in [0,1].</summary>
public sealed record SmartRegion(double X, double Y, double Width, double Height, bool Exclude);

public sealed class SmartOptions
{
    public bool Enabled { get; set; }
    /// <summary>0 selects automatic sensitivity, 1 through 5 run from very low to very high.</summary>
    public int Sensitivity { get; set; }
    public bool Denoise { get; set; } = true;
    public bool IgnoreLighting { get; set; } = true;
    public bool Local { get; set; } = true;
    public int ForceMinutes { get; set; } = 15;
    public List<SmartRegion> Regions { get; set; } = new();
    public double[] Calibration { get; set; } = Array.Empty<double>();
    public double CustomThreshold { get; set; }
    public SmartOptions Copy()
    {
        var clone = (SmartOptions)MemberwiseClone();
        clone.Regions = Regions?.Where(r => r != null).ToList() ?? new();
        clone.Calibration = Calibration?.ToArray() ?? Array.Empty<double>();
        return clone;
    }
}

/// <summary>Percentage scores. Tiles contains significant cells in row-major order, starting at zero.</summary>
public record SmartResult(bool Changed, double Score, double Threshold, int[] Tiles, int ActiveTiles);

/// <summary>
/// Per-camera, single-consumer detector. Compare never advances the saved-image reference.
/// Accept only after a successful save. Enablement and forced saves are scheduler decisions.
/// This measures luminance and texture, not object identity. Equal-luminance color changes
/// and details smaller than the sampling lattice may be missed.
/// </summary>
public sealed class SmartDetector
{
    const int Columns = 8, Rows = 6, Tiles = Columns * Rows, Cell = 20;
    const int W = Columns * Cell, H = Rows * Cell, N = W * H;
    const int Window = Cell / 2, WindowsPerRow = W / Window;
    static readonly double[] Levels = { 2.4, 12, 6, 2.8, 1.2, 0.45 };
    readonly SmartOptions settings;
    readonly double[] floor = new double[Tiles], adaptation = new double[Tiles];
    readonly double[] tileScores = new double[Tiles], sampleCounts = new double[Tiles];
    // Fixed-size ring used by a separate detector during the ten-second calibration.
    readonly double[,] samples = new double[Tiles, 128];
    int sampleCount, cursor;
    readonly float[] raw = new float[N];
    float[] candidate = new float[N], reference = new float[N];
    bool baseline, pending;
    SamplingPlan? plan;
    readonly bool automatic;

    public SmartDetector(SmartOptions options)
    {
        settings = options.Copy();
        if (settings.Sensitivity is < 0 or > 5) settings.Sensitivity = 0;
        if (!double.IsFinite(settings.CustomThreshold)) settings.CustomThreshold = 0;
        automatic = settings.CustomThreshold <= 0 && settings.Sensitivity == 0;
        if (settings.Calibration.Length == Tiles)
            for (int i = 0; i < Tiles; i++)
                if (double.IsFinite(settings.Calibration[i])) floor[i] = Math.Clamp(settings.Calibration[i], 0, 6);
    }

    // Union of all inclusions (whole frame by default), minus the union of exclusions.
    // Divide along every rectangle edge so even nested or overlapping masks are exact.
    readonly record struct Box(double Left, double Top, double Right, double Bottom, bool Remove);
    static Box[] Boxes(IReadOnlyList<SmartRegion> regions)
    {
        static double Clip(double x) => Math.Clamp(x, 0, 1);
        var boxes = new List<Box>();
        bool include = false;
        foreach (var r in regions)
        {
            if (r == null) continue;
            if (!r.Exclude) include = true;
            if (!(r.Width > 0 && r.Height > 0 && double.IsFinite(r.Width) && double.IsFinite(r.Height))) continue;
            var b = new Box(Clip(r.X), Clip(r.Y), Clip(r.X+r.Width), Clip(r.Y+r.Height), r.Exclude);
            if (b.Right > b.Left && b.Bottom > b.Top) boxes.Add(b);
        }
        if (!include) boxes.Add(new(0, 0, 1, 1, false));
        return boxes.ToArray();
    }

    static bool Selected(Box[] boxes, double x, double y)
    {
        bool inside = false;
        foreach (var b in boxes)
            if (x >= b.Left && x < b.Right && y >= b.Top && y < b.Bottom)
            {
                if (b.Remove) return false;
                inside = true;
            }
        return inside;
    }

    public static bool HasArea(IReadOnlyList<SmartRegion> regions)
    {
        var boxes = Boxes(regions);
        var xs = boxes.SelectMany(b => new[] { b.Left, b.Right }).Distinct().Order().ToArray();
        var ys = boxes.SelectMany(b => new[] { b.Top, b.Bottom }).Distinct().Order().ToArray();
        for (int y = 1; y < ys.Length; y++)
            for (int x = 1; x < xs.Length; x++)
                if (Selected(boxes, (xs[x-1]+xs[x])/2, (ys[y-1]+ys[y])/2)) return true;
        return false;
    }

    // Cut sampling bins at source-pixel mask boundaries BEFORE averaging. A change
    // inside an exclusion cannot leak into normalization, blur, SSIM or calibration.
    sealed class SamplingPlan
    {
        readonly record struct Patch(int Start, int End, int Row, int Bottom, int Index);
        readonly List<Patch> patches = new();
        public readonly int Width, Height;
        public readonly float[] Weight = new float[N];
        public readonly int Active;
        public readonly double Area;
        static int[] Edges(int length, int cells, IEnumerable<double> boundaries)
        {
            int Cut(double value) => Math.Clamp((int)Math.Ceiling(value * length - 0.5), 0, length);
            return boundaries.Select(Cut).Concat(Enumerable.Range(0, cells+1).Select(i => Cut((double)i / cells)))
                .Distinct().Order().ToArray();
        }

        public SamplingPlan(int width, int height, Box[] boxes)
        {
            Width = width;
            Height = height;
            var xs = Edges(width, W, boxes.SelectMany(b => new[]{ b.Left, b.Right }));
            var ys = Edges(height, H, boxes.SelectMany(b => new[]{ b.Top, b.Bottom }));
            var valid = new bool[Tiles];
            for (int j = 1; j < ys.Length; j++)
            for (int i = 1; i < xs.Length; i++)
            {
                int x = xs[i-1], y = ys[j-1];
                double cx = (x+0.5)/width, cy = (y+0.5)/height;
                if (!Selected(boxes, cx, cy)) continue;
                int column = (int)(cx*W), row = (int)(cy*H);
                int index = row*W + column;
                patches.Add(new(x, xs[i], y, ys[j], index));
                float weight = (xs[i]-x) * (ys[j]-y);
                Weight[index] += weight;
                Area += weight;
                valid[row / Cell * Columns + column / Cell] = true;
            }
            Active = valid.Count(b => b);
        }

        public void Read(BitmapSource frame, float[] values)
        {
            Array.Clear(values);
            if (Active == 0) return;
            var format = frame.Format;
            int bytes = format == PixelFormats.Gray8 ? 1 : format == PixelFormats.Bgr24 ? 3 : 4;
            if (bytes == 4 && format != PixelFormats.Bgr32 && format != PixelFormats.Bgra32 && format != PixelFormats.Pbgra32)
                frame = new FormatConvertedBitmap(frame, PixelFormats.Bgr32, null, 0);
            int stride = checked(Width * bytes), length = checked(stride * Height);
            var data = ArrayPool<byte>.Shared.Rent(length);
            try
            {
                frame.CopyPixels(data, stride, 0);
                foreach (var p in patches)
                {
                    int w = p.End - p.Start, h = p.Bottom - p.Row;
                    // At most 16 stratified samples per regular bin, even for UHD.
                    int nx = Math.Min(w, 4), ny = Math.Min(h, 4), sum = 0;
                    for (int j = 0; j < ny; j++)
                    {
                        int row = (p.Row + (2*j+1)*h/(2*ny)) * stride;
                        for (int i = 0; i < nx; i++)
                        {
                            int k = row + (p.Start + (2*i+1)*w/(2*nx)) * bytes;
                            sum += bytes == 1 ? data[k]*256 : 29*data[k]+150*data[k+1]+77*data[k+2];
                        }
                    }
                    values[p.Index] += (float)sum * w * h / (256 * nx * ny);
                }
                for (int i = 0; i < N; i++) if (Weight[i] > 0) values[i] /= Weight[i];
            }
            finally { ArrayPool<byte>.Shared.Return(data); }
        }
    }

    static void Smooth(float[] input, float[] output, float[] weights)
    {
        // Mask-normalized binomial blur. Do not import blank values at ROI edges.
        for (int y = 0; y < H; y++)
        for (int x = 0; x < W; x++)
        {
            int index = y*W + x;
            if (weights[index] == 0) { output[index] = 0; continue; }
            float sum = 0, total = 0;
            for (int yy = Math.Max(0,y-1); yy <= Math.Min(H-1,y+1); yy++)
            for (int xx = Math.Max(0,x-1); xx <= Math.Min(W-1,x+1); xx++)
            {
                int k = yy*W + xx;
                float a = weights[k] * (xx == x ? 2 : 1) * (yy == y ? 2 : 1);
                sum += input[k] * a;
                total += a;
            }
            output[index] = sum / total;
        }
    }

    (double gain, double offset) Lighting(SamplingPlan p)
    {
        if (!settings.IgnoreLighting) return (1, 0);
        Span<double> histogram = stackalloc double[511];
        histogram.Clear();
        for (int i = 0; i < N; i++)
            if (p.Weight[i] > 0)
                histogram[Math.Clamp((int)Math.Round(candidate[i]-reference[i])+255, 0, 510)] += p.Weight[i];
        double count = 0;
        int shift = 0;
        for (int i = 0; i < histogram.Length; i++)
        {
            count += histogram[i];
            if (count >= p.Area*0.5) { shift = i-255; break; }
        }
        // Fit gain only on an inlier majority around the robust median shift.
        // Limits prevent an unrelated scene from being "explained" by exposure.
        double sx=0, sy=0, sxx=0, sxy=0, mass=0;
        for (int i = 0; i < N; i++)
        {
            double a=reference[i], b=candidate[i], w=p.Weight[i];
            if (w<=0 || Math.Abs(b-a-shift)>22 || a<4 || b<4 || a>251 || b>251) continue;
            sx+=a*w; sy+=b*w; sxx+=a*a*w; sxy+=a*b*w; mass+=w;
        }
        if (mass < p.Area*0.55 || sxx - sx*sx/mass < mass*100)
            return (1,Math.Clamp(shift,-60,60));
        double gain = Math.Clamp((sxy - sx*sy/mass)/(sxx - sx*sx/mass),0.8,1.25);
        return (gain, Math.Clamp((sy - sx*gain)/mass,-60,60));
    }

    struct Moments
    {
        public double Mass, X, Y, XX, YY, XY, Support, Difference;
        public void Add(double x, double y, double w, double deadband)
        {
            Mass += w; X += w*x; Y += w*y; XX += w*x*x; YY += w*y*y; XY += w*x*y;
            double delta = Math.Max(0, Math.Abs(y-x) - deadband);
            Support += w * Math.Min(1,delta/18);
            Difference += w * Math.Min(1,delta/85);
        }

        public readonly double Score()
        {
            // Local SSIM (K1=.01, K2=.03, L=255), modulated by residual
            // support to suppress isolated noisy pixels in otherwise flat areas.
            const double C1 = 6.5025, C2 = 58.5225;
            double x=X/Mass, y=Y/Mass;
            double vx=Math.Max(0,XX/Mass-x*x), vy=Math.Max(0,YY/Mass-y*y), cov=XY/Mass-x*y;
            double ssim = ((2*x*y+C1)*(2*cov+C2)) / ((x*x+y*y+C1)*(vx+vy+C2));
            return 100 * (0.6 * Math.Clamp(1-ssim,0,1) * Math.Min(1, 2*Support/Mass)
                + 0.4 * Difference/Mass);
        }
    }

    public SmartResult Compare(BitmapSource frame)
    {
        if (plan == null || plan.Width != frame.PixelWidth || plan.Height != frame.PixelHeight)
        {
            plan = new SamplingPlan(frame.PixelWidth, frame.PixelHeight, Boxes(settings.Regions));
            baseline = false;
            sampleCount = cursor = 0;
            Array.Clear(adaptation);
        }
        var p = plan;
        pending = false;
        p.Read(frame, settings.Denoise ? raw : candidate);
        if (settings.Denoise) Smooth(raw, candidate, p.Weight);
        double threshold = settings.CustomThreshold > 0 ? Math.Clamp(settings.CustomThreshold,0.01,100) : Levels[settings.Sensitivity];
        if (p.Active == 0) return new(false,0,threshold,Array.Empty<int>(),0);
        pending = true;
        if (!baseline) return new(true,100,threshold,Array.Empty<int>(),p.Active);
        var (gain,offset) = Lighting(p);
        Span<Moments> windows = stackalloc Moments[WindowsPerRow * (H/Window)];
        windows.Clear();
        Array.Clear(tileScores);
        Array.Clear(sampleCounts);
        double deadband = settings.Denoise ? 2.0 : 0;
        for (int y = 0; y < H; y++)
        for (int x = 0; x < W; x++)
        {
            int i = y*W + x;
            if (p.Weight[i] == 0) continue;
            var normalized = Math.Clamp(reference[i]*gain + offset,0,255);
            windows[y/Window * WindowsPerRow + x/Window].Add(normalized, candidate[i], p.Weight[i], deadband);
        }
        for (int k = 0; k < windows.Length; k++)
        {
            var window = windows[k];
            if (window.Mass == 0) continue;
            int tile = k/WindowsPerRow/2*Columns + k%WindowsPerRow/2;
            tileScores[tile] += window.Score() * window.Mass;
            sampleCounts[tile] += window.Mass;
        }

        double total = 0, peak = 0;
        var hits = new List<int>();
        for (int i = 0; i < Tiles; i++)
        {
            if (sampleCounts[i] == 0) continue;
            double observed = tileScores[i] / sampleCounts[i];
            samples[i, cursor] = observed;
            // Adapt only in Auto. Learn from quiet observations, never promote
            // movement into a new image reference, and never absorb an event.
            double penalty = automatic ? floor[i] + adaptation[i] : 0;
            double score = Math.Clamp(observed - penalty, 0, 100);
            if (automatic && score < threshold * 0.55)
                adaptation[i] = Math.Clamp(0.96*adaptation[i] + 0.04*Math.Max(0, observed-floor[i]),0,0.65);
            total += score*sampleCounts[i];
            peak = Math.Max(peak, score);
            if (score >= threshold) hits.Add(i);
        }
        cursor = (cursor+1) % samples.GetLength(1);
        sampleCount = Math.Min(sampleCount+1, samples.GetLength(1));
        double result = settings.Local ? peak : total/p.Area;
        return new(result >= threshold, result, threshold, hits.ToArray(), p.Active);
    }

    public void Accept()
    {
        if (!pending) return;
        (reference,candidate) = (candidate,reference);
        pending = false;
        baseline = true;
    }

    /// <summary>
    /// Use a separate detector for a ten-second still-scene capture; Compare and
    /// Accept each frame. A robust per-tile upper noise estimate rejects brief
    /// movement. Never produces an unbounded threshold for a moving background.
    /// </summary>
    public double[] Calibrate()
    {
        var result = new double[Tiles];
        if (sampleCount == 0) return result;
        var values = new double[sampleCount];
        for (int i = 0; i < Tiles; i++)
        {
            if (sampleCounts[i] == 0) continue;
            for (int j = 0; j < sampleCount; j++) values[j] = samples[i,j];
            Array.Sort(values);
            double median = values[(sampleCount-1)/2];
            for (int j = 0; j < sampleCount; j++) values[j] = Math.Abs(values[j]-median);
            Array.Sort(values);
            double mad = values[(sampleCount-1)/2];
            result[i] = Math.Clamp(median + 3.5*mad,0,6);
        }
        return result;
    }
}
