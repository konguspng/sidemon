using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace SidebarDiagnostics
{
    // Modern colour picker shown in a flyout under a colour swatch: saturation/brightness
    // square, hue strip, before/after preview, hex + RGB entry, presets and recent colours.
    // Changes are reported live (ColorChanged); Cancel/Escape restores the original colour.
    public partial class ColorPickerFlyout : UserControl
    {
        private static readonly string[] PRESETS =
        {
            // row 1: vivid
            "#E81123", "#F7630C", "#FFB900", "#16C60C", "#00B7C3", "#0078D4", "#4F6BED", "#8764B8", "#C239B3", "#E3008C",
            // row 2: deep
            "#A4262C", "#CA5010", "#986F0B", "#107C10", "#038387", "#004E8C", "#3B3A9C", "#5C2E91", "#881798", "#9B0062",
            // row 3: neutrals
            "#FFFFFF", "#E6E6E6", "#C8C8C8", "#A0A0A0", "#7A7A7A", "#555555", "#3A3A3A", "#2B2B2B", "#1C1C1C", "#000000"
        };

        private static readonly List<string> _recent = new List<string>();

        private const int RECENTMAX = 10;

        private double _h, _s, _v;

        private Color _original;

        private bool _updating;

        private bool _svDrag;

        private bool _hueDrag;

        public event Action<string> ColorChanged;

        // true = keep the colour, false = cancelled (original restored)
        public event Action<bool> CloseRequested;

        public ColorPickerFlyout()
        {
            InitializeComponent();

            foreach (string _hex in PRESETS)
            {
                PresetGrid.Children.Add(CreateChip(_hex));
            }

            PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape)
                {
                    e.Handled = true;
                    Cancel();
                }
            };
        }

        public string CurrentHex => ToHex(HsvToColor(_h, _s, _v));

        public void Open(string hex)
        {
            _original = TryParse(hex, out Color _c) ? _c : Colors.White;

            OldPreview.Background = new SolidColorBrush(_original);

            SetColor(_original, raise: false);
            RefreshRecent();
        }

        // record the final colour in the recent list (called by the host when committing)
        public static void AddRecent(string hex)
        {
            if (!TryParse(hex, out Color _c))
            {
                return;
            }

            string _norm = ToHex(_c);

            _recent.RemoveAll(r => string.Equals(r, _norm, StringComparison.OrdinalIgnoreCase));
            _recent.Insert(0, _norm);

            if (_recent.Count > RECENTMAX)
            {
                _recent.RemoveRange(RECENTMAX, _recent.Count - RECENTMAX);
            }
        }

        private void RefreshRecent()
        {
            RecentGrid.Children.Clear();

            foreach (string _hex in _recent)
            {
                RecentGrid.Children.Add(CreateChip(_hex));
            }

            for (int i = _recent.Count; i < RECENTMAX; i++)
            {
                RecentGrid.Children.Add(new Border());
            }

            RecentPanel.Visibility = _recent.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private FrameworkElement CreateChip(string hex)
        {
            TryParse(hex, out Color _c);

            Border _chip = new Border()
            {
                Height = 22,
                Margin = new Thickness(2),
                CornerRadius = new CornerRadius(4),
                Background = new SolidColorBrush(_c),
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                ToolTip = hex
            };
            _chip.SetResourceReference(Border.BorderBrushProperty, "SwatchBorder");

            _chip.MouseEnter += (s, e) => _chip.RenderTransform = new ScaleTransform(1.12, 1.12, 11, 11);
            _chip.MouseLeave += (s, e) => _chip.RenderTransform = null;
            _chip.MouseLeftButtonDown += (s, e) =>
            {
                SetColor(_c, raise: true);
                e.Handled = true;

                if (e.ClickCount == 2)
                {
                    Commit();
                }
            };

            return _chip;
        }

        // ---- state ----

        private void SetColor(Color color, bool raise)
        {
            ColorToHsv(color, out double _hue, out double _sat, out double _val);

            // keep the hue when the colour is grey/black so the square doesn't jump to red
            if (_sat > 0.0001 && _val > 0.0001)
            {
                _h = _hue;
            }

            _s = _sat;
            _v = _val;

            UpdateVisuals(updateText: true);

            if (raise)
            {
                ColorChanged?.Invoke(CurrentHex);
            }
        }

        private void UpdateVisuals(bool updateText)
        {
            Color _c = HsvToColor(_h, _s, _v);

            SvHue.Fill = new SolidColorBrush(HsvToColor(_h, 1, 1));
            HueThumb.Fill = new SolidColorBrush(HsvToColor(_h, 1, 1));
            NewPreview.Background = new SolidColorBrush(_c);
            SvThumb.Fill = new SolidColorBrush(_c);
            SvThumb.Stroke = _v > 0.6 && _s < 0.4 ? Brushes.Black : Brushes.White;

            PositionThumbs();

            if (updateText)
            {
                _updating = true;
                HexBox.Text = ToHex(_c);
                RBox.Text = _c.R.ToString(CultureInfo.InvariantCulture);
                GBox.Text = _c.G.ToString(CultureInfo.InvariantCulture);
                BBox.Text = _c.B.ToString(CultureInfo.InvariantCulture);
                _updating = false;
            }
        }

        private void PositionThumbs()
        {
            double _w = SvGrid.ActualWidth, _hgt = SvGrid.ActualHeight;

            Canvas.SetLeft(SvThumb, _s * _w - SvThumb.Width / 2);
            Canvas.SetTop(SvThumb, (1 - _v) * _hgt - SvThumb.Height / 2);

            double _hw = HueGrid.ActualWidth;
            Canvas.SetLeft(HueThumb, _h / 360d * Math.Max(0, _hw - HueThumb.Width));
            Canvas.SetTop(HueThumb, 0);
        }

        private void Sv_SizeChanged(object sender, SizeChangedEventArgs e) => PositionThumbs();

        private void Hue_SizeChanged(object sender, SizeChangedEventArgs e) => PositionThumbs();

        // ---- saturation / value square ----

        private void Sv_MouseDown(object sender, MouseButtonEventArgs e)
        {
            _svDrag = true;
            SvBorder.CaptureMouse();
            SvFromPoint(e.GetPosition(SvGrid));
            e.Handled = true;
        }

        private void Sv_MouseMove(object sender, MouseEventArgs e)
        {
            if (_svDrag)
            {
                SvFromPoint(e.GetPosition(SvGrid));
            }
        }

        private void Sv_MouseUp(object sender, MouseButtonEventArgs e)
        {
            SvBorder.ReleaseMouseCapture();
        }

        private void Sv_LostCapture(object sender, MouseEventArgs e)
        {
            _svDrag = false;
        }

        private void SvFromPoint(Point p)
        {
            double _w = Math.Max(1, SvGrid.ActualWidth), _hgt = Math.Max(1, SvGrid.ActualHeight);

            _s = Clamp01(p.X / _w);
            _v = Clamp01(1 - p.Y / _hgt);

            UpdateVisuals(updateText: true);
            ColorChanged?.Invoke(CurrentHex);
        }

        // ---- hue strip ----

        private void Hue_MouseDown(object sender, MouseButtonEventArgs e)
        {
            _hueDrag = true;
            HueGrid.CaptureMouse();
            HueFromPoint(e.GetPosition(HueGrid));
            e.Handled = true;
        }

        private void Hue_MouseMove(object sender, MouseEventArgs e)
        {
            if (_hueDrag)
            {
                HueFromPoint(e.GetPosition(HueGrid));
            }
        }

        private void Hue_MouseUp(object sender, MouseButtonEventArgs e)
        {
            HueGrid.ReleaseMouseCapture();
        }

        private void Hue_LostCapture(object sender, MouseEventArgs e)
        {
            _hueDrag = false;
        }

        private void HueFromPoint(Point p)
        {
            double _usable = Math.Max(1, HueGrid.ActualWidth - HueThumb.Width);

            _h = Clamp01((p.X - HueThumb.Width / 2) / _usable) * 360d;

            // picking a hue on a grey colour should show that hue
            if (_s < 0.05 && _v > 0.05)
            {
                _s = 1;
            }

            UpdateVisuals(updateText: true);
            ColorChanged?.Invoke(CurrentHex);
        }

        // ---- text entry ----

        private void Box_GotFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            (sender as TextBox)?.SelectAll();
        }

        private void HexBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                ApplyHex();
                e.Handled = true;
            }
        }

        private void HexBox_LostFocus(object sender, KeyboardFocusChangedEventArgs e) => ApplyHex();

        private void ApplyHex()
        {
            if (_updating)
            {
                return;
            }

            if (TryParse(HexBox.Text, out Color _c))
            {
                SetColor(_c, raise: true);
            }
            else
            {
                UpdateVisuals(updateText: true);
            }
        }

        private void Rgb_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                ApplyRgb();
                e.Handled = true;
            }
            else if (e.Key == Key.Up || e.Key == Key.Down)
            {
                StepRgb(sender as TextBox, e.Key == Key.Up ? 1 : -1);
                e.Handled = true;
            }
        }

        private void Rgb_MouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (sender is TextBox _box && _box.IsKeyboardFocusWithin)
            {
                StepRgb(_box, e.Delta > 0 ? 1 : -1);
                e.Handled = true;
            }
        }

        private void StepRgb(TextBox box, int delta)
        {
            if (box == null)
            {
                return;
            }

            int.TryParse(box.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int _val);
            box.Text = Math.Max(0, Math.Min(255, _val + delta * (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 10 : 1))).ToString(CultureInfo.InvariantCulture);
            ApplyRgb();
            box.SelectAll();
        }

        private void Rgb_LostFocus(object sender, KeyboardFocusChangedEventArgs e) => ApplyRgb();

        private void ApplyRgb()
        {
            if (_updating)
            {
                return;
            }

            if (TryByte(RBox.Text, out byte _r) && TryByte(GBox.Text, out byte _g) && TryByte(BBox.Text, out byte _b))
            {
                Color _c = Color.FromRgb(_r, _g, _b);

                if (_c != HsvToColor(_h, _s, _v))
                {
                    SetColor(_c, raise: true);
                }
            }
            else
            {
                UpdateVisuals(updateText: true);
            }
        }

        private static bool TryByte(string text, out byte value)
        {
            if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int _i))
            {
                value = (byte)Math.Max(0, Math.Min(255, _i));
                return true;
            }

            value = 0;
            return false;
        }

        // ---- actions ----

        private void OldPreview_MouseDown(object sender, MouseButtonEventArgs e)
        {
            SetColor(_original, raise: true);
            e.Handled = true;
        }

        private void Done_Click(object sender, RoutedEventArgs e) => Commit();

        private void Cancel_Click(object sender, RoutedEventArgs e) => Cancel();

        private void Commit()
        {
            // pick up a value typed but not yet confirmed
            ApplyHexIfFocused();
            CloseRequested?.Invoke(true);
        }

        private void Cancel()
        {
            ColorChanged?.Invoke(ToHex(_original));
            CloseRequested?.Invoke(false);
        }

        private void ApplyHexIfFocused()
        {
            if (HexBox.IsKeyboardFocusWithin)
            {
                ApplyHex();
            }
            else if (RBox.IsKeyboardFocusWithin || GBox.IsKeyboardFocusWithin || BBox.IsKeyboardFocusWithin)
            {
                ApplyRgb();
            }
        }

        // ---- colour maths ----

        private static double Clamp01(double v) => v < 0 ? 0 : (v > 1 ? 1 : v);

        public static string ToHex(Color c) => string.Format(CultureInfo.InvariantCulture, "#{0:X2}{1:X2}{2:X2}", c.R, c.G, c.B);

        public static bool TryParse(string text, out Color color)
        {
            color = Colors.White;

            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            string _t = text.Trim().TrimStart('#');

            if (_t.Length == 3)
            {
                _t = string.Concat(_t[0], _t[0], _t[1], _t[1], _t[2], _t[2]);
            }
            else if (_t.Length == 8)
            {
                _t = _t.Substring(2); // #AARRGGBB: alpha is not used
            }

            if (_t.Length != 6 || !int.TryParse(_t, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int _rgb))
            {
                try
                {
                    // named colours ("Red", "White")
                    object _named = ColorConverter.ConvertFromString(text.Trim());

                    if (_named is Color _nc)
                    {
                        color = Color.FromRgb(_nc.R, _nc.G, _nc.B);
                        return true;
                    }
                }
                catch
                {
                }

                return false;
            }

            color = Color.FromRgb((byte)((_rgb >> 16) & 0xFF), (byte)((_rgb >> 8) & 0xFF), (byte)(_rgb & 0xFF));
            return true;
        }

        private static void ColorToHsv(Color c, out double h, out double s, out double v)
        {
            double _r = c.R / 255d, _g = c.G / 255d, _b = c.B / 255d;
            double _max = Math.Max(_r, Math.Max(_g, _b)), _min = Math.Min(_r, Math.Min(_g, _b));
            double _d = _max - _min;

            h = 0;

            if (_d > 0)
            {
                if (_max == _r) h = 60 * (((_g - _b) / _d) % 6);
                else if (_max == _g) h = 60 * (((_b - _r) / _d) + 2);
                else h = 60 * (((_r - _g) / _d) + 4);
            }

            if (h < 0) h += 360;

            s = _max <= 0 ? 0 : _d / _max;
            v = _max;
        }

        private static Color HsvToColor(double h, double s, double v)
        {
            h = ((h % 360) + 360) % 360;

            double _c = v * s;
            double _x = _c * (1 - Math.Abs((h / 60d) % 2 - 1));
            double _m = v - _c;
            double _r, _g, _b;

            if (h < 60) { _r = _c; _g = _x; _b = 0; }
            else if (h < 120) { _r = _x; _g = _c; _b = 0; }
            else if (h < 180) { _r = 0; _g = _c; _b = _x; }
            else if (h < 240) { _r = 0; _g = _x; _b = _c; }
            else if (h < 300) { _r = _x; _g = 0; _b = _c; }
            else { _r = _c; _g = 0; _b = _x; }

            return Color.FromRgb(
                (byte)Math.Round((_r + _m) * 255),
                (byte)Math.Round((_g + _m) * 255),
                (byte)Math.Round((_b + _m) * 255));
        }
    }
}
