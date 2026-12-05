using System;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using SidebarDiagnostics.Monitoring;

namespace SidebarDiagnostics
{
    // Lightweight inline sparkline FrameworkElement rendered via OnRender with cached frozen
    // StreamGeometry, Pen, Brush, and FormattedText. Zero Effects, zero animations, zero work
    // while hidden/paused, and geometry rebuilt only when a new sample arrives while visible.
    public sealed class Sparkline : FrameworkElement
    {
        private static bool _renderingEnabled = true;

        // Raised (on whatever thread flips the flag) when rendering is turned back on, so every
        // live sparkline redraws immediately instead of waiting for its next sample.
        public static event Action RenderingResumed;

        public static bool RenderingEnabled
        {
            get { return _renderingEnabled; }
            set
            {
                if (_renderingEnabled == value) return;
                _renderingEnabled = value;
                if (value) RenderingResumed?.Invoke();
            }
        }

        private static readonly Color HotColor = Color.FromArgb(0xFF, 0xFF, 0xB0, 0x2E);
        private static readonly Color CritColor = Color.FromArgb(0xFF, 0xFF, 0x4D, 0x4F);
        private static readonly Color DefaultAccentColor = Color.FromArgb(0xFF, 0x22, 0xD3, 0xEE);
        private static readonly Color DefaultLabelColor = Color.FromArgb(0xB0, 0xE6, 0xED, 0xF5);
        private static readonly Color DefaultSecondaryColor = Color.FromArgb(0x8C, 0xC8, 0xD4, 0xE3);

        public static readonly DependencyProperty HistoryProperty = DependencyProperty.Register(
            nameof(History), typeof(SparklineHistory), typeof(Sparkline),
            new FrameworkPropertyMetadata(null, OnHistoryChanged));

        public static readonly DependencyProperty AccentBrushProperty = DependencyProperty.Register(
            nameof(AccentBrush), typeof(Brush), typeof(Sparkline),
            new FrameworkPropertyMetadata(null, OnVisualStyleChanged));

        public static readonly DependencyProperty SecondaryBrushProperty = DependencyProperty.Register(
            nameof(SecondaryBrush), typeof(Brush), typeof(Sparkline),
            new FrameworkPropertyMetadata(null, OnVisualStyleChanged));

        public static readonly DependencyProperty LabelBrushProperty = DependencyProperty.Register(
            nameof(LabelBrush), typeof(Brush), typeof(Sparkline),
            new FrameworkPropertyMetadata(null, OnVisualStyleChanged));

        public static readonly DependencyProperty InsetBackgroundBrushProperty = DependencyProperty.Register(
            nameof(InsetBackgroundBrush), typeof(Brush), typeof(Sparkline),
            new FrameworkPropertyMetadata(null, OnVisualStyleChanged));

        public static readonly DependencyProperty IsClassicProperty = DependencyProperty.Register(
            nameof(IsClassic), typeof(bool), typeof(Sparkline),
            new FrameworkPropertyMetadata(false, OnVisualStyleChanged));

        public static readonly DependencyProperty CornerRadiusProperty = DependencyProperty.Register(
            nameof(CornerRadius), typeof(double), typeof(Sparkline),
            new FrameworkPropertyMetadata(5d, OnLayoutVisualChanged));

        public static readonly DependencyProperty LabelFontFamilyProperty = DependencyProperty.Register(
            nameof(LabelFontFamily), typeof(FontFamily), typeof(Sparkline),
            new FrameworkPropertyMetadata(SystemFonts.MessageFontFamily, OnVisualStyleChanged));

        public SparklineHistory History
        {
            get { return (SparklineHistory)GetValue(HistoryProperty); }
            set { SetValue(HistoryProperty, value); }
        }

        public Brush AccentBrush
        {
            get { return (Brush)GetValue(AccentBrushProperty); }
            set { SetValue(AccentBrushProperty, value); }
        }

