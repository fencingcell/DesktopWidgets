using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DesktopWidgets.App.Views;
using DesktopWidgets.Core.Layout;
using DesktopWidgets.Core.Logging;
using DesktopWidgets.Core.Services;
using DesktopWidgets.Win32.Graphics;

namespace DesktopWidgets.App.Services;

/// <summary>
/// One wallpaper capture per tick. The UI owns the last successful DIB while the
/// worker fills the other one, so moving cards can immediately sample any pixel.
/// Only compact, shared strips are sent to WPF in a settled layout.
/// </summary>
public sealed class DesktopBackdropService : IDisposable
{
    private sealed class Strip(PixelRect region)
    {
        public PixelRect Bounds { get; } = region;
        public WriteableBitmap Bitmap { get; } =
            new(region.Width, region.Height, 96, 96, PixelFormats.Bgr32, null);

        public void Update(DesktopBackdropFrame frame)
        {
            var offset = Bounds.Y * frame.Stride + Bounds.X * 4;
            Bitmap.WritePixels(new Int32Rect(0, 0, Bounds.Width, Bounds.Height),
                frame.Pixels + offset, frame.Stride * frame.Height - offset, frame.Stride, 0, 0);
        }
    }

    private DesktopBackdropCapturer _reader = new();
    private DesktopBackdropCapturer _writer = new();
    private readonly CaptureGate _gate = new();
    private readonly BackdropDiagnostics? _diagnostics = BackdropDiagnostics.Create();
    private DesktopBackdropFrame? _frame;
    private Strip[] _strips = [];
    private Strip? _moving;
    private long _lastMove;
    private BitmapSource? _staticFallback;
    private Task? _pending;
    private bool _disposed;

    public int OriginX { get; private set; }
    public int OriginY { get; private set; }
    public int PixelWidth { get; private set; }
    public int PixelHeight { get; private set; }
    public bool HasValidBackdrop => _frame is not null || _staticFallback is not null;
    public event Action? BackdropUpdated;

    public void EnsureStaticFallbackLoaded()
    {
        if (HasValidBackdrop) return;
        try
        {
            var path = DesktopBackdropCapturer.GetStaticWallpaperFilePath();
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
            using var stream = File.OpenRead(path);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = 1920;
            bmp.StreamSource = stream;
            bmp.EndInit();
            bmp.Freeze();
            _staticFallback = bmp;
            (OriginX, OriginY, PixelWidth, PixelHeight) = DesktopBackdropCapturer.GetVirtualScreenBounds();
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Static wallpaper fallback load failed: {ex.Message}");
        }
    }

    public void Bind(ImageBrush brush, BackdropSample sample)
    {
        if (_frame is null)
        {
            brush.ImageSource = _staticFallback;
            brush.Viewbox = new Rect(sample.X / PixelWidth, sample.Y / PixelHeight,
                sample.Width / PixelWidth, sample.Height / PixelHeight);
            return;
        }

        foreach (var strip in _strips)
        {
            if (!BackdropRegionPlanner.Contains(strip.Bounds, sample.Pixels)) continue;
            SetSource(brush, strip, sample);
            return;
        }

        // Layout changed between captures. Build a transient full view once for
        // the whole move, never bind a crop that still contains the old position.
        _lastMove = Stopwatch.GetTimestamp();
        if (_moving is null)
        {
            _moving = new Strip(new(0, 0, PixelWidth, PixelHeight));
            _moving.Update(_frame);
        }
        SetSource(brush, _moving, sample);
    }

    private static void SetSource(ImageBrush brush, Strip strip, BackdropSample sample)
    {
        var r = strip.Bounds;
        brush.ImageSource = strip.Bitmap;
        brush.Viewbox = new Rect((sample.X - r.X) / r.Width, (sample.Y - r.Y) / r.Height,
            sample.Width / r.Width, sample.Height / r.Height);
    }

    public void Invalidate() => _gate.Invalidate();

    public async Task RequestCaptureAsync(IReadOnlyList<WidgetWindowBase> cards)
    {
        if (_disposed) return;
        _diagnostics?.Request(_gate.Busy);
        if (_frame is not null && _diagnostics?.Freeze == true) return;
        if (!_gate.TryBegin(out var generation)) return;
        _diagnostics?.Acquired();
        var writer = _writer;
        try
        {
            var pending = Task.Run(() =>
            {
                var start = Stopwatch.GetTimestamp();
                var frame = writer.CaptureLiveWallpaper();
                return (Frame: frame, Start: start, End: Stopwatch.GetTimestamp());
            });
            _pending = pending;
            // The caller is the WPF dispatcher. Keep ownership until its continuation
            // has copied the pixels, including time spent waiting for that dispatcher.
            var captured = await pending;
            var current = !_disposed && _gate.IsCurrent(generation);
            _diagnostics?.Captured(captured.Start, captured.End, captured.Frame is not null, current);
            if (!current || captured.Frame is not { } frame) return;
            if (_frame is not null && _diagnostics?.CaptureOnly == true) return;
            // The DIB spans the entire source, so read current geometry at commit time.
            (_reader, _writer) = (_writer, _reader);
            ApplyLiveFrame(frame, cards);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            AppLogger.Warn($"Backdrop capture tick skipped: {ex.Message}");
        }
        finally
        {
            _pending = null;
            _diagnostics?.Released();
            _gate.End();
        }
    }

    private void ApplyLiveFrame(DesktopBackdropFrame frame, IReadOnlyList<WidgetWindowBase> cards)
    {
        bool resized = _frame is null || frame.Width != PixelWidth || frame.Height != PixelHeight ||
            frame.OriginX != OriginX || frame.OriginY != OriginY;
        _frame = frame;
        _staticFallback = null;
        (OriginX, OriginY, PixelWidth, PixelHeight) = (frame.OriginX, frame.OriginY, frame.Width, frame.Height);

        var whole = new PixelRect(0, 0, PixelWidth, PixelHeight);
        bool moving = _moving is not null && Stopwatch.GetElapsedTime(_lastMove).TotalMilliseconds < 250;
        var regions = resized || moving || cards.Any(c => c.IsUserDragging || c.IsReflowing)
            ? [whole]
            : BackdropRegionPlanner.Group(cards.Where(c => c.NeedsBackdrop)
                .Select(c => c.GetBackdropSample()?.Pixels ?? whole));
        bool rebind = resized || _moving is not null || regions.Length != _strips.Length;
        if (!rebind)
        {
            for (int i = 0; i < regions.Length; i++)
                if (_strips[i].Bounds != regions[i]) { rebind = true; break; }
        }

        var strips = rebind
            ? regions.Select(r => _moving?.Bounds == r ? _moving :
                _strips.FirstOrDefault(s => s.Bounds == r) ?? new Strip(r)).ToArray()
            : _strips;

        var start = Stopwatch.GetTimestamp();
        long bytes = 0;
        foreach (var strip in strips)
        {
            strip.Update(frame);
            bytes += 4L * strip.Bounds.Width * strip.Bounds.Height;
        }
        _diagnostics?.Submitted(start, bytes);
        _strips = strips;
        _moving = null;
        if (rebind) BackdropUpdated?.Invoke();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _gate.Invalidate();
        _reader.Dispose();
        var writer = _writer;
        if (_pending is { IsCompleted: false } pending)
            _ = pending.ContinueWith(_ => writer.Dispose(), TaskScheduler.Default);
        else
            writer.Dispose();
    }
}
