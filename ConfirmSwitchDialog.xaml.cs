using System;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using DisplayDeck.Services;

namespace DisplayDeck;

public partial class ConfirmSwitchDialog : Window
{
    private const double TotalSeconds = 15.0;
    private readonly DateTime _deadlineUtc;
    private readonly DispatcherTimer _timer;
    private readonly Window? _anchorWindow;
    private double _trackFullWidth = 368;
    private bool _isClosing;

    public ConfirmSwitchDialog(string profileName, Window? anchorWindow = null)
    {
        InitializeComponent();
        _anchorWindow = anchorWindow;

        TitleText.Text = L10n.T("confirmSwitch.title");
        SubtitleText.Text = L10n.F("confirmSwitch.sub", profileName);
        KeepBtn.Content = L10n.T("confirmSwitch.keep");
        RevertBtn.Content = L10n.T("confirmSwitch.revert");

        _deadlineUtc = DateTime.UtcNow.AddSeconds(TotalSeconds);
        CountdownText.Text = L10n.F("confirmSwitch.countdown", (int)TotalSeconds);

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
        _isClosing = true;
        _timer.Stop();
        AnimationHelper.AnimateDialogClose(DialogCard, DialogScale, () =>
        {
            DialogResult = keep;
            Close();
        });
    }

    private void Timer_Tick(object? sender, EventArgs e)
    {
        double rem = (_deadlineUtc - DateTime.UtcNow).TotalSeconds;
        if (rem <= 0)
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
