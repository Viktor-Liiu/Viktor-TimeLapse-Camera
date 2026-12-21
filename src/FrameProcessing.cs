using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Viktor;

// WPF imaging creates thread-affine Dispatcher infrastructure even for a bitmap
// that is immediately frozen. Never create it on transient frame-server threads.
// Each camera awaits its work, so a slow encoder cannot queue a stream of frames.
internal static class FrameProcessing
{
    static readonly object gate = new();
    static Task<Dispatcher>? lane;
    static Task<Dispatcher> GetDispatcher()
    {
        lock(gate)
        {
            // Creating the very first hidden window can itself fail under
            // pressure. Allow a later scheduled retry to initialize the lane.
            if (lane == null || lane.IsFaulted || (lane.IsCompletedSuccessfully && lane.Result.HasShutdownStarted))
                lane = Start();
            return lane;
        }
    }
    static Task<Dispatcher> Start()
    {
        var ready = new TaskCompletionSource<Dispatcher>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { ready.TrySetResult(Dispatcher.CurrentDispatcher); }
            catch (Exception e) { ready.TrySetException(e); return; }
            Dispatcher.Run();
        }) { IsBackground = true, Name = "Camera image processing" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return ready.Task;
    }

    internal static async Task<T> Run<T>(Func<T> work)
    {
        var dispatcher = await GetDispatcher().ConfigureAwait(false);
        if (dispatcher.CheckAccess()) return work();
        return await dispatcher.InvokeAsync(work).Task.ConfigureAwait(false);
    }

    // Network reads never run on the camera dispatcher. Keep WPF work on its
    // stable thread, including thumbnails requested by multi-camera tiles.
    internal static Task<BitmapSource> DecodeAsync(string path, int width, CancellationToken token) =>
        Task.Run(async () =>
        {
            await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
                65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
            if (file.Length > 128 * 1024 * 1024) throw new InvalidDataException("JPEG exceeds 128 MiB.");
            using var encoded = new MemoryStream(checked((int)file.Length));
            await file.CopyToAsync(encoded, token).ConfigureAwait(false);
            encoded.Position = 0;
            return await Run<BitmapSource>(() =>
            {
                token.ThrowIfCancellationRequested();
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                image.StreamSource = encoded;
                image.DecodePixelWidth = width;
                image.EndInit();
                image.Freeze();
                return image;
            }).ConfigureAwait(false);
        }, token);
}

internal static class CaptureErrors
{
    [DllImport("user32.dll")] static extern uint GetGuiResources(IntPtr process, uint flags);

    internal static bool LowResources(Exception? e)
    {
        for (; e != null; e = e.InnerException)
        {
            if (e is OutOfMemoryException) return true;
            int code = e is Win32Exception w ? w.NativeErrorCode : e.HResult;
            if ((code & 0xffff0000) == 0x80070000) code &= 0xffff;
            if (code is 8 or 14 or 1450 or 1453 or 1455 or 1816) return true;
        }
        return false;
    }

    internal static int RetrySeconds(int failures, bool resources)
        => resources ? Math.Min(300, 30 << Math.Clamp(failures-1, 0, 4)) : 10;

    // Log aggregate counters locally. Do not retain a failed frame or device object.
    internal static string Describe(Exception error)
    {
        string info = error.GetType().Name + $" 0x{error.HResult:X8}";
        if (error is Win32Exception w) info += $" Win32={w.NativeErrorCode}";
        try
        {
            using var p = Process.GetCurrentProcess();
            info += $" private={p.PrivateMemorySize64/1048576}MiB handles={p.HandleCount} USER={GetGuiResources(p.Handle,1)} GDI={GetGuiResources(p.Handle,0)}";
        }
        catch { }
        return info;
    }
}
