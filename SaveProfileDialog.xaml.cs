using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using DisplayDeck.Models;
using DisplayDeck.Services;

namespace DisplayDeck;

public partial class SaveProfileDialog : Window
{
    public string ProfileName => NameBox.Text.Trim();
    public string ProfileSubtitle => SubtitleBox.Text.Trim();
    public bool PinToHero => PinCheckBox.IsChecked == true;
    public bool IncludeBrightnessAndColor => IncludeBrightColorCheckBox.IsChecked == true;
    public uint HotkeyMods { get; private set; }
    public uint HotkeyVk { get; private set; }
    public string SelectedAccent =>
        TagBlue.IsChecked == true ? "blue" :
        TagPurple.IsChecked == true ? "purple" :
        TagEmerald.IsChecked == true ? "emerald" : "indigo";

    private readonly List<SavedPath>? _previewPaths;
    private readonly Func<uint, uint, string?>? _hotkeyConflictChecker;
    private bool _recordingHotkey;
    private bool _isClosing;

    public SaveProfileDialog(
        List<SavedPath>? previewPaths,
        string initialName = "",
        string initialSubtitle = "",
        string initialAccent = "indigo",
        bool initialPinned = false,
        bool isRenameMode = false,
        bool initialIncludeBrightColor = false,
        uint initialHotkeyMods = 0,
        uint initialHotkeyVk = 0,
        Func<uint, uint, string?>? hotkeyConflictChecker = null)
    {
        InitializeComponent();
        _previewPaths = previewPaths;
        _hotkeyConflictChecker = hotkeyConflictChecker;
        HotkeyMods = initialHotkeyMods;
        HotkeyVk = initialHotkeyVk;

        DialogTitleText.Text = isRenameMode ? L10n.T("dlg.editTitle") : L10n.T("dlg.saveTitle");
        NameLabel.Text = L10n.T("dlg.nameLabel");
        SubLabel.Text = L10n.T("dlg.subLabel");
        AccentLabel.Text = L10n.T("dlg.accentLabel");
        HotkeyLabel.Text = L10n.T("dlg.hotkeyLabel");
        ClearHotkeyBtn.Content = L10n.T("set.hk.clear");
        TagIndigo.Content = L10n.T("dlg.indigo");
        TagBlue.Content = L10n.T("dlg.blue");
        TagPurple.Content = L10n.T("dlg.purple");
        TagEmerald.Content = L10n.T("dlg.emerald");
        IncludeBrightColorCheckBox.Content = L10n.T("dlg.includeBrightColor");
        IncludeBrightColorCheckBox.IsChecked = initialIncludeBrightColor;
        PinCheckBox.Content = L10n.T("dlg.pinCheck");
        PinCheckBox.IsChecked = initialPinned;
        CancelBtn.Content = L10n.T("dlg.cancel");
        ConfirmBtn.Content = isRenameMode ? L10n.T("dlg.saveEdit") : L10n.T("dlg.save");

        RefreshHotkeyBoxText();

        if (isRenameMode)
        {
            PreviewContainer.Visibility = Visibility.Collapsed;
        }

        NameBox.Text = initialName;
        SubtitleBox.Text = initialSubtitle;
        switch (initialAccent)
        {
            case "blue": TagBlue.IsChecked = true; break;
            case "purple": TagPurple.IsChecked = true; break;
            case "emerald": TagEmerald.IsChecked = true; break;
            default: TagIndigo.IsChecked = true; break;
        }

        Loaded += (_, _) =>
        {
            NameBox.Focus();
            NameBox.SelectAll();
            if (_previewPaths != null && _previewPaths.Count > 0 && !isRenameMode)
            {
                RenderMiniTopology(PreviewCanvas, _previewPaths, "#434AF9", 410, 124, topPad: 12, bottomPad: 28, sidePad: 16);
                int srcCount = _previewPaths.Select(p => $"{p.SourceAdapterPath}:{p.SourceId}").Distinct().Count();
                bool hasHdr = _previewPaths.Any(p => p.HdrEnabled);
                double maxHz = _previewPaths.Max(p => p.RefreshHz);
                string outTxt = _previewPaths.Count > srcCount ? L10n.F("card.outputs", _previewPaths.Count) : "";
                PreviewSummaryText.Text = L10n.F("card.stats", srcCount, outTxt, $"{maxHz:0}", hasHdr ? " · HDR" : "");
            }

            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Render, new Action(() =>
                AnimationHelper.AnimateDialogOpen(DialogCard, DialogScale)));
        };

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && !_recordingHotkey)
            {
                e.Handled = true;
                CloseWithAnimation(false);
            }
        };
    }

    private void RefreshHotkeyBoxText()
    {
        if (_recordingHotkey)
        {
            HotkeyBoxText.Text = L10n.T("set.hk.recording");
            HotkeyBoxText.SetResourceReference(TextBlock.ForegroundProperty, "BrandBrush");
            HotkeyBoxBorder.SetResourceReference(Border.BorderBrushProperty, "BrandBrush");
        }
        else if (HotkeyVk != 0)
        {
            HotkeyBoxText.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
            WindowPlacementService.PopulateHotkeyTextBlock(HotkeyBoxText, HotkeyMods, HotkeyVk);
            HotkeyBoxBorder.SetResourceReference(Border.BorderBrushProperty, "BorderSubtleBrush");
        }
        else
        {
            HotkeyBoxText.Text = L10n.T("dlg.hotkeyHint");
            HotkeyBoxText.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
            HotkeyBoxBorder.SetResourceReference(Border.BorderBrushProperty, "BorderSubtleBrush");
        }
    }

    private void HotkeyBox_Click(object sender, MouseButtonEventArgs e)
    {
        _recordingHotkey = true;
        HotkeyBoxBorder.Focus();
        RefreshHotkeyBoxText();
    }

    private void HotkeyBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_recordingHotkey)
        {
            _recordingHotkey = false;
            RefreshHotkeyBoxText();
        }
    }

    private void HotkeyBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!_recordingHotkey) return;
        e.Handled = true;

        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Escape)
        {
            _recordingHotkey = false;
            RefreshHotkeyBoxText();
            return;
        }
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
            return;

        uint mods = 0;
        if ((Keyboard.Modifiers & ModifierKeys.Alt) != 0) mods |= 0x0001;
        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0) mods |= 0x0002;
        if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) mods |= 0x0004;
        if ((Keyboard.Modifiers & ModifierKeys.Windows) != 0) mods |= 0x0008;

        if (!WindowPlacementService.IsValidGlobalHotkey(mods, key))
        {
            _recordingHotkey = false;
            RefreshHotkeyBoxText();
            AppDialog.Alert(this, L10n.T("dlg.infoTitle"), L10n.T("toast.hotkeyNeedModifier"), AppDialogKind.Info);
            return;
        }

        uint vk = (uint)KeyInterop.VirtualKeyFromKey(key);
        if (vk == 0) return;

        HotkeyMods = mods;
        HotkeyVk = vk;
        _recordingHotkey = false;
        RefreshHotkeyBoxText();
    }

    private void ClearHotkey_Click(object sender, RoutedEventArgs e)
    {
        HotkeyMods = 0;
        HotkeyVk = 0;
        _recordingHotkey = false;
        RefreshHotkeyBoxText();
    }

    /// <summary>
    /// Renders a pixel-accurate, dead-centered proportional monitor topology diagram onto the given Canvas.
    /// </summary>
    public static void RenderMiniTopology(
        Canvas canvas,
        List<SavedPath> paths,
        string accentHex,
        double canvasWidth,
        double canvasHeight,
        double topPad = 26,
        double bottomPad = 28,
        double sidePad = 14)
    {
        canvas.Children.Clear();
        if (paths == null || paths.Count == 0) return;

        var groups = paths
            .GroupBy(p => $"{p.SourceAdapterPath}:{p.SourceId}")
            .Select(g => new
            {
                Items = g.ToList(),
                X = (double)g.First().SrcPosX,
                Y = (double)g.First().SrcPosY,
                W = (double)Math.Max(1, g.First().LogicalWidth),
                H = (double)Math.Max(1, g.First().LogicalHeight),
                IsPrimary = g.First().SrcPosX == 0 && g.First().SrcPosY == 0,
                HasHdr = g.Any(x => x.HdrEnabled),
                MaxHz = g.Max(x => x.RefreshHz)
            })
            .OrderBy(g => g.X)
            .ThenBy(g => g.Y)
            .ToList();

        double minX = groups.Min(g => g.X);
        double minY = groups.Min(g => g.Y);
        double maxX = groups.Max(g => g.X + g.W);
        double maxY = groups.Max(g => g.Y + g.H);
        double totalW = Math.Max(1, maxX - minX);
        double totalH = Math.Max(1, maxY - minY);

        double availW = Math.Max(40, canvasWidth - sidePad * 2);
        double availH = Math.Max(32, canvasHeight - topPad - bottomPad);

        double scale = Math.Min(availW / totalW, availH / totalH);
        if (groups.Count == 1)
        {
            double maxSingleW = availW * 0.56;
            double maxSingleH = availH * 0.92;
            scale = Math.Min(scale, Math.Min(maxSingleW / totalW, maxSingleH / totalH));
        }

        double drawW = totalW * scale;
        double drawH = totalH * scale;
        double startX = sidePad + (availW - drawW) / 2.0;
        double startY = topPad + (availH - drawH) / 2.0;

        var accentColor = (Color)ColorConverter.ConvertFromString(accentHex);
        var accentDark = Color.FromArgb(255,
            (byte)Math.Max(0, accentColor.R - 18),
            (byte)Math.Max(0, accentColor.G - 10),
            (byte)Math.Min(255, accentColor.B + 10));
        bool isDark = ThemeService.IsDarkActive;
        var tileBg = isDark ? ThemeService.FrozenBrush(Color.FromRgb(45, 51, 70)) : Brushes.White;
        var tileBorder = isDark ? ThemeService.FrozenBrush(Color.FromRgb(71, 85, 105)) : ThemeService.FrozenBrush(Color.FromRgb(203, 213, 225));
        var tileText = isDark ? ThemeService.FrozenBrush(Color.FromRgb(243, 244, 246)) : ThemeService.FrozenBrush(Color.FromRgb(37, 37, 37));
        var tileSub = isDark ? ThemeService.FrozenBrush(Color.FromRgb(156, 163, 175)) : ThemeService.FrozenBrush(Color.FromRgb(105, 111, 122));
        var primaryGrad = new LinearGradientBrush(accentColor, accentDark, 45);
        primaryGrad.Freeze();
        var primarySub = ThemeService.FrozenBrush(Color.FromArgb(225, 255, 255, 255));

        int nextDisplayNum = 1;
        for (int gi = 0; gi < groups.Count; gi++)
        {
            var grp = groups[gi];
            double gap = groups.Count > 1 ? 3.5 : 0;
            double rx = startX + (grp.X - minX) * scale + gap / 2.0;
            double ry = startY + (grp.Y - minY) * scale + gap / 2.0;
            double rw = Math.Max(26, grp.W * scale - gap);
            double rh = Math.Max(22, grp.H * scale - gap);

            string badgeText;
            if (grp.Items.Count > 1)
            {
                var nums = new List<int>();
                for (int k = 0; k < grp.Items.Count; k++) nums.Add(nextDisplayNum++);
                badgeText = string.Join("|", nums);
            }
            else
            {
                badgeText = (nextDisplayNum++).ToString();
            }

            var border = new Border
            {
                Width = rw,
                Height = rh,
                CornerRadius = new CornerRadius(5),
                Background = grp.IsPrimary ? primaryGrad : tileBg,
                BorderBrush = grp.IsPrimary ? Brushes.White : tileBorder,
                BorderThickness = new Thickness(grp.IsPrimary ? 1.5 : 1)
            };

            var stack = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            };

            stack.Children.Add(new TextBlock
            {
                Text = grp.IsPrimary ? $"★ {badgeText}" : badgeText,
                FontSize = rw < 42 ? 10 : 12,
                FontWeight = FontWeights.Bold,
                Foreground = grp.IsPrimary ? Brushes.White : tileText,
                HorizontalAlignment = HorizontalAlignment.Center
            });

            if (rh >= 34 && rw >= 44)
            {
                string sub = $"{grp.MaxHz:0}Hz" + (grp.HasHdr ? " HDR" : "");
                stack.Children.Add(new TextBlock
                {
                    Text = sub,
                    FontSize = 9,
                    Foreground = grp.IsPrimary ? primarySub : tileSub,
                    HorizontalAlignment = HorizontalAlignment.Center
                });
            }

            border.Child = stack;
            Canvas.SetLeft(border, rx);
            Canvas.SetTop(border, ry);
            canvas.Children.Add(border);
        }
    }

    public static void RenderSystemPresetDiagram(Canvas canvas, string systemAction, string accentHex, double canvasWidth, double canvasHeight)
    {
        canvas.Children.Clear();
        bool isDark = ThemeService.IsDarkActive;
        var accentBrush = ThemeService.FrozenBrush(accentHex);
        var whiteBrush = isDark ? ThemeService.FrozenBrush(Color.FromRgb(45, 51, 70)) : Brushes.White;
        var borderBrush = isDark ? ThemeService.FrozenBrush(Color.FromRgb(71, 85, 105)) : ThemeService.FrozenBrush(Color.FromRgb(203, 213, 225));
        var textBrush = isDark ? ThemeService.FrozenBrush(Color.FromRgb(243, 244, 246)) : ThemeService.FrozenBrush(Color.FromRgb(37, 37, 37));

        double topPad = 26, bottomPad = 28;
        double centerX = canvasWidth / 2.0;
        double centerY = topPad + (canvasHeight - topPad - bottomPad) / 2.0;

        Border MakeTile(double w, double h, string label, bool primary)
        {
            var b = new Border
            {
                Width = w,
                Height = h,
                CornerRadius = new CornerRadius(5),
                Background = primary ? accentBrush : whiteBrush,
                BorderBrush = primary ? Brushes.White : borderBrush,
                BorderThickness = new Thickness(primary ? 1.5 : 1)
            };
            b.Child = new TextBlock
            {
                Text = label,
                FontSize = 11.5,
                FontWeight = FontWeights.Bold,
                Foreground = primary ? Brushes.White : textBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            return b;
        }

        switch (systemAction.ToLowerInvariant())
        {
            case "extend":
            {
                double w = 68, h = 48, gap = 8;
                var b1 = MakeTile(w, h, "★ 1", true);
                var b2 = MakeTile(w, h, "2", false);
                Canvas.SetLeft(b1, centerX - w - gap / 2.0);
                Canvas.SetTop(b1, centerY - h / 2.0);
                Canvas.SetLeft(b2, centerX + gap / 2.0);
                Canvas.SetTop(b2, centerY - h / 2.0);
                canvas.Children.Add(b1);
                canvas.Children.Add(b2);
                break;
            }
            case "primary":
            {
                double w = 92, h = 56;
                var b1 = MakeTile(w, h, "★ 1", true);
                Canvas.SetLeft(b1, centerX - w / 2.0);
                Canvas.SetTop(b1, centerY - h / 2.0);
                canvas.Children.Add(b1);
                break;
            }
            case "clone":
            {
                double w = 78, h = 50;
                var back = MakeTile(w, h, "", false);
                var front = MakeTile(w, h, "1 | 2", true);
                Canvas.SetLeft(back, centerX - w / 2.0 + 10);
                Canvas.SetTop(back, centerY - h / 2.0 - 8);
                Canvas.SetLeft(front, centerX - w / 2.0 - 8);
                Canvas.SetTop(front, centerY - h / 2.0 + 6);
                canvas.Children.Add(back);
                canvas.Children.Add(front);
                break;
            }
        }
    }

    private void Header_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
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

    private void Cancel_Click(object sender, RoutedEventArgs e) => CloseWithAnimation(false);

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(NameBox.Text))
        {
            AppDialog.Alert(this, L10n.T("dlg.infoTitle"), L10n.T("dlg.nameRequired"), AppDialogKind.Info);
            NameBox.Focus();
            return;
        }
        if (HotkeyVk != 0 && _hotkeyConflictChecker != null)
        {
            string? conflict = _hotkeyConflictChecker(HotkeyMods, HotkeyVk);
            if (conflict != null)
            {
                AppDialog.Alert(this, L10n.T("dlg.infoTitle"),
                    L10n.F("toast.hotkeyDup", WindowPlacementService.FormatHotkey(HotkeyMods, HotkeyVk), conflict),
                    AppDialogKind.Info);
                return;
            }
        }
        CloseWithAnimation(true);
    }
}