        public Brush SecondaryBrush
        {
            get { return (Brush)GetValue(SecondaryBrushProperty); }
            set { SetValue(SecondaryBrushProperty, value); }
        }

        public Brush LabelBrush
        {
            get { return (Brush)GetValue(LabelBrushProperty); }
            set { SetValue(LabelBrushProperty, value); }
        }

        public Brush InsetBackgroundBrush
        {
            get { return (Brush)GetValue(InsetBackgroundBrushProperty); }
            set { SetValue(InsetBackgroundBrushProperty, value); }
        }

        public bool IsClassic
        {
            get { return (bool)GetValue(IsClassicProperty); }
            set { SetValue(IsClassicProperty, value); }
        }

        public double CornerRadius
        {
            get { return (double)GetValue(CornerRadiusProperty); }
            set { SetValue(CornerRadiusProperty, value); }
        }

        public FontFamily LabelFontFamily
        {
            get { return (FontFamily)GetValue(LabelFontFamilyProperty); }
            set { SetValue(LabelFontFamilyProperty, value); }
        }

        // Pre-allocated scratch buffers (never allocated per tick)
        private double[] _primaryScratch;
        private double[] _secondaryScratch;

        // Cached frozen geometries & resources
        private StreamGeometry _lineGeometry;
        private StreamGeometry _fillGeometry;
        private StreamGeometry _secondaryLineGeometry;
        private RectangleGeometry _clipGeometry;
        private double _clipW = -1d;
        private double _clipH = -1d;
        private double _clipR = -1d;

        private Pen _primaryPen;
        private LinearGradientBrush _primaryFillBrush;
        private Color _cachedPrimaryColor;
        private bool _cachedPrimaryIsClassic;
        private bool _hasPrimaryResources;

        private Pen _secondaryPen;
        private Color _cachedSecondaryColor;
        private bool _hasSecondaryResources;

        private Brush _cachedInsetBrush;
        private Color _cachedInsetColor;
        private bool _hasInsetBrush;

        private SolidColorBrush _cachedLabelBrush;
        private Color _cachedLabelColor;
        private bool _hasLabelBrush;
        private FormattedText _cachedFormattedLabel;
        private string _cachedLabelText;
        private FontFamily _cachedLabelFont;
        private double _cachedPixelsPerDip = -1d;

        private SparklineHistory _subscribedHistory;
        private bool _dirty = true;
        private int _lastRenderedVersion = -1;
        private double _lastBuildWidth = -1d;
        private double _lastBuildHeight = -1d;
        private Color _resolvedLineColor = DefaultAccentColor;
        private string _resolvedMaxLabel = string.Empty;

        public Sparkline()
        {
            Focusable = false;
            IsHitTestVisible = false;
            Height = 28d;
            SnapsToDevicePixels = false;
            Loaded += OnLoaded;
            Unloaded += OnUnloaded;
            IsVisibleChanged += OnIsVisibleChanged;
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            RenderingResumed -= OnRenderingResumed;
            RenderingResumed += OnRenderingResumed;
            AttachSubscription(History);
            _dirty = true;
            if (IsVisible && RenderingEnabled)
            {
                InvalidateVisual();
            }
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            RenderingResumed -= OnRenderingResumed;
            DetachSubscription();
        }

