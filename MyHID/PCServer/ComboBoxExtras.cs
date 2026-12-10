using System.Windows;

namespace MyHid.PCServer;

// Optional content above the items in the shared ComboBox popup.
public static class ComboBoxExtras
{
    public static readonly DependencyProperty PopupHeaderProperty = DependencyProperty.RegisterAttached(
        "PopupHeader", typeof(UIElement), typeof(ComboBoxExtras), new PropertyMetadata(null));
    public static UIElement? GetPopupHeader(DependencyObject target) => (UIElement?)target.GetValue(PopupHeaderProperty);
    public static void SetPopupHeader(DependencyObject target, UIElement? value) => target.SetValue(PopupHeaderProperty, value);
}
