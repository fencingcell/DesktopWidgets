using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DesktopWidgets.Core.Logging;
using DesktopWidgets.Win32.Graphics;

namespace DesktopWidgets.App.Services;

/// <summary>
/// Maintains a single shared wallpaper BitmapSource (live Wallpaper Engine PrintWindow frame,
/// automatically falling back to the Windows static wallpaper image if PrintWindow is unavailable)
/// so all widget cards can sample live refracted pixels on the GPU with zero per-card copies.
/// </summary>
public sealed class DesktopBackdropService : IDisposable
{
    private readonly DesktopBackdropCapturer _capturer = new();
    private WriteableBitmap? _liveBitmap;
    private BitmapSource? _staticFallback;
    private string? _staticFallbackPath;
    private int _originX;
    private int _originY;
    private int _pixelWidth;
    private int _pixelHeight;
    private int _isCapturing;
    private bool _disposed;

    public ImageSource? CurrentSource => (ImageSource?)_liveBitmap ?? _staticFallback;
    public int OriginX => _originX;
    public int OriginY => _originY;
    public int PixelWidth => _pixelWidth;
    public int PixelHeight => _pixelHeight;
    public bool HasValidBackdrop => CurrentSource is not null && _pixelWidth > 0 && _pixelHeight > 0;

    public event Action? BackdropUpdated;

    public void EnsureStaticFallbackLoaded()
    {
        if (_staticFallback is not null) return;

        try
        {
            var path = DesktopBackdropCapturer.GetStaticWallpaperFilePath();
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;

            var bytes = File.ReadAllBytes(path);
            using var ms = new MemoryStream(bytes);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = 1920;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();

            _staticFallback = bmp;
            _staticFallbackPath = path;

            if (_liveBitmap is null)
            {
                var (vx, vy, vw, vh) = DesktopBackdropCapturer.GetVirtualScreenBounds();
                _originX = vx;
                _originY = vy;
                _pixelWidth = vw;
                _pixelHeight = vh;
            }

            AppLogger.Info($"DesktopBackdropService loaded static wallpaper fallback ({bmp.PixelWidth}x{bmp.PixelHeight}).");
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Static wallpaper fallback load failed: {ex.Message}");
        }
    }

    public void RequestCaptureAsync(Action<Action> dispatchToUi)
    {
        if (_disposed || Interlocked.CompareExchange(ref _isCapturing, 1, 0) != 0)
        {
            return;
        }

        _ = Task.Run(() =>
        {
            try
            {
                var frame = _capturer.CaptureLiveWallpaper();
                if (frame is not null)
                {
                    dispatchToUi(() => ApplyLiveFrameOnUi(frame));
                }
                else if (_liveBitmap is null && _staticFallback is null)
                {
                    dispatchToUi(() =>
                    {
                        EnsureStaticFallbackLoaded();
                        if (_staticFallback is not null) BackdropUpdated?.Invoke();
                    });
                }
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"Backdrop capture tick skipped: {ex.Message}");
            }
            finally
            {
                Interlocked.Exchange(ref _isCapturing, 0);
            }
        });
    }

    private void ApplyLiveFrameOnUi(DesktopBackdropFrame frame)
    {
        if (_disposed) return;

        var recreated = false;
        if (_liveBitmap is null || _liveBitmap.PixelWidth != frame.Width || _liveBitmap.PixelHeight != frame.Height)
        {
            _liveBitmap = new WriteableBitmap(frame.Width, frame.Height, 96, 96, PixelFormats.Bgr32, null);
            recreated = true;
        }

        _liveBitmap.WritePixels(
            new Int32Rect(0, 0, frame.Width, frame.Height),
            frame.BgraPixels,
            frame.Stride,
            0);

        _originX = frame.OriginX;
        _originY = frame.OriginY;
        _pixelWidth = frame.Width;
        _pixelHeight = frame.Height;

        if (recreated)
        {
            BackdropUpdated?.Invoke();
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _capturer.Dispose();
    }
}
