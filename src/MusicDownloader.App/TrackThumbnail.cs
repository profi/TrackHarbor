using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;

namespace MusicDownloader.App;

// Virtualized cells request only the currently realized rows. Never persist artwork to disk.
public sealed class TrackThumbnail : Image
{
    public static readonly DependencyProperty ThumbnailUrlProperty = DependencyProperty.Register(nameof(ThumbnailUrl), typeof(string), typeof(TrackThumbnail),
        new PropertyMetadata(null, (obj, _) => ((TrackThumbnail)obj).Refresh()));
    public string? ThumbnailUrl { get => (string?)GetValue(ThumbnailUrlProperty); set => SetValue(ThumbnailUrlProperty, value); }

    private static readonly HttpClient client = new(new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(12) };
    private static readonly SemaphoreSlim requestLimit = new(4);
    private const int MaxBytes = 2 * 1024 * 1024, CacheLimit = 128, PixelSize = 48;
    private static readonly Dictionary<string, (BitmapSource? Image, long Used)> cache = new(StringComparer.Ordinal);
    private static long clock;
    private CancellationTokenSource? pending;

    public TrackThumbnail()
    {
        Loaded += (_, _) => Refresh();
        Unloaded += (_, _) => Stop();
        IsVisibleChanged += (_, _) => Refresh();
    }

    private void Stop()
    {
        pending?.Cancel();
        pending = null;
        Source = null;
    }

    private async void Refresh()
    {
        Stop();
        if (!IsLoaded || !IsVisible || !Uri.TryCreate(ThumbnailUrl, UriKind.Absolute, out var uri)
            || uri.Scheme is not ("http" or "https") || uri.UserInfo.Length != 0) return;
        var key = uri.AbsoluteUri;
        if (TryCached(key, out var cached)) { Source = cached; return; }
        var request = new CancellationTokenSource();
        pending = request;
        var token = request.Token;
        BitmapSource? image = null;
        try
        {
            image = await LoadAsync(uri, token);
            if (!token.IsCancellationRequested) Remember(key, image);
        }
        catch (OperationCanceledException) { }
        catch (Exception) { if (!token.IsCancellationRequested) Remember(key, null); }
        finally
        {
            if (pending == request)
            {
                pending = null;
                if (!token.IsCancellationRequested) Source = image;
            }
            request.Dispose();
        }
    }

    private static bool TryCached(string key, out BitmapSource? image)
    {
        lock (cache)
        {
            if (!cache.TryGetValue(key, out var item)) { image = null; return false; }
            image = item.Image;
            cache[key] = (image, ++clock);
            return true;
        }
    }

    private static void Remember(string key, BitmapSource? image)
    {
        lock (cache)
        {
            cache[key] = (image, ++clock);
            if (cache.Count > CacheLimit) cache.Remove(cache.MinBy(item => item.Value.Used).Key);
        }
    }

    private static async Task<BitmapSource?> LoadAsync(Uri uri, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(12));
        token = deadline.Token;
        await requestLimit.WaitAsync(token);
        try
        {
            if (TryCached(uri.AbsoluteUri, out var cached)) return cached;
            using var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > MaxBytes) return null;
            await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            using var bytes = new MemoryStream();
            var buffer = new byte[8192];
            int read;
            while ((read = await stream.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false)) != 0)
            {
                if (bytes.Length + read > MaxBytes) return null;
                bytes.Write(buffer, 0, read);
            }
            token.ThrowIfCancellationRequested();
            bytes.Position = 0;
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = PixelSize;
            image.DecodePixelHeight = PixelSize;
            image.StreamSource = bytes;
            image.EndInit();
            image.Freeze();
            return image;
        }
        finally { requestLimit.Release(); }
    }
}
