using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Windows.Devices.Enumeration;
using Windows.Graphics.Imaging;
using Windows.Media.Capture;
using Windows.Media.Capture.Frames;
using Windows.Media.MediaProperties;

namespace Viktor;

public record CamDevice(string Id, string Name);

/// <summary>One live video stream. No microphone, no recording to disk.</summary>
public sealed class CamSession : IAsyncDisposable
{
    private MediaCapture? capture;
    private MediaFrameReader? reader;
    private readonly SemaphoreSlim state = new(1, 1);
    private readonly CancellationTokenSource lifetime = new();
    private readonly SemaphoreSlim frames = new(1, 1);
    private readonly object arrivalGate = new();
    private TaskCompletionSource<MediaFrameReference>? waitingFrame;
    private int releaseRequested;
    private long readyAt;
    private bool disposed;
    private volatile string? failure;
    public int Width { get; private set; }
    public int Height { get; private set; }

    public static async Task<List<CamDevice>> DevicesAsync()
    {
        var list = await DeviceInformation.FindAllAsync(DeviceClass.VideoCapture)
            .AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        return list.Where(d => d.IsEnabled).Select(d => new CamDevice(d.Id, d.Name)).ToList();
    }

    public static bool OtherAppActive() => CameraActivity.Busy;

    private static void CheckFree()
    {
        if (OtherAppActive()) throw new IOException("Another application is using a camera.");
    }

    private static async Task<MediaCapture> ConnectAsync(string id, MediaCaptureSharingMode sharing)
    {
        // First use of MediaCapture must be made from the app's STA, even when
        // the caller is a background job started by the scheduler.
        var ui = System.Windows.Application.Current?.Dispatcher;
        if (ui != null && !ui.CheckAccess())
            return await ui.InvokeAsync(() => ConnectAsync(id, sharing)).Task.Unwrap();

        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        await CameraActivity.Ready;
        CheckFree();
        var cam = new MediaCapture();
        try
        {
            var settings = new MediaCaptureInitializationSettings
            {
                VideoDeviceId = id,
                StreamingCaptureMode = StreamingCaptureMode.Video,
                SharingMode = sharing,
                MemoryPreference = MediaCaptureMemoryPreference.Cpu
            };
            await cam.InitializeAsync(settings).AsTask().WaitAsync(TimeSpan.FromSeconds(12));
            CheckFree();
            return cam;
        }
        catch { cam.Dispose(); throw; }
    }

    private sealed record Option(MediaFrameSource Source, MediaFrameFormat Format)
    {
        public int W => (int)Format.VideoFormat.Width;
        public int H => (int)Format.VideoFormat.Height;
        public string Size => FormattableString.Invariant($"{W}x{H}");
        public double Fps => Format.FrameRate.Numerator / (double)Math.Max(Format.FrameRate.Denominator, 1u);
        public bool Current => Source.CurrentFormat?.VideoFormat is { } f && f.Width == W && f.Height == H;
    }

    private static List<Option> Options(MediaCapture cam) =>
        cam.FrameSources.Values
            .Where(s => s.Info.SourceKind == MediaFrameSourceKind.Color &&
                   s.Info.MediaStreamType is MediaStreamType.VideoRecord or MediaStreamType.VideoPreview)
            .SelectMany(s => s.SupportedFormats
                .Where(f => f.VideoFormat is { Width: > 0, Height: > 0 })
                .Select(f => new Option(s, f)))
            .OrderByDescending(o => (long)o.W * o.H)
            .ThenByDescending(o => o.Current)
            .ThenByDescending(o => o.Source.Info.MediaStreamType == MediaStreamType.VideoRecord)
            .ThenBy(o => Math.Abs(o.Fps - 15))
            .ToList();

