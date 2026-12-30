using DesktopWidgets.Core.Layout;

namespace DesktopWidgets.App.Services;

/// <summary>
/// Minimal backdrop sampling contract shared by bottom-pinned desktop widget cards
/// and transient Liquid Glass overlays without coupling overlay lifecycle to WidgetWindowBase.
/// </summary>
public interface IBackdropTarget
{
    bool NeedsBackdrop { get; }
    bool IsBackdropMoving { get; }
    BackdropSample? GetBackdropSample();
}