        private void OnRenderingResumed()
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(OnRenderingResumed), System.Windows.Threading.DispatcherPriority.Background);
                return;
            }

            _dirty = true;
            if (IsVisible)
            {
                InvalidateVisual();
            }
        }

        private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if ((bool)e.NewValue && RenderingEnabled && _dirty)
            {
                InvalidateVisual();
            }
        }

        private static void OnHistoryChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var control = (Sparkline)d;
            control.DetachSubscription();
            control._lastRenderedVersion = -1;
            control._dirty = true;
            if (control.IsLoaded)
            {
                control.AttachSubscription(e.NewValue as SparklineHistory);
            }
            if (control.IsVisible && RenderingEnabled)
            {
                control.InvalidateVisual();
            }
        }

        private static void OnVisualStyleChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var control = (Sparkline)d;
            control._hasPrimaryResources = false;
            control._hasSecondaryResources = false;
            control._hasInsetBrush = false;
            control._hasLabelBrush = false;
            control._cachedFormattedLabel = null;
            control._dirty = true;
            if (control.IsVisible && RenderingEnabled)
            {
                control.InvalidateVisual();
            }
        }

        private static void OnLayoutVisualChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var control = (Sparkline)d;
            control._clipW = -1d;
            control._dirty = true;
            if (control.IsVisible && RenderingEnabled)
            {
                control.InvalidateVisual();
            }
        }

        private void AttachSubscription(SparklineHistory history)
        {
            if (history == null || ReferenceEquals(_subscribedHistory, history))
            {
                return;
            }

            DetachSubscription();
            _subscribedHistory = history;
            history.Updated += OnHistoryUpdated;
        }

        private void DetachSubscription()
        {
            if (_subscribedHistory != null)
            {
                _subscribedHistory.Updated -= OnHistoryUpdated;
                _subscribedHistory = null;
            }
        }

        private void OnHistoryUpdated()
        {
            _dirty = true;
            if (!IsVisible || !RenderingEnabled)
            {
                return;
            }

            InvalidateVisual();
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            double w = double.IsInfinity(availableSize.Width) ? 160d : Math.Max(0d, availableSize.Width);
            double h = double.IsNaN(Height) ? 28d : Height;
            return new Size(w, h);
        }

        protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
        {
            base.OnRenderSizeChanged(sizeInfo);
            _dirty = true;
            if (IsVisible && RenderingEnabled)
            {
                InvalidateVisual();
            }
        }

        protected override void OnRender(DrawingContext dc)
        {
            // While paused, WPF may still ask for a render pass (layout, DPI, theme): draw the
            // last geometry instead of nothing, otherwise the graph vanishes until the next sample.
            if (!IsVisible)
            {
                return;
            }

            double width = ActualWidth;
            double height = ActualHeight;
            if (width <= 2d || height <= 2d)
            {
                return;
            }

            SparklineHistory history = History;
            if (history == null || !history.IsAllocated)
            {
                return;
            }

            bool needRebuild = RenderingEnabled && (_dirty ||
                               history.SampleVersion != _lastRenderedVersion ||
                               Math.Abs(width - _lastBuildWidth) > 0.25d ||
                               Math.Abs(height - _lastBuildHeight) > 0.25d);
            if (!RenderingEnabled && _lineGeometry == null)
            {
                needRebuild = true;
            }

            if (needRebuild)
            {
                RebuildGeometry(history, width, height);
            }

            EnsureClip(width, height);
            dc.PushClip(_clipGeometry);
            try
            {
                Brush inset = GetInsetBrush();
                if (inset != null)
                {
                    dc.DrawRectangle(inset, null, new Rect(0d, 0d, width, height));
                }

                EnsurePrimaryResources(_resolvedLineColor, IsClassic);

                if (_fillGeometry != null && _primaryFillBrush != null)
                {
                    dc.DrawGeometry(_primaryFillBrush, null, _fillGeometry);
                }

                if (_secondaryLineGeometry != null)
                {
                    EnsureSecondaryResources();
                    if (_secondaryPen != null)
                    {
                        dc.DrawGeometry(null, _secondaryPen, _secondaryLineGeometry);
                    }
                }

                if (_lineGeometry != null && _primaryPen != null)
                {
                    dc.DrawGeometry(null, _primaryPen, _lineGeometry);
                }

                if (!string.IsNullOrEmpty(_resolvedMaxLabel))
                {
                    FormattedText labelFt = GetOrBuildLabelText(_resolvedMaxLabel);
                    if (labelFt != null)
                    {
                        double tx = Math.Max(3d, width - labelFt.Width - 4d);
                        double ty = 0.5d;
                        dc.DrawText(labelFt, new Point(tx, ty));
                    }
                }
            }
            finally
            {
                dc.Pop();
            }
        }

        private void RebuildGeometry(SparklineHistory history, double width, double height)
        {
            int cap = history.Capacity;
            if (_primaryScratch == null || _primaryScratch.Length < cap)
            {
                _primaryScratch = new double[cap];
            }

            if (history.IsDualSeries && (_secondaryScratch == null || _secondaryScratch.Length < cap))
            {
                _secondaryScratch = new double[cap];
            }

            history.CopySnapshot(
                _primaryScratch,
                history.IsDualSeries ? _secondaryScratch : null,
                out int count,
                out int capacity,
                out double peakValue,
                out double currentValue,
                out double alertThreshold,
                out bool currentIsAlert,
                out string maxLabel,
                out int version);

            _lastRenderedVersion = version;
            _lastBuildWidth = width;
            _lastBuildHeight = height;
            _dirty = false;
            _resolvedMaxLabel = maxLabel;
            _resolvedLineColor = ResolveLineColor(history, currentValue, alertThreshold, currentIsAlert);

            if (count <= 0)
            {
                _lineGeometry = null;
                _fillGeometry = null;
                _secondaryLineGeometry = null;
                return;
            }

            double yMax;
            if (history.IsPercentScale)
            {
                yMax = peakValue > 100d ? peakValue : 100d;
            }
            else
            {
                yMax = peakValue > 0d ? peakValue * 1.15d : 1d;
            }

            const double topPad = 7.0d;
            const double bottomPad = 1.0d;
            double plotBottom = height - bottomPad;
            double plotHeight = Math.Max(1d, plotBottom - topPad);
            double stepX = capacity > 1 ? width / (capacity - 1) : width;

            BuildSeriesGeometries(_primaryScratch, count, width, stepX, plotBottom, plotHeight, yMax, buildFill: true, out _lineGeometry, out _fillGeometry);

            if (history.IsDualSeries && _secondaryScratch != null)
            {
                BuildSeriesGeometries(_secondaryScratch, count, width, stepX, plotBottom, plotHeight, yMax, buildFill: false, out _secondaryLineGeometry, out _);
            }
            else
            {
                _secondaryLineGeometry = null;
            }
        }

        private static void BuildSeriesGeometries(
            double[] data,
            int count,
            double width,
            double stepX,
            double plotBottom,
            double plotHeight,
            double yMax,
            bool buildFill,
            out StreamGeometry lineGeo,
            out StreamGeometry fillGeo)
        {
            double invMax = yMax > 0d ? 1d / yMax : 0d;

            var line = new StreamGeometry();
            using (StreamGeometryContext ctx = line.Open())
            {
                if (count == 1)
                {
                    double y = MapY(data[0], invMax, plotBottom, plotHeight);
                    double xStart = Math.Max(0d, width - Math.Max(stepX, 4d));
                    ctx.BeginFigure(new Point(xStart, y), isFilled: false, isClosed: false);
                    ctx.LineTo(new Point(width, y), isStroked: true, isSmoothJoin: true);
                }
                else
                {
                    double x0 = width - (count - 1) * stepX;
                    double y0 = MapY(data[0], invMax, plotBottom, plotHeight);
                    ctx.BeginFigure(new Point(x0, y0), isFilled: false, isClosed: false);

                    for (int i = 1; i < count; i++)
                    {
                        double x = width - (count - 1 - i) * stepX;
                        double y = MapY(data[i], invMax, plotBottom, plotHeight);
                        ctx.LineTo(new Point(x, y), isStroked: true, isSmoothJoin: true);
                    }
                }
            }
            line.Freeze();
            lineGeo = line;

            if (!buildFill)
            {
                fillGeo = null;
                return;
            }

            var fill = new StreamGeometry();
            using (StreamGeometryContext ctx = fill.Open())
            {
                if (count == 1)
                {
                    double y = MapY(data[0], invMax, plotBottom, plotHeight);
                    double xStart = Math.Max(0d, width - Math.Max(stepX, 4d));
                    ctx.BeginFigure(new Point(xStart, plotBottom), isFilled: true, isClosed: true);
                    ctx.LineTo(new Point(xStart, y), isStroked: false, isSmoothJoin: false);
                    ctx.LineTo(new Point(width, y), isStroked: false, isSmoothJoin: false);
                    ctx.LineTo(new Point(width, plotBottom), isStroked: false, isSmoothJoin: false);
                }
                else
                {
                    double x0 = width - (count - 1) * stepX;
                    double y0 = MapY(data[0], invMax, plotBottom, plotHeight);
                    ctx.BeginFigure(new Point(x0, plotBottom), isFilled: true, isClosed: true);
                    ctx.LineTo(new Point(x0, y0), isStroked: false, isSmoothJoin: false);

                    for (int i = 1; i < count; i++)
                    {
                        double x = width - (count - 1 - i) * stepX;
                        double y = MapY(data[i], invMax, plotBottom, plotHeight);
                        ctx.LineTo(new Point(x, y), isStroked: false, isSmoothJoin: false);
                    }

                    ctx.LineTo(new Point(width, plotBottom), isStroked: false, isSmoothJoin: false);
                }
            }
            fill.Freeze();
            fillGeo = fill;
        }

        private static double MapY(double value, double invMax, double plotBottom, double plotHeight)
        {
            double frac = value * invMax;
            if (frac < 0d) frac = 0d;
            else if (frac > 1d) frac = 1d;
            return plotBottom - frac * plotHeight;
        }

        private Color ResolveLineColor(SparklineHistory history, double currentValue, double alertThreshold, bool currentIsAlert)
        {
            Color baseColor = ExtractColor(AccentBrush, DefaultAccentColor);

            if (IsClassic)
            {
                return Color.FromArgb(0xFF, baseColor.R, baseColor.G, baseColor.B);
            }

            if (currentIsAlert)
            {
                return CritColor;
            }

            if (history.IsPercentScale)
            {
                double clamped = Math.Max(0d, Math.Min(100d, currentValue));
                double redThreshold = alertThreshold > 0d ? alertThreshold : 85d;
                if (clamped >= redThreshold)
                {
                    return CritColor;
                }

                if (clamped >= 70d)
                {
                    return HotColor;
                }
            }

            return Color.FromArgb(0xFF, baseColor.R, baseColor.G, baseColor.B);
        }

        private void EnsureClip(double width, double height)
        {
            double r = Math.Max(0d, CornerRadius);
            if (_clipGeometry != null &&
                Math.Abs(_clipW - width) < 0.01d &&
                Math.Abs(_clipH - height) < 0.01d &&
                Math.Abs(_clipR - r) < 0.01d)
            {
                return;
            }

            var clip = new RectangleGeometry(new Rect(0d, 0d, width, height), r, r);
            clip.Freeze();
            _clipGeometry = clip;
            _clipW = width;
            _clipH = height;
            _clipR = r;
        }

        private void EnsurePrimaryResources(Color color, bool isClassic)
        {
            if (_hasPrimaryResources && _cachedPrimaryColor == color && _cachedPrimaryIsClassic == isClassic)
            {
                return;
            }

            var strokeBrush = new SolidColorBrush(color);
            strokeBrush.Freeze();

            var pen = new Pen(strokeBrush, 1.5d)
            {
                LineJoin = PenLineJoin.Round,
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round
            };
            pen.Freeze();

            // Modern: 25% -> 0%; Classic: 20% -> 0%
            byte topAlpha = isClassic ? (byte)51 : (byte)64;
            var gradient = new LinearGradientBrush
            {
                StartPoint = new Point(0d, 0d),
                EndPoint = new Point(0d, 1d)
            };
            gradient.GradientStops.Add(new GradientStop(Color.FromArgb(topAlpha, color.R, color.G, color.B), 0d));
            gradient.GradientStops.Add(new GradientStop(Color.FromArgb(0, color.R, color.G, color.B), 1d));
            gradient.Freeze();

            _primaryPen = pen;
            _primaryFillBrush = gradient;
            _cachedPrimaryColor = color;
            _cachedPrimaryIsClassic = isClassic;
            _hasPrimaryResources = true;
        }

        private void EnsureSecondaryResources()
        {
            Color sec = ExtractColor(SecondaryBrush, DefaultSecondaryColor);
            byte alpha = IsClassic ? (byte)115 : (byte)145;
            Color target = Color.FromArgb(alpha, sec.R, sec.G, sec.B);

            if (_hasSecondaryResources && _cachedSecondaryColor == target)
            {
                return;
            }

            var brush = new SolidColorBrush(target);
            brush.Freeze();

            var pen = new Pen(brush, 1.25d)
            {
                LineJoin = PenLineJoin.Round,
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round
            };
            pen.Freeze();

            _secondaryPen = pen;
            _cachedSecondaryColor = target;
            _hasSecondaryResources = true;
        }

        private Brush GetInsetBrush()
        {
            if (InsetBackgroundBrush == null)
            {
                return null;
            }

            Color c = ExtractColor(InsetBackgroundBrush, Colors.Transparent);
            // Very subtle inset fill (~40% of track brush alpha, capped softly)
            byte alpha = (byte)Math.Min(18, Math.Max(8, c.A / 2));
            Color target = Color.FromArgb(alpha, c.R, c.G, c.B);

            if (_hasInsetBrush && _cachedInsetColor == target)
            {
                return _cachedInsetBrush;
            }

            var b = new SolidColorBrush(target);
            b.Freeze();
            _cachedInsetBrush = b;
            _cachedInsetColor = target;
            _hasInsetBrush = true;
            return b;
        }

        private FormattedText GetOrBuildLabelText(string text)
        {
            Color baseLabel = ExtractColor(LabelBrush, DefaultLabelColor);
            byte alpha = IsClassic ? (byte)140 : (byte)Math.Min((int)baseLabel.A, 175);
            Color targetColor = Color.FromArgb(alpha, baseLabel.R, baseLabel.G, baseLabel.B);

            if (!_hasLabelBrush || _cachedLabelColor != targetColor)
            {
                var b = new SolidColorBrush(targetColor);
                b.Freeze();
                _cachedLabelBrush = b;
                _cachedLabelColor = targetColor;
                _hasLabelBrush = true;
                _cachedFormattedLabel = null;
            }

            FontFamily font = LabelFontFamily ?? SystemFonts.MessageFontFamily;
            double ppd = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            if (ppd <= 0d) ppd = 1d;

            if (_cachedFormattedLabel != null &&
                string.Equals(_cachedLabelText, text, StringComparison.Ordinal) &&
                Equals(_cachedLabelFont, font) &&
                Math.Abs(_cachedPixelsPerDip - ppd) < 0.01d)
            {
                return _cachedFormattedLabel;
            }

            var typeface = new Typeface(font, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            var ft = new FormattedText(
                text,
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                typeface,
                10d,
                _cachedLabelBrush,
                ppd);

            _cachedFormattedLabel = ft;
            _cachedLabelText = text;
            _cachedLabelFont = font;
            _cachedPixelsPerDip = ppd;
            return ft;
        }

        private static Color ExtractColor(Brush brush, Color fallback)
        {
            if (brush is SolidColorBrush scb)
            {
                return scb.Color;
            }

            return fallback;
        }
    }
}
