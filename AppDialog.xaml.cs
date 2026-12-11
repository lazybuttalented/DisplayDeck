using System;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using DisplayDeck.Services;

namespace DisplayDeck;

public enum AppDialogKind
{
    Question,
    Warning,
    Error,
    Info
}

public partial class AppDialog : Window
{
    private bool _isClosing;

    private AppDialog(
        Window? owner,
        string title,
        string message,
        AppDialogKind kind,
        bool showCancel,
        string confirmText,
        string cancelText,
        bool isDanger)
    {
        InitializeComponent();

        if (owner != null && owner.IsVisible)
        {
            Owner = owner;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
        }

        TitleText.Text = title;
        MessageText.Text = message;
        ConfirmBtn.Content = confirmText;
        CancelBtn.Content = cancelText;
        CancelBtn.Visibility = showCancel ? Visibility.Visible : Visibility.Collapsed;

        if (isDanger)
            ConfirmBtn.Style = (Style)FindResource("DangerBtn");

        bool dark = ThemeService.IsDarkActive;
        switch (kind)
        {
            case AppDialogKind.Warning:
                IconBadge.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(dark ? "#3B1D24" : "#FEF2F2"));
                IconPath.Stroke = new SolidColorBrush((Color)ColorConverter.ConvertFromString(dark ? "#FB7185" : "#EF4444"));
                IconPath.Data = Geometry.Parse("M 10,2.5 L 18,16.5 H 2 Z M 10,8 V 11.6 M 10,14.1 V 14.6");
                break;
            case AppDialogKind.Error:
                IconBadge.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(dark ? "#3B1D24" : "#FEF2F2"));
                IconPath.Stroke = new SolidColorBrush((Color)ColorConverter.ConvertFromString(dark ? "#FB7185" : "#EF4444"));
                IconPath.Data = Geometry.Parse("M 10,2 A 8,8 0 1 0 10,18 A 8,8 0 1 0 10,2 Z M 7,7 L 13,13 M 13,7 L 7,13");
                break;
            case AppDialogKind.Question:
                IconBadge.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "BrandSoftBrush");
                IconPath.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "BrandBrush");
                IconPath.Data = Geometry.Parse("M 10,2 A 8,8 0 1 0 10,18 A 8,8 0 1 0 10,2 Z M 7.6,7.6 A 2.4,2.4 0 1 1 11.4,9.6 C 10.6,10.2 10,10.7 10,11.8 M 10,14.4 V 14.8");
                break;
            default:
                IconBadge.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "BrandSoftBrush");
                IconPath.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "BrandBrush");
                IconPath.Data = Geometry.Parse("M 10,2 A 8,8 0 1 0 10,18 A 8,8 0 1 0 10,2 Z M 10,9 V 14 M 10,6.2 V 6.6");
                break;
        }

        Loaded += (_, _) =>
        {
            if (Owner == null)
            {
                var mons = WindowPlacementService.GetActiveMonitors();
                var target = mons.FirstOrDefault(m => m.IsPrimary) ?? mons.FirstOrDefault();
                if (target != null)
                    WindowPlacementService.CenterWindowOnMonitor(this, target);
            }

            Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
                AnimationHelper.AnimateDialogOpen(DialogCard, DialogScale)));
            ConfirmBtn.Focus();
        };

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                CloseWithAnimation(false);
            }
            else if (e.Key == Key.Enter)
            {
                e.Handled = true;
                CloseWithAnimation(true);
            }
        };
    }

    public static bool Confirm(
        Window? owner,
        string title,
        string message,
        string? confirmText = null,
        string? cancelText = null,
        bool isDanger = false)
    {
        var dlg = new AppDialog(
            owner,
            title,
            message,
            isDanger ? AppDialogKind.Warning : AppDialogKind.Question,
            showCancel: true,
            confirmText: confirmText ?? L10n.T("dlg.ok"),
            cancelText: cancelText ?? L10n.T("dlg.cancel"),
            isDanger: isDanger);
        return dlg.ShowDialog() == true;
    }

    public static void Alert(
        Window? owner,
        string title,
        string message,
        AppDialogKind kind = AppDialogKind.Info)
    {
        var dlg = new AppDialog(
            owner,
            title,
            message,
            kind,
            showCancel: false,
            confirmText: L10n.T("dlg.ok"),
            cancelText: "",
            isDanger: false);
        dlg.ShowDialog();
    }

    private void CloseWithAnimation(bool result)
    {
        if (_isClosing) return;
        _isClosing = true;
        AnimationHelper.AnimateDialogClose(DialogCard, DialogScale, () =>
        {
            DialogResult = result;
            Close();
        });
    }

    private void Header_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }

    private void Confirm_Click(object sender, RoutedEventArgs e) => CloseWithAnimation(true);
    private void Cancel_Click(object sender, RoutedEventArgs e) => CloseWithAnimation(false);
}
