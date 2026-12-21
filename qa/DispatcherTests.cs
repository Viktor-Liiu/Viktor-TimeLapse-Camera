using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Viktor;

internal static class DispatcherTests
{
    public static async Task Run()
    {
        int? processingThread = null;
        for (int i = 0; i < 30; i++)
        {
            byte sample = (byte)(i + 1);
            var finished = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            var callback = new Thread(() =>
            {
                try
                {
                    var result = FrameProcessing.Run(() =>
                    {
                        if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
                            throw new InvalidOperationException("Image conversion requires an STA thread.");
                        var bitmap = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Gray8, null, new[] { sample }, 1);
                        bitmap.Freeze();
                        return (Bitmap: bitmap, ThreadId: Environment.CurrentManagedThreadId);
                    }).GetAwaiter().GetResult();

                    if (Dispatcher.FromThread(Thread.CurrentThread) != null)
                        throw new InvalidOperationException("A transient capture thread acquired a WPF Dispatcher.");
                    var pixel = new byte[1];
                    result.Bitmap.CopyPixels(pixel, 1, 0);
                    if (!result.Bitmap.IsFrozen || pixel[0] != sample)
                        throw new InvalidOperationException("The frozen frame could not be read on the calling thread.");
                    finished.TrySetResult(result.ThreadId);
                }
                catch (Exception ex) { finished.TrySetException(ex); }
            }) { IsBackground = true };

            callback.SetApartmentState(ApartmentState.MTA);
            callback.Start();
            int threadId = await finished.Task.WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
            processingThread ??= threadId;
            if (threadId != processingThread)
                throw new InvalidOperationException("Image conversion moved between WPF Dispatcher threads.");
        }
    }
}
