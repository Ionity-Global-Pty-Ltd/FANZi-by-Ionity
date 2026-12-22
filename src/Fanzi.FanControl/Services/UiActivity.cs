using System.Threading;

namespace Fanzi.FanControl.Services;

/// <summary>
/// v15 perf: app-wide UI presence flags, updated on the UI thread, so background loops (RGB frame timer,
/// GPU process sampler) can drop to a slow idle cadence while FANZi sits hidden in the tray or behind
/// another window. When the user brings FANZi back they wake up immediately.
/// </summary>
public static class UiActivity
{
    private static int _mainVisible = 1;
    private static int _mainActive = 1;
    private static int _overlayVisible;

    /// <summary>True while the main FANZi window is shown on screen (not hidden / minimised to tray).</summary>
    public static bool MainVisible
    {
        get => Volatile.Read(ref _mainVisible) != 0;
        set => Volatile.Write(ref _mainVisible, value ? 1 : 0);
    }

    /// <summary>True while the main FANZi window is the active (foreground) window.</summary>
    public static bool MainActive
    {
        get => Volatile.Read(ref _mainActive) != 0;
        set => Volatile.Write(ref _mainActive, value ? 1 : 0);
    }

    /// <summary>True while the floating mini overlay (card / gaming HUD / ball) is on screen.</summary>
    public static bool OverlayVisible
    {
        get => Volatile.Read(ref _overlayVisible) != 0;
        set => Volatile.Write(ref _overlayVisible, value ? 1 : 0);
    }

    /// <summary>True while the main window is on screen and in front of other apps (full 30 fps RGB preview etc.).</summary>
    public static bool IsInteractive => MainVisible && MainActive;

    /// <summary>True when FANZi has anything the user is looking at (main window in front, or the overlay).</summary>
    public static bool HasVisibleUi => IsInteractive || OverlayVisible;
}
