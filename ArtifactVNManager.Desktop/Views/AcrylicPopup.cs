using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;

namespace ArtifactVNManager.Views;

public static class AcrylicPopup
{
    public static readonly AttachedProperty<bool> EnabledProperty =
        AvaloniaProperty.RegisterAttached<PopupFlyoutBase, bool>("Enabled", typeof(AcrylicPopup));

    public static readonly AttachedProperty<bool> SolidProperty =
        AvaloniaProperty.RegisterAttached<PopupFlyoutBase, bool>("Solid", typeof(AcrylicPopup));

    public static readonly AttachedProperty<bool> AnimateSubmenuProperty =
        AvaloniaProperty.RegisterAttached<Popup, bool>("AnimateSubmenu", typeof(AcrylicPopup));

    private static readonly AttachedProperty<PopupMotion?> MotionProperty =
        AvaloniaProperty.RegisterAttached<Popup, PopupMotion?>("Motion", typeof(AcrylicPopup));

    static AcrylicPopup()
    {
        EnabledProperty.Changed.AddClassHandler<PopupFlyoutBase>(OnEnabledChanged);
        SolidProperty.Changed.AddClassHandler<PopupFlyoutBase>(OnSolidChanged);
        AnimateSubmenuProperty.Changed.AddClassHandler<Popup>((popup, change) =>
            SetMotion(popup, change.GetNewValue<bool>()));
    }

    public static bool GetEnabled(PopupFlyoutBase flyout) => flyout.GetValue(EnabledProperty);

    public static void SetEnabled(PopupFlyoutBase flyout, bool value) => flyout.SetValue(EnabledProperty, value);

    /// <summary>用不透明的 flyout 表面（0.92 + 投影），与右键菜单一致。</summary>
    public static bool GetSolid(PopupFlyoutBase flyout) => flyout.GetValue(SolidProperty);

    public static void SetSolid(PopupFlyoutBase flyout, bool value) => flyout.SetValue(SolidProperty, value);

    public static bool GetAnimateSubmenu(Popup popup) => popup.GetValue(AnimateSubmenuProperty);

    public static void SetAnimateSubmenu(Popup popup, bool value) => popup.SetValue(AnimateSubmenuProperty, value);

    internal static PopupMotion Attach(ContextMenu menu, Popup popup)
    {
        popup.Classes.Set("acrylicPopup", true);
        popup.Classes.Set("solidPopup", true);
        var motion = SetMotion(popup, true)!;
        menu.Closing += motion.Closing;
        return motion;
    }

    private static void OnEnabledChanged(PopupFlyoutBase flyout, AvaloniaPropertyChangedEventArgs change)
    {
        var popup = flyout.Popup;
        bool enabled = change.GetNewValue<bool>();
        popup.Classes.Set("acrylicPopup", enabled);
        if (enabled)
            flyout.Closing += SetMotion(popup, true)!.Closing;
        else if (popup.GetValue(MotionProperty) is { } motion)
        {
            flyout.Closing -= motion.Closing;
            SetMotion(popup, false);
        }
    }

    private static void OnSolidChanged(PopupFlyoutBase flyout, AvaloniaPropertyChangedEventArgs change) =>
        flyout.Popup.Classes.Set("solidPopup", change.GetNewValue<bool>());

    private static PopupMotion? SetMotion(Popup popup, bool enabled)
    {
        var motion = popup.GetValue(MotionProperty);
        if (enabled)
        {
            if (motion is null)
                popup.SetValue(MotionProperty, motion = new PopupMotion(popup));
            return motion;
        }

        popup.ClearValue(MotionProperty);
        motion?.Dispose();
        return null;
    }
}