    /// <summary>Read published metadata without opening a device or starting a stream.</summary>
    public static async Task<List<string>> ProfileSizesAsync(string id)
    {
        var groups = await MediaFrameSourceGroup.FindAllAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(8));
        return groups.SelectMany(g => g.SourceInfos)
            .Where(s => string.Equals(id, s.DeviceInformation?.Id, StringComparison.OrdinalIgnoreCase) &&
                s.SourceKind == MediaFrameSourceKind.Color &&
                s.MediaStreamType is MediaStreamType.VideoRecord or MediaStreamType.VideoPreview)
            .SelectMany(s => s.VideoProfileMediaDescription ?? Array.Empty<MediaCaptureVideoProfileMediaDescription>())
            .Where(d => d.Width > 0 && d.Height > 0)
            .OrderByDescending(d => (long)d.Width * d.Height)
            .Select(d => FormattableString.Invariant($"{d.Width}x{d.Height}"))
            .Distinct().ToList();
    }

    public static async Task<List<string>> FormatsAsync(string id)
    {
        try
        {
            var profiles = await ProfileSizesAsync(id);
            if (profiles.Count > 0) return profiles;
        }
        catch (Exception e) when (e is COMException or TimeoutException or NotSupportedException) { }
        // Fall back for drivers which don't publish profiles. No video is started.
        using var cam = await ConnectAsync(id, MediaCaptureSharingMode.SharedReadOnly);
        return Options(cam).Select(o => o.Size).Distinct().ToList();
    }

    public async Task OpenAsync(string id, string resolution)
    {
        await state.WaitAsync();
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (capture != null) throw new InvalidOperationException("Camera already open.");
            CameraActivity.Contention += YieldCamera;
            try
            {
                // SharedReadOnly leaves all controls available to other apps. Windows
                // only allows a different *sensor* format in ExclusiveControl mode.
                // No upscaling: if an exact requested format cannot be set, fail.
                capture = await ConnectAsync(id, MediaCaptureSharingMode.SharedReadOnly);
                var options = Options(capture);
                string? target = string.IsNullOrWhiteSpace(resolution) ?
                    options.FirstOrDefault()?.Size : resolution;
                // Some drivers expose only the current mode to a read-only client.
                // Recheck requested modes on the control session before ruling them out.
                var choice = options.FirstOrDefault(o => o.Size == target && o.Current);
                if (choice == null)
                {
                    capture.Dispose();
                    capture = null;
                    CheckFree();
                    lifetime.Token.ThrowIfCancellationRequested();
                    capture = await ConnectAsync(id, MediaCaptureSharingMode.ExclusiveControl);
                    var native = Options(capture);
                    target ??= native.FirstOrDefault()?.Size;
                    var candidates = native.Where(o => o.Size == target);
                    Exception? lastError = null;
                    foreach (var opt in candidates)
                    {
                        CheckFree();
                        lifetime.Token.ThrowIfCancellationRequested();
                        try
                        {
                            if (!opt.Current)
                                await opt.Source.SetFormatAsync(opt.Format).AsTask().WaitAsync(TimeSpan.FromSeconds(6));
                            if (opt.Current) { choice = opt; break; }
                        }
                        catch (COMException e) { lastError = e; }
                    }
                    if (choice == null)
                        throw new IOException("Could not set camera resolution: " + target, lastError);
                }
                Width = choice.W;
                Height = choice.H;
                capture.Failed += OnFailed;
                CheckFree();
                lifetime.Token.ThrowIfCancellationRequested();
                reader = await capture.CreateFrameReaderAsync(choice.Source, MediaEncodingSubtypes.Bgra8)
                    .AsTask().WaitAsync(TimeSpan.FromSeconds(8));
                reader.AcquisitionMode = MediaFrameReaderAcquisitionMode.Realtime;
                reader.FrameArrived += OnFrameArrived;
                var status = await reader.StartAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
                if (status != MediaFrameReaderStartStatus.Success)
                    throw new IOException("Camera stream: " + status);
                CheckFree();
                lifetime.Token.ThrowIfCancellationRequested();
                // Let the driver's automatic exposure, white balance and focus settle.
                readyAt = Environment.TickCount64 + 1200;
            }
            catch
            {
                await CloseCoreAsync();
                throw;
            }
        }
        finally { state.Release(); }
    }

    private void OnFailed(MediaCapture sender, MediaCaptureFailedEventArgs error)
    {
        failure = error.Message;
        YieldCamera();
    }

    private void YieldCamera()
    {
        if (Interlocked.Exchange(ref releaseRequested, 1) == 0)
            _ = Task.Run(async () => await DisposeAsync());
    }

    private void OnFrameArrived(MediaFrameReader sender, MediaFrameArrivedEventArgs args)
    {
        // WinRT can use a fresh callback thread for each notification. Only
        // transfer ownership of the native frame here. WPF objects belong on
        // our long-lived image-processing dispatcher.
        lock (arrivalGate)
        {
            var waiter = waitingFrame;
            if (waiter == null || waiter.Task.IsCompleted) return;
            try
            {
                var frame = sender.TryAcquireLatestFrame();
                if (frame != null && !waiter.TrySetResult(frame))
                    frame.Dispose(); // Cancellation won the handoff.
            }
            catch (Exception ex) { waiter.TrySetException(ex); }
        }
    }

    private async Task<MediaFrameReference> NextFrameAsync(CancellationToken token)
    {
        var waiter = new TaskCompletionSource<MediaFrameReference>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = token.Register(() => waiter.TrySetCanceled(token));
        lock (arrivalGate) waitingFrame = waiter;
        try { return await waiter.Task.ConfigureAwait(false); }
        finally { lock (arrivalGate) waitingFrame = null; }
    }

    public Task<BitmapSource> FrameAsync(CancellationToken token) => FrameAsync(token, false);
    public Task<BitmapSource> AnalysisFrameAsync(CancellationToken token) => FrameAsync(token, true);

    private async Task<BitmapSource> FrameAsync(CancellationToken token, bool small)
    {
        if (failure != null) throw new IOException(failure);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token);
        var ct = cancel.Token;
        await frames.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var active = reader ?? throw new InvalidOperationException("Camera is not open.");
            long wait = readyAt - Environment.TickCount64;
            if (wait > 0) await Task.Delay((int)wait, ct).ConfigureAwait(false);
            CheckFree();
            // A frame queued before the current request must not become a new photo.
            using (active.TryAcquireLatestFrame()) { }
            using var pixels = await ReadPixelsAsync(ct, small).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            var image = await pixels.CreateImageAsync(ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            CheckFree();
            return image;
        }
        catch (OperationCanceledException) when (failure != null) { throw new IOException(failure); }
        finally { frames.Release(); }
    }

    private async Task<FramePixels> ReadPixelsAsync(CancellationToken token, bool small)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(7));
        try
        {
            while (true)
            {
                using var frame = await NextFrameAsync(deadline.Token).ConfigureAwait(false);
                deadline.Token.ThrowIfCancellationRequested();
                using var bitmap = frame.VideoMediaFrame?.SoftwareBitmap;
                if (bitmap == null) continue;
                if (bitmap.PixelWidth != Width || bitmap.PixelHeight != Height)
                    throw new IOException("The camera stream changed resolution.");
                return FramePixels.Copy(bitmap,small);
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested && deadline.IsCancellationRequested)
        {
            throw new TimeoutException("Timed out waiting for a camera frame.");
        }
    }

    internal sealed class FramePixels : IDisposable
    {
        private readonly byte[] bytes;
        private readonly int width, height, stride;

        private FramePixels(int width, int height)
        {
            this.width = width;
            this.height = height;
            stride = checked(width * 4);
            bytes = ArrayPool<byte>.Shared.Rent(checked(stride * height));
        }

        internal static FramePixels Copy(SoftwareBitmap bitmap, bool small=false)
        {
            using var converted = bitmap.BitmapPixelFormat == BitmapPixelFormat.Bgra8 ? null :
                SoftwareBitmap.Convert(bitmap, BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore);
            var source = converted ?? bitmap;
            if (small && Math.Max(source.PixelWidth,source.PixelHeight)>320)
                return Thumbnail(source);
            var pixels = new FramePixels(source.PixelWidth, source.PixelHeight);
            try
            {
                source.CopyToBuffer(pixels.bytes.AsBuffer(0, pixels.stride * pixels.height));
                return pixels;
            }
            catch { pixels.Dispose(); throw; }
        }

        // Keep the sensor's chosen resolution for photos. Between photos, copy a
        // bounded preview to WPF without creating a second full-resolution bitmap.
        private static FramePixels Thumbnail(SoftwareBitmap source)
        {
            int w=source.PixelWidth, h=source.PixelHeight, longest=Math.Max(w,h);
            var output=new FramePixels(Math.Max(1,(int)(320L*w/longest)),Math.Max(1,(int)(320L*h/longest)));
            int size=checked(w*h*4);
            var native=ArrayPool<byte>.Shared.Rent(size);
            try
            {
                source.CopyToBuffer(native.AsBuffer(0,size));
                for(int y=0;y<output.height;y++)
                {
                    int sy=(2*y+1)*h/(2*output.height);
                    for(int x=0;x<output.width;x++)
                    {
                        int sx=(2*x+1)*w/(2*output.width);
                        int src=4*(sy*w+sx), dst=y*output.stride+4*x;
                        output.bytes[dst]=native[src];output.bytes[dst+1]=native[src+1];
                        output.bytes[dst+2]=native[src+2];output.bytes[dst+3]=255;
                    }
                }
                return output;
            }
            catch { output.Dispose(); throw; }
            finally { ArrayPool<byte>.Shared.Return(native); }
        }

        // Await the dispatcher operation itself so cancellation cannot return the
        // rented buffer while the dispatcher is still copying from it.
        internal Task<BitmapSource> CreateImageAsync(CancellationToken token) =>
            FrameProcessing.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null, bytes, stride);
                image.Freeze();
                return image;
            });

        public void Dispose() => ArrayPool<byte>.Shared.Return(bytes);
    }

    private async Task CloseCoreAsync()
    {
        if (disposed) return;
        disposed = true;
        CameraActivity.Contention -= YieldCamera;
        lifetime.Cancel();
        // Cancellation wakes a pending native-frame wait. Let its owner finish
        // copying and releasing the acquired frame before tearing down the reader.
        await frames.WaitAsync().ConfigureAwait(false);
        try { await ReleaseDevicesAsync().ConfigureAwait(false); }
        finally { frames.Release(); }
    }

    private async Task ReleaseDevicesAsync()
    {
        var oldReader = reader;
        reader = null;
        var oldCapture = capture;
        capture = null;
        if (oldReader != null)
        {
            try { oldReader.FrameArrived -= OnFrameArrived; } catch { }
            try { await oldReader.StopAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); }
            catch { /* A disconnected camera can already have stopped. */ }
            try { oldReader.Dispose(); } catch { }
        }
        if (oldCapture != null)
        {
            try { oldCapture.Failed -= OnFailed; } catch { }
            try { oldCapture.Dispose(); } catch { }
        }
    }

    public async ValueTask DisposeAsync()
    {
        lifetime.Cancel();
        await state.WaitAsync().ConfigureAwait(false);
        try { await CloseCoreAsync().ConfigureAwait(false); }
        finally { state.Release(); }
    }
}

