using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;

namespace ArtifactVNManager.Views;

public static class AcrylicPopup
{
    public static readonly AttachedProperty<bool> EnabledProperty =
        AvaloniaProperty.RegisterAttached<PopupFlyoutBase, bool>("Enabled", typeof(AcrylicPopup));

    public static readonly AttachedProperty<bool> AnimateSubmenuProperty =
        AvaloniaProperty.RegisterAttached<Popup, bool>("AnimateSubmenu", typeof(AcrylicPopup));

    private static readonly AttachedProperty<PopupMotion?> MotionProperty =
        AvaloniaProperty.RegisterAttached<Popup, PopupMotion?>("Motion", typeof(AcrylicPopup));

    static AcrylicPopup()
    {
        EnabledProperty.Changed.AddClassHandler<PopupFlyoutBase>(OnEnabledChanged);
        AnimateSubmenuProperty.Changed.AddClassHandler<Popup>((popup, change) =>
            SetMotion(popup, change.GetNewValue<bool>()));
    }

    public static bool GetEnabled(PopupFlyoutBase flyout) => flyout.GetValue(EnabledProperty);

    public static void SetEnabled(PopupFlyoutBase flyout, bool value) => flyout.SetValue(EnabledProperty, value);

    public static bool GetAnimateSubmenu(Popup popup) => popup.GetValue(AnimateSubmenuProperty);

    public static void SetAnimateSubmenu(Popup popup, bool value) => popup.SetValue(AnimateSubmenuProperty, value);

    internal static PopupMotion Attach(ContextMenu menu, Popup popup)
    {
        popup.Classes.Set("acrylicPopup", true);
        popup.Classes.Add("contextMenuPopup");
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
