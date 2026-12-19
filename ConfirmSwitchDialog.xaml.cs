using System;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using DisplayDeck.Services;

namespace DisplayDeck;

public partial class ConfirmSwitchDialog : Window
{
    private static readonly double TotalSeconds = DisplaySwitch.Timeout.TotalSeconds;
    private readonly DisplaySwitch _change;
    private readonly DispatcherTimer _timer;
    private readonly Window? _anchorWindow;
    private double _trackFullWidth = 368;
    private bool _isClosing;

    internal ConfirmSwitchDialog(string profileName, DisplaySwitch change, Window? anchorWindow = null)
    {
        InitializeComponent();
        _anchorWindow = anchorWindow;

        TitleText.Text = L10n.T("confirmSwitch.title");
        SubtitleText.Text = L10n.F("confirmSwitch.sub", profileName);
        KeepBtn.Content = L10n.T("confirmSwitch.keep");
        RevertBtn.Content = L10n.T("confirmSwitch.revert");

        _change = change;
        CountdownText.Text = L10n.F("confirmSwitch.countdown", (int)Math.Ceiling(Math.Max(0, change.Remaining)));

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        _timer.Tick += Timer_Tick;

        Loaded += (_, _) =>
        {
            // Prefer the monitor where MainWindow currently resides; fall back to active primary if hidden or disconnected
            var target = WindowPlacementService.GetMonitorForWindow(_anchorWindow);
            if (target == null)
            {
                var mons = WindowPlacementService.GetActiveMonitors();
                target = mons.FirstOrDefault(m => m.IsPrimary) ?? mons.FirstOrDefault();
            }
            if (target != null)
                WindowPlacementService.CenterWindowOnMonitor(this, target);

            if (ProgressFill.Parent is FrameworkElement track && track.ActualWidth > 40)
                _trackFullWidth = track.ActualWidth;
            ProgressFill.Width = _trackFullWidth;

            Activate();
            KeepBtn.Focus();
            Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
                AnimationHelper.AnimateDialogOpen(DialogCard, DialogScale)));
            _timer.Start();
        };

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Revert_Click(this, new RoutedEventArgs());
            }
        };

        Closed += (_, _) => _timer.Stop();
    }

    private void CloseWithAnimation(bool keep)
    {
        if (_isClosing) return;
        if (keep) keep = _change.Keep();
        if (!keep) _ = _change.Revert();
        _isClosing = true;
        _timer.Stop();
        AnimationHelper.AnimateDialogClose(DialogCard, DialogScale, () =>
        {
            if (IsVisible) DialogResult = keep;
        });
    }

    private void Timer_Tick(object? sender, EventArgs e)
    {
        double rem = _change.Remaining;
        if (rem <= 0 || _change.Cancelled)
        {
            CloseWithAnimation(false);
            return;
        }

        int ceilSec = (int)Math.Ceiling(rem);
        CountdownText.Text = L10n.F("confirmSwitch.countdown", ceilSec);
        ProgressFill.Width = Math.Max(0, _trackFullWidth * (rem / TotalSeconds));
    }

    private void Keep_Click(object sender, RoutedEventArgs e) => CloseWithAnimation(true);

    private void Revert_Click(object sender, RoutedEventArgs e) => CloseWithAnimation(false);
}