// Media Foundation provides per-process camera activity independently of the
// camera streams. The consent store also covers clients outside Frame Server.
internal static class CameraActivity
{
    private static readonly string OwnPath = (Environment.ProcessPath ?? "").Replace('\\', '#');
    private static readonly long BootTime = DateTime.UtcNow.AddMilliseconds(-Environment.TickCount64 - 5000).ToFileTimeUtc();
    private static volatile bool otherStreaming;
    private static IMonitor? monitor;
    private static readonly object Gate = new();
    private static long lastCheck = -1000;
    private static bool registryBusy;
    internal static event Action? Contention;
    internal static readonly Task Ready = Task.Run(StartAsync);

    internal static bool Busy
    {
        get
        {
            if (otherStreaming) return true;
            lock (Gate)
            {
                if (Environment.TickCount64 - lastCheck >= 300)
                {
                    lastCheck = Environment.TickCount64;
                    registryBusy = RegistryBusy();
                }
                return registryBusy;
            }
        }
    }

    private static bool RegistryBusy()
    {
        try
        {
            using var root = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\webcam");
            if (root == null) return false;
            foreach (var name in root.GetSubKeyNames())
            {
                using var app = root.OpenSubKey(name);
                if (app == null) continue;
                if (!name.Equals("NonPackaged", StringComparison.OrdinalIgnoreCase))
                {
                    if (Active(app)) return true;
                    continue;
                }
                foreach (var path in app.GetSubKeyNames())
                {
                    if (string.Equals(path, OwnPath, StringComparison.OrdinalIgnoreCase)) continue;
                    using var exe = app.OpenSubKey(path);
                    if (exe != null && Active(exe)) return true;
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        return false;
        static bool Active(RegistryKey key) =>
            key.GetValue("LastUsedTimeStart") is long start && start >= BootTime &&
            key.GetValue("LastUsedTimeStop") is long stop && stop == 0;
    }

    private static async Task StartAsync()
    {
        bool started = false;
        try
        {
            MFStartup(0x00020070, 0);
            started = true;
            MFCreateSensorActivityMonitor(new ReportsCallback(), out var m);
            monitor = m;
            m.Start();
            AppDomain.CurrentDomain.ProcessExit += (_, _) => Shutdown();
            // Allow the initial asynchronous activity report to arrive.
            await Task.Delay(500).ConfigureAwait(false);
        }
        catch (Exception)
        {
            if (started) Shutdown();
            // Consent-store checks remain available without Frame Server.
        }
    }

    private static void Shutdown()
    {
        var m = Interlocked.Exchange(ref monitor, null);
        if (m != null)
        {
            try { m.Stop(); } catch { }
            try { ((IShutdown)m).Shutdown(); } catch { }
        }
        try { MFShutdown(); } catch { }
    }

    [DllImport("mfplat.dll", ExactSpelling = true, PreserveSig = false)]
    private static extern void MFStartup(uint version, uint flags);
    [DllImport("mfplat.dll", ExactSpelling = true, PreserveSig = false)]
    private static extern void MFShutdown();

    // Vtable order and interface IDs from the Windows SDK, mfidl.h.
    [DllImport("mfsensorgroup.dll", ExactSpelling = true, PreserveSig = false)]
    private static extern void MFCreateSensorActivityMonitor(
        [MarshalAs(UnmanagedType.Interface)] IReportsCallback callback, out IMonitor monitor);

    [ComImport, Guid("D0CEF145-B3F4-4340-A2E5-7A5080CA05CB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMonitor { void Start(); void Stop(); }
    [ComImport, Guid("97EC2EA4-0E42-4937-97AC-9D6D328824E1"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShutdown { void Shutdown(); }
    [ComVisible(true), Guid("DE5072EE-DBE3-46DC-8A87-B6F631194751"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IReportsCallback { void OnActivitiesReport(IReports reports); }
    [ComImport, Guid("683F7A5E-4A19-43CD-B1A9-DBF4AB3F7777"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IReports { void GetCount(out uint count); void GetActivityReport(uint i, out IReport report); }
    [ComImport, Guid("3E8C4BE1-A8C2-4528-90DE-2851BDE5FEAD"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IReport
    {
        void GetFriendlyName(IntPtr name, uint count, out uint length);
        void GetSymbolicLink(IntPtr path, uint count, out uint length);
        void GetProcessCount(out uint count);
        void GetProcessActivity(uint index, out IActivity activity);
    }
    [ComImport, Guid("39DC7F4A-B141-4719-813C-A7F46162A2B8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IActivity { void GetProcessId(out uint id); void GetStreamingState(out int active); }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    public sealed class ReportsCallback : IReportsCallback
    {
        public void OnActivitiesReport(IReports reports)
        {
            try
            {
                reports.GetCount(out uint count);
                var busy = false;
                for (uint i = 0; i < count && !busy; i++)
                {
                    reports.GetActivityReport(i, out var report);
                    report.GetProcessCount(out uint processes);
                    for (uint j = 0; j < processes && !busy; j++)
                    {
                        report.GetProcessActivity(j, out var process);
                        process.GetProcessId(out uint id);
                        if (id == Environment.ProcessId) continue;
                        process.GetStreamingState(out int active);
                        busy = active != 0;
                    }
                }
                otherStreaming = busy;
                if (busy) Contention?.Invoke();
            }
            catch { /* A device may have disconnected while reading its report. */ }
        }
    }
}
