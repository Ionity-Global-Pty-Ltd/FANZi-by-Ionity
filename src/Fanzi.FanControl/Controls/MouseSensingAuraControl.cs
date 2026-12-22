using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using System;

namespace Fanzi.FanControl.Controls;

/// <summary>
/// v11.1 Ionity Mouse-Following Sensing Aura — now just a light effect.
/// A single soft radial glow that lazily follows the cursor (inspired by ambient.js). The v9 reticle ring,
/// constellation lines and dot nodes were too busy over real content, so they are gone: only a very faint
/// sapphire/cyan light (peak ≈ 8 % opacity) remains. Non-hit-testable; hides when disabled or in render tests.
/// </summary>
public sealed class MouseSensingAuraControl : Control
{
    public static readonly StyledProperty<bool> AuraEnabledProperty =
        AvaloniaProperty.Register<MouseSensingAuraControl, bool>(nameof(AuraEnabled), true);

    public static readonly StyledProperty<string> AccentHexProperty =
        AvaloniaProperty.Register<MouseSensingAuraControl, string>(nameof(AccentHex), "#38BDF8");

    public bool AuraEnabled
    {
        get => GetValue(AuraEnabledProperty);
        set => SetValue(AuraEnabledProperty, value);
    }

    public string AccentHex
    {
        get => GetValue(AccentHexProperty);
        set => SetValue(AccentHexProperty, value);
    }

    /// <summary>Glow radius in px — wide and soft so it reads as ambient light, not a spotlight.</summary>
    internal const double GlowRadius = 240.0;

    private Point _targetPointer = new(-1000, -1000);
    private Point _smoothPointer = new(-1000, -1000);
    private bool _pointerActive;
    private bool _frameQueued;

    public MouseSensingAuraControl()
    {
        IsHitTestVisible = false;
        Focusable = false;
    }

    /// <summary>v15 perf: the pointer aura only follows the mouse while FANZi is the active window.</summary>
    private bool WindowIsActive => TopLevel.GetTopLevel(this) is not Window window || window.IsActive;

    public void UpdatePointer(Point windowPoint)
    {
        if (!AuraEnabled || !IsVisible || !WindowIsActive) return;
        _targetPointer = windowPoint;
        if (!_pointerActive)
        {
            _smoothPointer = windowPoint;
            _pointerActive = true;
        }
        RequestFrame();
    }

    public void ClearPointer()
    {
        _pointerActive = false;
        InvalidateVisual();
    }

    private void RequestFrame()
    {
        if (_frameQueued || !AuraEnabled || !IsVisible || !WindowIsActive) return;
        if (TopLevel.GetTopLevel(this) is not { } top) return;
        _frameQueued = true;
        top.RequestAnimationFrame(_ =>
        {
            _frameQueued = false;
            if (!_pointerActive || !AuraEnabled) return;

            double dx = _targetPointer.X - _smoothPointer.X;
            double dy = _targetPointer.Y - _smoothPointer.Y;
            // Lazy follow (0.18) makes the light drift behind the pointer instead of sticking to it.
            _smoothPointer = new Point(_smoothPointer.X + dx * 0.18, _smoothPointer.Y + dy * 0.18);

            InvalidateVisual();
            if (dx * dx + dy * dy > 0.6)
                RequestFrame();
        });
    }

    public override void Render(DrawingContext context)
    {
        if (!AuraEnabled || !_pointerActive || Bounds.Width <= 0 || Bounds.Height <= 0)
            return;

        Color baseColor = Color.TryParse(AccentHex, out var c) ? c : Color.FromRgb(0x38, 0xBD, 0xF8);

        // Just a light: one soft radial glow, no ring, no lines, no constellation dots.
        const double radius = GlowRadius;
        var radial = new RadialGradientBrush
        {
            Center = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
            GradientOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
            RadiusX = new RelativeScalar(0.5, RelativeUnit.Relative),
            RadiusY = new RelativeScalar(0.5, RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(Color.FromArgb(0x14, baseColor.R, baseColor.G, baseColor.B), 0.0),
                new GradientStop(Color.FromArgb(0x0A, 0x00, 0xB4, 0xD8), 0.45),
                new GradientStop(Color.FromArgb(0x00, baseColor.R, baseColor.G, baseColor.B), 1.0)
            }
        };
        context.DrawEllipse(radial, null, _smoothPointer, radius, radius);
    }
}
