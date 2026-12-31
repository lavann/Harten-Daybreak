using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;

namespace Daybreak;

// Virtualised rows own their thumbnail for as long as they show the same
// item. Only picture views or explicit previews can read an open share.
// Don't hydrate online-only items or write a thumbnail database.
internal sealed class FileThumbnail : Image
{
    private const int MaxBytes = 16 * 1024 * 1024;
    private static readonly SemaphoreSlim Slots = new(2);
    private CancellationTokenSource? _job;
    public bool Tile { get; set; }

    public FileThumbnail()
    {
        Visibility = Visibility.Hidden;
        Loaded += (_, _) => Start();
        DataContextChanged += (_, _) => Start();
        Unloaded += (_, _) => Reset();
    }

    internal static bool Supported(FileItem item) =>
        !item.IsFolder && !item.OnlineOnly && item.Size is > 0 and <= MaxBytes &&
        Path.GetExtension(item.Name).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".webp" or ".tif" or ".tiff";

    private void Reset()
    {
        _job?.Cancel();
        _job = null;
        Source = null;
        Visibility = Visibility.Hidden;
    }

    private async void Start()
    {
        Reset();
        if (!IsLoaded || DataContext is not FileItem item || !Supported(item) || (item.OnShare && !Tile)) return;
        using var job = _job = new CancellationTokenSource();
        try
        {
            await Task.Delay(120, job.Token);
            var image = await Load(item, Tile ? 320 : 64, job.Token);
            if (_job != job || job.IsCancellationRequested || !ReferenceEquals(DataContext, item) || image == null) return;
            Source = image;
            Visibility = Visibility.Visible;
        }
        catch (OperationCanceledException) { }
        finally { if (_job == job) _job = null; }
    }

    internal static async Task<BitmapSource?> Load(FileItem item, int side, CancellationToken token)
    {
        if (!Supported(item)) return null;
        await Slots.WaitAsync(token);
        try
        {
            return await Task.Run<BitmapSource?>(() =>
            {
                byte[] bytes = new byte[(int)item.Size];
                if (!(item.OnShare ? FileShares.CheckCurrent(item, bytes, token, MaxBytes)
                                  : item.ViewOnly ? FileInventory.CheckVisibleFile(item, bytes, token)
                                  : FileOperations.CheckCurrent(item, bytes, token, MaxBytes))) return null;
                using var input = new MemoryStream(bytes, writable: false);
                var frame = BitmapFrame.Create(input, BitmapCreateOptions.DelayCreation |
                    BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
                int w = frame.PixelWidth, h = frame.PixelHeight;
                if (w < 1 || h < 1 || w > 32000 || h > 32000 || (long)w * h > 50000000) return null;
                token.ThrowIfCancellationRequested();
                using var stream = new MemoryStream(bytes, writable: false);
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.StreamSource = stream;
                if (w >= h) bitmap.DecodePixelWidth = Math.Min(side, w);
                else bitmap.DecodePixelHeight = Math.Min(side, h);
                bitmap.EndInit();
                // BitmapImage retains its stream even after an OnLoad decode.
                // Keep only scaled pixels per tile, never the full source.
                if (side <= 320)
                {
                    int stride = (bitmap.PixelWidth * bitmap.Format.BitsPerPixel + 7) / 8;
                    var pixels = new byte[stride * bitmap.PixelHeight];
                    bitmap.CopyPixels(pixels, stride, 0);
                    var tile = BitmapSource.Create(bitmap.PixelWidth, bitmap.PixelHeight, 96, 96,
                        bitmap.Format, bitmap.Palette, pixels, stride);
                    tile.Freeze();
                    return tile;
                }
                bitmap.Freeze();
                return bitmap;
            }, token);
        }
        catch (Exception ex) when (FilesWindow.Expected(ex) || ex is FormatException or OverflowException) { return null; }
        finally { Slots.Release(); }
    }
}
