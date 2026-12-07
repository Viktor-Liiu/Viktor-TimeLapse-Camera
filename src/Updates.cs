using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using static Viktor.UI;

namespace Viktor;

internal sealed record ReleaseInfo(Version Version, Uri Page, Uri Download, string Name, long Bytes, byte[] Digest);
internal sealed class UpdateOptions { public bool Automatic { get; set; } = true; }

// No credentials, telemetry, cookies or automatic redirects. The distribution repository is a build-time trust anchor.
internal static class ReleaseFeed
{
    internal const string Repository = "Viktor-Liiu/Viktor-TimeLapse-Camera";
    internal static string Releases => $"https://github.com/{Repository}/releases";
    internal static bool Configured => !Repository.StartsWith("GITHUB_", StringComparison.Ordinal);
    internal static readonly Version Installed = Version.Parse(typeof(ReleaseFeed).Assembly.GetName().Version!.ToString(3));
    internal static string Label(Version v) => v.ToString(v.Build == 0 ? 2 : 3);
    internal static readonly HttpClient Client = new(new SocketsHttpHandler {
        AllowAutoRedirect = false, UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(12),
        PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    }) { Timeout = Timeout.InfiniteTimeSpan, MaxResponseContentBufferSize = 2 * 1024 * 1024 };
    const string Semver = @"(0|[1-9][0-9]{0,8})\.(0|[1-9][0-9]{0,8})(?:\.(0|[1-9][0-9]{0,8}))?";
    internal static string Cache => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ViktorTimeLapse", "Updates");
    internal static bool IsInstalled => string.Equals(Environment.ProcessPath,
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "ViktorTimeLapse", "ViktorTimeLapse.exe"),
        StringComparison.OrdinalIgnoreCase);

    static HttpRequestMessage Get(Uri uri, string accept)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, uri);
        req.Headers.UserAgent.ParseAdd($"ViktorTimeLapse/{Label(Installed)}");
        req.Headers.Accept.ParseAdd(accept);
        return req;
    }

    internal static async Task<ReleaseInfo?> LatestAsync(HttpClient client, CancellationToken token)
    {
        using var request = Get(new Uri($"https://api.github.com/repos/{Repository}/releases/latest"), "application/vnd.github+json");
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseContentRead, token).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.OK) throw new HttpRequestException(null, null, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false));
        var r = json.RootElement;
        if (r.GetProperty("draft").GetBoolean() || r.GetProperty("prerelease").GetBoolean()) throw new InvalidDataException();
        string tag = r.GetProperty("tag_name").GetString() ?? "";
        if (!Regex.IsMatch(tag, @"\Av?" + Semver + @"\z")) throw new InvalidDataException();
        var numericTag = tag.TrimStart('v');
        var parsed = Version.Parse(numericTag);
        var version = new Version(parsed.Major, parsed.Minor, Math.Max(parsed.Build, 0));
        string page = $"{Releases}/tag/{tag}";
        if (r.GetProperty("html_url").GetString() != page) throw new InvalidDataException();
        if (version <= Installed) return null;
        var name = $"ViktorTimeLapse-{numericTag}-Setup.exe";
        var link = $"{Releases}/download/{tag}/{name}";
        var matches = r.GetProperty("assets").EnumerateArray().Where(a => a.GetProperty("name").GetString() == name).Take(2).ToList();
        if (matches.Count != 1) throw new InvalidDataException();
        var asset = matches[0];
        long size = asset.GetProperty("size").GetInt64();
        string digest = asset.GetProperty("digest").GetString() ?? "";
        if (asset.GetProperty("state").GetString() != "uploaded" || asset.GetProperty("browser_download_url").GetString() != link
            || size <= 0 || size > 1024L * 1024 * 1024 || !Regex.IsMatch(digest, @"\Asha256:[0-9a-fA-F]{64}\z"))
            throw new InvalidDataException();
        return new(version, new Uri(page), new Uri(link), name, size, Convert.FromHexString(digest[7..]));
    }

    static bool OfficialAsset(Uri uri) =>
        uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.UserInfo.Length == 0 && uri.Fragment.Length == 0 &&
        uri.Host == uri.IdnHost && uri.Host is "release-assets.githubusercontent.com" or "objects.githubusercontent.com" or "github-releases.githubusercontent.com";

    static async Task<HttpResponseMessage> OpenAsync(HttpClient client, ReleaseInfo info, CancellationToken token)
    {
        Uri url = info.Download;
        for (int i = 0; i < 5; i++)
        {
            using var req = Get(url, "application/octet-stream");
            var reply = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (reply.StatusCode == HttpStatusCode.OK) return reply;
            using (reply)
            {
                if ((int)reply.StatusCode is not (301 or 302 or 303 or 307 or 308)) throw new HttpRequestException(null, null, reply.StatusCode);
                if (reply.Headers.Location is not { } next || !OfficialAsset(next)) throw new InvalidDataException();
                url = next;
            }
        }
        throw new InvalidDataException();
    }

    static bool Linked(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
    static void RejectLinks(string folder)
    {
        if (Linked(folder) || Linked(Path.GetDirectoryName(folder)!)) throw new IOException();
    }

    internal static async Task<string> DownloadAsync(HttpClient client, ReleaseInfo info, string cache, IProgress<int> progress, CancellationToken token)
    {
        using var response = await OpenAsync(client, info, token).ConfigureAwait(false);
        if (response.Content.Headers.ContentLength is long size && size != info.Bytes) throw new InvalidDataException();
        await using var source = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        Directory.CreateDirectory(cache);
        RejectLinks(cache);
        var dir = Path.Combine(cache, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        RejectLinks(dir);
        string path = Path.Combine(dir, info.Name);
        try
        {
            await using var target = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072, true);
            long total = 0;
            int prior = -1;
            var buffer = new byte[131072];
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            while (true)
            {
                int read = await source.ReadAsync(buffer, token).ConfigureAwait(false);
                if (read == 0) break;
                total += read;
                if (total > info.Bytes) throw new InvalidDataException();
                hash.AppendData(buffer, 0, read);
                await target.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                int pct = (int)(100 * total / info.Bytes);
                if (pct != prior) progress.Report(prior = pct);
            }
            if (total != info.Bytes || !CryptographicOperations.FixedTimeEquals(hash.GetHashAndReset(), info.Digest)) throw new InvalidDataException();
            await target.FlushAsync(token).ConfigureAwait(false);
            return path;
        }
        catch { CleanFolder(dir); throw; }
    }

    // Hold a non-writable, non-deletable handle from the final on-disk check until CreateProcess returns.
    internal static async Task<FileStream> VerifyAsync(string path, ReleaseInfo info, CancellationToken token)
    {
        RejectLinks(Path.GetDirectoryName(path)!);
        if (Linked(path) || Path.GetFileName(path) != info.Name) throw new InvalidDataException();
        var guard = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 131072, true);
        try
        {
            if (guard.Length != info.Bytes || !CryptographicOperations.FixedTimeEquals(await SHA256.HashDataAsync(guard, token).ConfigureAwait(false), info.Digest))
                throw new InvalidDataException();
            return guard;
        }
        catch { guard.Dispose(); throw; }
    }

    internal static void CleanFolder(string dir)
    {
        try
        {
            if (!Guid.TryParseExact(Path.GetFileName(dir), "N", out _)) return;
            RejectLinks(dir);
            foreach (string file in Directory.EnumerateFiles(dir))
            {
                if (!Linked(file) && Regex.IsMatch(Path.GetFileName(file), @"\AViktorTimeLapse-" + Semver + @"-Setup\.exe\z")) File.Delete(file);
            }
            Directory.Delete(dir, false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    internal static void CleanCache(string cache)
    {
        try
        {
            if (!Directory.Exists(cache)) return;
            RejectLinks(cache);
            foreach (string dir in Directory.EnumerateDirectories(cache)) CleanFolder(dir);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

public partial class Shell
{
    readonly UpdateOptions updateOptions = Hub.Load<UpdateOptions>("updates");
    readonly DispatcherTimer updateClock = new() { Interval = TimeSpan.FromSeconds(30) };
    DateTime updateDue;
    string updateState = "up.idle";
    ReleaseInfo? pendingRelease;
    bool checkingUpdates, offeringUpdate, installingUpdate;
    TextBlock? updateStatus;
    Button? manualUpdate;
    CancellationTokenSource? updateRequest;
    Task cleanupTask = Task.CompletedTask;

    private FrameworkElement UpdateCard()
    {
        var automatic = Check("up.auto", updateOptions.Automatic);
        automatic.Click += (_, _) =>
        {
            updateOptions.Automatic = automatic.IsChecked == true;
            try { Hub.Save("updates", updateOptions); }
            catch { updateOptions.Automatic = !updateOptions.Automatic; automatic.IsChecked = updateOptions.Automatic; SetUpdateState("up.save"); return; }
            if (!updateOptions.Automatic)
            {
                updateRequest?.Cancel();
                pendingRelease = null;
                SetUpdateState("up.idle");
            }
            else _ = CheckUpdates(false);
        };
        manualUpdate = Btn(T("up.check"), async () => await CheckUpdates(true));
        updateStatus = Text("", 13, false, "Muted");
        SetUpdateState(updateState);
        var releaseLink = Btn(T("up.site"), () => VisitRelease(new Uri(ReleaseFeed.Releases)));
        return Card(Stack(10, Row((Text(T("up.title") + "   ·   " + ReleaseFeed.Label(ReleaseFeed.Installed), 18, true), 1), (manualUpdate, 0)),
            automatic, Text(T("up.privacy"), 13, false, "Muted"), Row((updateStatus, 1), (releaseLink, 0))));
    }
    void SetUpdateState(string state)
    {
        updateState = state;
        if (manualUpdate != null) manualUpdate.IsEnabled = !checkingUpdates && !offeringUpdate && !installingUpdate;
        if (updateStatus != null) updateStatus.Text = T(state) + (state == "up.available" && pendingRelease != null ? "  " + ReleaseFeed.Label(pendingRelease.Version) : "");
    }
    private void StartUpdates()
    {
        cleanupTask = Task.Run(() => ReleaseFeed.CleanCache(ReleaseFeed.Cache));
        updateClock.Tick += (_, _) =>
        {
            if (exiting || !updateOptions.Automatic) return;
            if (DateTime.UtcNow >= updateDue) _ = CheckUpdates(false);
            else if (pendingRelease != null && IsActive) OfferUpdate();
        };
        Activated += (_, _) => Dispatcher.InvokeAsync(() => { if (pendingRelease != null && updateOptions.Automatic) OfferUpdate(); }, DispatcherPriority.Background);
        Closed += (_, _) => { updateClock.Stop(); updateRequest?.Cancel(); };
        updateClock.Start();
        if (updateOptions.Automatic) _ = CheckUpdates(false);
    }
    void NotifyRelease()
    {
        var icon = tray;
        if (icon == null || pendingRelease == null) return;
        void Remove()
        {
            icon.BalloonTipClicked -= Click;
            icon.BalloonTipClosed -= ClosedBalloon;
        }
        void ClosedBalloon(object? sender, EventArgs e) => Remove();
        void Click(object? sender, EventArgs e)
        {
            Remove();
            Dispatcher.InvokeAsync(() =>
            {
                if (exiting || pendingRelease == null) return;
                Reveal();
                OfferUpdate();
            });
        }
        icon.BalloonTipClicked += Click;
        icon.BalloonTipClosed += ClosedBalloon;
        icon.ShowBalloonTip(9000, Hub.Title, T("up.available") + " " + ReleaseFeed.Label(pendingRelease.Version) + ". " + T("up.click"), System.Windows.Forms.ToolTipIcon.Info);
    }
    async Task CheckUpdates(bool manual)
    {
        if (checkingUpdates || offeringUpdate || installingUpdate || exiting) return;
        updateDue = DateTime.UtcNow.AddDays(1);
        checkingUpdates = true;
        SetUpdateState("up.checking");
        using var request = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        updateRequest = request;
        pendingRelease = null;
        try
        {
            if (!ReleaseFeed.Configured) throw new InvalidDataException();
            var available = await ReleaseFeed.LatestAsync(ReleaseFeed.Client, request.Token);
            if (exiting || (!manual && !updateOptions.Automatic)) return;
            pendingRelease = available;
            SetUpdateState(available == null ? "up.latest" : "up.available");
        }
        catch (OperationCanceledException) when (!updateOptions.Automatic && !manual) { SetUpdateState("up.idle"); }
        catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.NotFound) { SetUpdateState("up.noRelease"); }
        catch (Exception e)
        {
            SetUpdateState(e is HttpRequestException or OperationCanceledException ? "up.network" : "up.invalid");
            Hub.Log(T(updateState) + " " + e.GetType().Name);
        }
        finally { updateRequest = null; checkingUpdates = false; SetUpdateState(updateState); }
        if (pendingRelease == null || exiting) return;
        if (!IsVisible || (!manual && !IsActive)) NotifyRelease();
        else if (Hub.VideoBusy) SetUpdateState("up.busy");
        else OfferUpdate();
    }
    void VisitRelease(Uri pageUri)
    {
        try { Process.Start(new ProcessStartInfo(pageUri.AbsoluteUri) { UseShellExecute = true })?.Dispose(); }
        catch { MessageBox.Show(this, pageUri.AbsoluteUri, T("up.site")); }
    }

    void OfferUpdate()
    {
        if (pendingRelease is not { } info || exiting || !IsVisible || !IsEnabled || offeringUpdate || installingUpdate || Hub.VideoBusy) return;
        pendingRelease = null;
        offeringUpdate = true;
        SetUpdateState("up.idle");
        var dialog = new Window { Title = T("up.title"), Owner = this, Width = 548, SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = BrushOf("Surface"),
            Foreground = BrushOf("Ink"), FontFamily = FontFamily, FontSize = FontSize, ShowInTaskbar = false, Icon = Icon };
        var description = Text(T(ReleaseFeed.IsInstalled ? "up.prompt" : "up.portable"));
        var status = Text("", 13, false, "Muted");
        var bar = new ProgressBar { Minimum = 0, Maximum = 100, Height = 6, Foreground = BrushOf("Fill"), Background = BrushOf("Line"), Visibility = Visibility.Collapsed };
        var notes = Btn(T("up.site"), () => VisitRelease(info.Page));
        var later = Btn(T("up.later"), () => { if (installingUpdate) updateRequest?.Cancel(); else dialog.Close(); });
        var install = Btn(T("up.install"), () => { }, true);
        install.Visibility = ReleaseFeed.IsInstalled ? Visibility.Visible : Visibility.Collapsed;
        dialog.Closing += (_, args) => { if (installingUpdate && !exiting) { args.Cancel = true; updateRequest?.Cancel(); } };
        install.Click += async (_, _) =>
        {
            if (installingUpdate || exiting) return;
            if (Hub.VideoBusy) { status.Text = T("up.busy"); return; }
            installingUpdate = true;
            install.IsEnabled = false;
            later.Content = T("up.cancel");
            string? file = null;
            bool launched = false;
            using var request = new CancellationTokenSource(TimeSpan.FromMinutes(15));
            updateRequest = request;
            try
            {
                bar.Value = 0;
                bar.Visibility = Visibility.Visible;
                status.Text = T("up.download");
                var progress = new Progress<int>(p => { if (updateRequest == request) { bar.Value = p; status.Text = T("up.download") + $"  {p}%"; } });
                await cleanupTask;
                file = await ReleaseFeed.DownloadAsync(ReleaseFeed.Client, info, ReleaseFeed.Cache, progress, request.Token);
                status.Text = T("up.verifying");
                using var guard = await ReleaseFeed.VerifyAsync(file, info, request.Token);
                request.Token.ThrowIfCancellationRequested();
                if (exiting || Hub.VideoBusy || !ReleaseFeed.IsInstalled) { status.Text = T("up.busy"); return; }
                // No asynchronous gap between checking for exports, launching the installer and starting graceful exit.
                var process = new ProcessStartInfo(file) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(file)! };
                process.ArgumentList.Add("--update");
                process.ArgumentList.Add("--wait-pid");
                process.ArgumentList.Add(Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
                using var child = Process.Start(process) ?? throw new IOException();
                launched = true;
                status.Text = T("up.restart");
                later.IsEnabled = false;
                await Quit();
            }
            catch (OperationCanceledException) { status.Text = T("up.cancelled"); }
            catch (Exception ex)
            {
                status.Text = T(ex is InvalidDataException ? "up.invalid" : "up.failed");
                Hub.Log(status.Text + " " + ex.GetType().Name);
            }
            finally
            {
                updateRequest = null;
                installingUpdate = false;
                if (!launched && file != null) ReleaseFeed.CleanFolder(Path.GetDirectoryName(file)!);
                if (!launched && !exiting)
                {
                    install.IsEnabled = true;
                    later.Content = T("up.later");
                    bar.Visibility = Visibility.Collapsed;
                }
            }
        };
        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        foreach (var b in new[] { notes, later, install }) { b.Margin = new Thickness(7, 4, 0, 0); buttons.Children.Add(b); }
        var prompt = Stack(13, Text(T("up.available") + "  " + ReleaseFeed.Label(info.Version), 22, true),
            Text($"{ReleaseFeed.Label(ReleaseFeed.Installed)}   →   {ReleaseFeed.Label(info.Version)}     ·     {Hub.Size(info.Bytes)}     ·     GitHub", 14, true, "Accent"),
            description, bar, status, buttons);
        prompt.Margin = new Thickness(24);
        dialog.Content = prompt;
        try { dialog.ShowDialog(); }
        finally { offeringUpdate = false; SetUpdateState("up.deferred"); }
    }
}
