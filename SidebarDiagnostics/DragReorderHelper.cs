using System;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace SidebarDiagnostics
{
    public static class DragReorderHelper
    {
        public const double DragThresholdPx = 4.0;
        public const double AutoScrollEdgePx = 28.0;
        public const double InsertionLineThickness = 2.0;

        /// <summary>
        /// Maps a drag from <paramref name="sourceIndex"/> dropped at visual slot <paramref name="insertSlot"/>
        /// (0..count, where 0 is before the first item and count is after the last item) into the
        /// destination index for ObservableCollection.Move(sourceIndex, targetIndex).
        /// </summary>
        public static int ComputeTargetIndex(int sourceIndex, int insertSlot, int count)
        {
            if (count <= 1 || sourceIndex < 0 || sourceIndex >= count)
            {
                return sourceIndex;
            }

            int clampedSlot = Math.Max(0, Math.Min(count, insertSlot));
            int targetIndex = clampedSlot > sourceIndex ? clampedSlot - 1 : clampedSlot;
            return Math.Max(0, Math.Min(count - 1, targetIndex));
        }

        /// <summary>
        /// Moves the item at <paramref name="sourceIndex"/> to the destination index corresponding to
        /// <paramref name="insertSlot"/>. Returns the final index (or -1 if invalid).
        /// </summary>
        public static int MoveToSlot<T>(ObservableCollection<T> collection, int sourceIndex, int insertSlot)
        {
            if (collection == null || sourceIndex < 0 || sourceIndex >= collection.Count)
            {
                return -1;
            }

            int targetIndex = ComputeTargetIndex(sourceIndex, insertSlot, collection.Count);
            if (targetIndex != sourceIndex)
            {
                collection.Move(sourceIndex, targetIndex);
            }

            return targetIndex;
        }

        /// <summary>
        /// Moves <paramref name="item"/> by <paramref name="delta"/> positions (e.g. -1 for Alt+Up, +1 for Alt+Down).
        /// Returns true if the collection order changed.
        /// </summary>
        public static bool MoveByDelta<T>(ObservableCollection<T> collection, T item, int delta)
        {
            if (collection == null || item == null || delta == 0)
            {
                return false;
            }

            int index = collection.IndexOf(item);
            int targetIndex = index + delta;
            if (index < 0 || targetIndex < 0 || targetIndex >= collection.Count)
            {
                return false;
            }

            collection.Move(index, targetIndex);
            return true;
        }
    }

    internal sealed class DragReorderAdorner : Adorner
    {
        private readonly ImageSource _ghostSnapshot;
        private readonly FrameworkElement _sourceElement;
        private readonly Size _sourceSize;
        private double _ghostTop;
        private double _insertionLineY;
        private bool _showInsertionLine;

        public DragReorderAdorner(UIElement adornedElement, FrameworkElement sourceElement, ImageSource ghostSnapshot, double ghostTop, double insertionLineY, bool showInsertionLine)
            : base(adornedElement)
        {
            _sourceElement = sourceElement;
            _ghostSnapshot = ghostSnapshot;
            _sourceSize = new Size(
                Math.Max(1, sourceElement.ActualWidth),
                Math.Max(1, sourceElement.ActualHeight));
            _ghostTop = ghostTop;
            _insertionLineY = insertionLineY;
            _showInsertionLine = showInsertionLine;
            IsHitTestVisible = false;
        }

        public static ImageSource CaptureSnapshot(FrameworkElement element)
        {
            if (element == null || element.ActualWidth <= 0 || element.ActualHeight <= 0)
            {
                return null;
            }

            try
            {
                DpiScale dpi = VisualTreeHelper.GetDpi(element);
                int pxW = Math.Max(1, (int)Math.Ceiling(element.ActualWidth * dpi.DpiScaleX));
                int pxH = Math.Max(1, (int)Math.Ceiling(element.ActualHeight * dpi.DpiScaleY));
                var dv = new DrawingVisual();
                using (DrawingContext dc = dv.RenderOpen())
                {
                    var vb = new VisualBrush(element)
                    {
                        Stretch = Stretch.None,
                        AlignmentX = AlignmentX.Left,
                        AlignmentY = AlignmentY.Top
                    };
                    dc.DrawRectangle(vb, null, new Rect(0, 0, element.ActualWidth, element.ActualHeight));
                }
                var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(pxW, pxH, 96.0 * dpi.DpiScaleX, 96.0 * dpi.DpiScaleY, PixelFormats.Pbgra32);
                rtb.Render(dv);
                rtb.Freeze();
                return rtb;
            }
            catch
            {
                return null;
            }
        }

        public void Update(double ghostTop, double insertionLineY, bool showInsertionLine)
        {
            _ghostTop = ghostTop;
            _insertionLineY = insertionLineY;
            _showInsertionLine = showInsertionLine;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);

            FrameworkElement host = AdornedElement as FrameworkElement;
            double hostWidth = host != null && host.ActualWidth > 0 ? host.ActualWidth : _sourceSize.Width;

            Brush accentBrush = host?.TryFindResource("Accent") as Brush ?? Brushes.DeepSkyBlue;
            Brush cardBgBrush = host?.TryFindResource("CardBg") as Brush ?? new SolidColorBrush(Color.FromRgb(0x2B, 0x2B, 0x2B));
            Brush borderBrush = host?.TryFindResource("AccentSoftBorder") as Brush ?? accentBrush;

            // Semi-transparent drag visual tracking the dragged row
            if (_sourceSize.Width > 0 && _sourceSize.Height > 0)
            {
                Rect ghostRect = new Rect(0, _ghostTop, Math.Min(hostWidth, _sourceSize.Width), _sourceSize.Height);

                dc.PushOpacity(0.80);
                Pen ghostPen = new Pen(borderBrush, 1.0);
                dc.DrawRoundedRectangle(cardBgBrush, ghostPen, ghostRect, 5, 5);

                if (_ghostSnapshot != null)
                {
                    dc.DrawImage(_ghostSnapshot, ghostRect);
                }
                else if (_sourceElement != null)
                {
                    VisualBrush vb = new VisualBrush(_sourceElement)
                    {
                        Stretch = Stretch.None,
                        AlignmentX = AlignmentX.Left,
                        AlignmentY = AlignmentY.Top
                    };
                    dc.DrawRoundedRectangle(vb, null, ghostRect, 5, 5);
                }

                dc.Pop();
            }

            // 2 px accent insertion line showing the drop target
            if (_showInsertionLine)
            {
                double lineH = DragReorderHelper.InsertionLineThickness;
                double padX = 6.0;
                double lineW = Math.Max(8.0, hostWidth - padX * 2.0);
                double y = Math.Round(_insertionLineY - lineH / 2.0);
                Rect lineRect = new Rect(padX, y, lineW, lineH);
                dc.DrawRoundedRectangle(accentBrush, null, lineRect, 1.0, 1.0);

                // Subtle 3 px accent end-cap dots for clear alignment
                double capR = 3.0;
                dc.DrawEllipse(accentBrush, null, new Point(padX, y + lineH / 2.0), capR, capR);
                dc.DrawEllipse(accentBrush, null, new Point(padX + lineW, y + lineH / 2.0), capR, capR);
            }
        }
    }

    public sealed class ListDragReorderController
    {
        private readonly ItemsControl _itemsControl;
        private readonly Func<int, int, bool> _onMoveIndex;
        private readonly Action<object> _onSelectAndFocus;
        private readonly Func<object, int, bool> _onKeyboardDelta;

        private FrameworkElement _pressedContainer;
        private object _pressedItem;
        private int _pressedIndex = -1;
        private Point _pressPoint;
        private double _grabOffsetY;
        private bool _isDragging;
        private int _currentInsertSlot = -1;

        private AdornerLayer _adornerLayer;
        private DragReorderAdorner _adorner;
        private Window _hostWindow;
        private DispatcherTimer _autoScrollTimer;
        private Point _lastPointerInHost;

        public bool IsDragging => _isDragging;
        public int CurrentInsertSlot => _currentInsertSlot;

        public ListDragReorderController(
            ItemsControl itemsControl,
            Func<int, int, bool> onMoveIndex,
            Action<object> onSelectAndFocus = null,
            Func<object, int, bool> onKeyboardDelta = null)
        {
            _itemsControl = itemsControl ?? throw new ArgumentNullException(nameof(itemsControl));
            _onMoveIndex = onMoveIndex ?? throw new ArgumentNullException(nameof(onMoveIndex));
            _onSelectAndFocus = onSelectAndFocus;
            _onKeyboardDelta = onKeyboardDelta;

            _itemsControl.PreviewMouseLeftButtonDown += OnPreviewMouseLeftButtonDown;
            _itemsControl.PreviewMouseMove += OnPreviewMouseMove;
            _itemsControl.PreviewMouseLeftButtonUp += OnPreviewMouseLeftButtonUp;
            _itemsControl.LostMouseCapture += OnLostMouseCapture;
            _itemsControl.PreviewKeyDown += OnPreviewKeyDown;
        }

        public void Detach()
        {
            CancelDrag();
            _itemsControl.PreviewMouseLeftButtonDown -= OnPreviewMouseLeftButtonDown;
            _itemsControl.PreviewMouseMove -= OnPreviewMouseMove;
            _itemsControl.PreviewMouseLeftButtonUp -= OnPreviewMouseLeftButtonUp;
            _itemsControl.LostMouseCapture -= OnLostMouseCapture;
            _itemsControl.PreviewKeyDown -= OnPreviewKeyDown;
        }

        private static DependencyObject GetParentObject(DependencyObject child)
        {
            if (child == null)
            {
                return null;
            }

            if (child is ContentElement ce)
            {
                DependencyObject parent = ContentOperations.GetParent(ce);
                return parent ?? LogicalTreeHelper.GetParent(ce);
            }

            return VisualTreeHelper.GetParent(child);
        }

        private static bool IsInsideDragGrip(DependencyObject source, DependencyObject stopAt)
        {
            DependencyObject cur = source;
            while (cur != null && !ReferenceEquals(cur, stopAt))
            {
                if (cur is FrameworkElement fe &&
                    (string.Equals(fe.Name, "DragGrip", StringComparison.Ordinal) ||
                     string.Equals(fe.Tag as string, "DragGrip", StringComparison.Ordinal)))
                {
                    return true;
                }

                cur = GetParentObject(cur);
            }

            return false;
        }

        private static bool IsInsideInteractiveChild(DependencyObject source, DependencyObject stopAt)
        {
            DependencyObject cur = source;
            while (cur != null && !ReferenceEquals(cur, stopAt))
            {
                if (cur is FrameworkElement fe &&
                    (string.Equals(fe.Name, "DragGrip", StringComparison.Ordinal) ||
                     string.Equals(fe.Tag as string, "DragGrip", StringComparison.Ordinal)))
                {
                    return false;
                }

                if (cur is CheckBox ||
                    cur is ToggleButton ||
                    cur is ButtonBase ||
                    cur is TextBoxBase ||
                    cur is Slider ||
                    cur is ComboBox ||
                    cur is ScrollBar ||
                    cur is Thumb)
                {
                    return true;
                }

                cur = GetParentObject(cur);
            }

            return false;
        }

        private FrameworkElement FindItemContainer(DependencyObject source, out int index)
        {
            index = -1;
            DependencyObject cur = source;
            while (cur != null && !ReferenceEquals(cur, _itemsControl))
            {
                if (cur is FrameworkElement fe)
                {
                    int idx = _itemsControl.ItemContainerGenerator.IndexFromContainer(fe);
                    if (idx >= 0)
                    {
                        index = idx;
                        return fe;
                    }
                }

                cur = GetParentObject(cur);
            }

            return null;
        }

        private ScrollViewer FindEnclosingScrollViewer()
        {
            // First check inside the ItemsControl (e.g., ListBox's internal ScrollViewer)
            ScrollViewer inner = FindVisualChild<ScrollViewer>(_itemsControl);
            if (inner != null && inner.ScrollableHeight > 0)
            {
                return inner;
            }

            // Fall back to an ancestor ScrollViewer (e.g., MonitorDetailScroll wrapping ItemsControl)
            DependencyObject cur = VisualTreeHelper.GetParent(_itemsControl);
            while (cur != null)
            {
                if (cur is ScrollViewer sv)
                {
                    return sv;
                }

                cur = VisualTreeHelper.GetParent(cur);
            }

            return inner;
        }

        private static T FindVisualChild<T>(DependencyObject root) where T : DependencyObject
        {
            if (root == null)
            {
                return null;
            }

            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(root, i);
                if (child is T match)
                {
                    return match;
                }

                T nested = FindVisualChild<T>(child);
                if (nested != null)
                {
                    return nested;
                }
            }

            return null;
        }

        private void OnPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (_isDragging || _itemsControl.Items.Count <= 1)
            {
                return;
            }

            DependencyObject source = e.OriginalSource as DependencyObject;
            FrameworkElement container = FindItemContainer(source, out int index);
            if (container == null || index < 0)
            {
                ClearPending();
                return;
            }

            bool onGrip = IsInsideDragGrip(source, container);
            if (!onGrip && IsInsideInteractiveChild(source, container))
            {
                ClearPending();
                return;
            }

            _pressedContainer = container;
            _pressedItem = _itemsControl.Items[index];
            _pressedIndex = index;
            _pressPoint = e.GetPosition(_itemsControl);
            _grabOffsetY = e.GetPosition(container).Y;
        }

        private void OnPreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (_pressedContainer == null)
            {
                return;
            }

            if (e.LeftButton != MouseButtonState.Pressed)
            {
                if (_isDragging)
                {
                    CancelDrag();
                }
                else
                {
                    ClearPending();
                }

                return;
            }

            Point pos = e.GetPosition(_itemsControl);
            _lastPointerInHost = pos;

            if (!_isDragging)
            {
                double dx = pos.X - _pressPoint.X;
                double dy = pos.Y - _pressPoint.Y;
                if (Math.Sqrt(dx * dx + dy * dy) < DragReorderHelper.DragThresholdPx)
                {
                    return;
                }

                BeginDrag(pos);
            }

            if (_isDragging)
            {
                UpdateDragVisuals(pos.Y);
            }
        }

        private void OnPreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (!_isDragging)
            {
                ClearPending();
                return;
            }

            int sourceIndex = _pressedIndex;
            int insertSlot = _currentInsertSlot;
            object movedItem = _pressedItem;

            EndDragVisualsOnly();

            if (sourceIndex >= 0 && insertSlot >= 0)
            {
                int targetIndex = DragReorderHelper.ComputeTargetIndex(sourceIndex, insertSlot, _itemsControl.Items.Count);
                if (targetIndex != sourceIndex)
                {
                    _onMoveIndex(sourceIndex, targetIndex);
                }

                if (movedItem != null)
                {
                    _onSelectAndFocus?.Invoke(movedItem);
                }
            }

            e.Handled = true;
        }

        private void OnLostMouseCapture(object sender, MouseEventArgs e)
        {
            if (_isDragging)
            {
                CancelDrag();
            }
            else
            {
                ClearPending();
            }
        }

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;

            if (_isDragging && key == Key.Escape)
            {
                CancelDrag();
                e.Handled = true;
                return;
            }

            if (!_isDragging && (Keyboard.Modifiers & ModifierKeys.Alt) == ModifierKeys.Alt && (key == Key.Up || key == Key.Down))
            {
                int delta = key == Key.Up ? -1 : 1;
                object targetItem = null;

                if (_itemsControl is ListBox lb)
                {
                    targetItem = lb.SelectedItem;
                }
                else
                {
                    DependencyObject focused = Keyboard.FocusedElement as DependencyObject ?? e.OriginalSource as DependencyObject;
                    FrameworkElement container = FindItemContainer(focused, out int idx);
                    if (container != null && idx >= 0 && idx < _itemsControl.Items.Count)
                    {
                        targetItem = _itemsControl.Items[idx];
                    }
                }

                if (targetItem != null && _onKeyboardDelta != null)
                {
                    bool moved = _onKeyboardDelta(targetItem, delta);
                    if (moved)
                    {
                        _onSelectAndFocus?.Invoke(targetItem);
                    }

                    // Always handle Alt+Up/Down on the list so Windows doesn't beep or open system menus
                    e.Handled = true;
                }
            }
        }

        private void OnHostWindowPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (_isDragging && e.Key == Key.Escape)
            {
                CancelDrag();
                e.Handled = true;
            }
        }

        private void BeginDrag(Point currentPos)
        {
            _isDragging = true;

            if (_itemsControl is ListBox lb && _pressedItem != null)
            {
                lb.SelectedItem = _pressedItem;
            }

            _itemsControl.CaptureMouse();

            _hostWindow = Window.GetWindow(_itemsControl);
            if (_hostWindow != null)
            {
                _hostWindow.PreviewKeyDown += OnHostWindowPreviewKeyDown;
            }

            // Snapshot at full 1.0 opacity before dimming the source row
            ImageSource snapshot = DragReorderAdorner.CaptureSnapshot(_pressedContainer);
            _pressedContainer.Opacity = 0.35;

            _adornerLayer = AdornerLayer.GetAdornerLayer(_itemsControl);
            ComputeSlotAndLine(currentPos.Y, out int slot, out double lineY);
            _currentInsertSlot = slot;

            if (_adornerLayer != null)
            {
                double ghostTop = ComputeGhostTop(currentPos.Y);
                _adorner = new DragReorderAdorner(_itemsControl, _pressedContainer, snapshot, ghostTop, lineY, true);
                _adornerLayer.Add(_adorner);
            }

            _autoScrollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
            _autoScrollTimer.Tick += OnAutoScrollTick;
            _autoScrollTimer.Start();
        }

        private void OnAutoScrollTick(object sender, EventArgs e)
        {
            if (!_isDragging)
            {
                return;
            }

            ScrollViewer sv = FindEnclosingScrollViewer();
            if (sv == null || sv.ScrollableHeight <= 0)
            {
                return;
            }

            Point posInSv = Mouse.GetPosition(sv);
            double edge = DragReorderHelper.AutoScrollEdgePx;
            double delta = 0;

            if (posInSv.Y < edge && sv.VerticalOffset > 0)
            {
                double factor = Math.Max(0.2, (edge - Math.Max(0, posInSv.Y)) / edge);
                delta = -10.0 * factor;
            }
            else if (posInSv.Y > sv.ViewportHeight - edge && sv.VerticalOffset < sv.ScrollableHeight)
            {
                double dist = Math.Max(0, posInSv.Y - (sv.ViewportHeight - edge));
                double factor = Math.Max(0.2, Math.Min(1.5, dist / edge));
                delta = 10.0 * factor;
            }

            if (Math.Abs(delta) > 0.01)
            {
                sv.ScrollToVerticalOffset(Math.Max(0, Math.Min(sv.ScrollableHeight, sv.VerticalOffset + delta)));
                Point updated = Mouse.GetPosition(_itemsControl);
                _lastPointerInHost = updated;
                UpdateDragVisuals(updated.Y);
            }
        }

        private double ComputeGhostTop(double pointerY)
        {
            double raw = pointerY - _grabOffsetY;
            double rowH = _pressedContainer != null ? _pressedContainer.ActualHeight : 34.0;
            double maxTop = Math.Max(0, _itemsControl.ActualHeight - rowH * 0.5);
            return Math.Max(-rowH * 0.5, Math.Min(maxTop, raw));
        }

        private void ComputeSlotAndLine(double pointerY, out int insertSlot, out double lineY)
        {
            int count = _itemsControl.Items.Count;
            insertSlot = count;
            lineY = _itemsControl.ActualHeight;

            if (count == 0)
            {
                insertSlot = 0;
                lineY = 0;
                return;
            }

            double lastBottom = 0;
            bool foundAny = false;

            for (int i = 0; i < count; i++)
            {
                if (!(_itemsControl.ItemContainerGenerator.ContainerFromIndex(i) is FrameworkElement container) ||
                    container.ActualHeight <= 0)
                {
                    continue;
                }

                Point topLeft;
                try
                {
                    topLeft = container.TransformToAncestor(_itemsControl).Transform(new Point(0, 0));
                }
                catch
                {
                    continue;
                }

                foundAny = true;
                double top = topLeft.Y;
                double bottom = top + container.ActualHeight;
                double mid = (top + bottom) * 0.5;
                lastBottom = bottom;

                if (pointerY < mid)
                {
                    insertSlot = i;
                    lineY = Math.Max(1.0, top);
                    return;
                }
            }

            if (foundAny)
            {
                insertSlot = count;
                lineY = Math.Min(Math.Max(1.0, _itemsControl.ActualHeight - 1.0), lastBottom);
            }
        }

        private void UpdateDragVisuals(double pointerY)
        {
            ComputeSlotAndLine(pointerY, out int slot, out double lineY);
            _currentInsertSlot = slot;
            _adorner?.Update(ComputeGhostTop(pointerY), lineY, true);
        }

        public void CancelDrag()
        {
            EndDragVisualsOnly();
        }

        private void EndDragVisualsOnly()
        {
            if (_autoScrollTimer != null)
            {
                _autoScrollTimer.Stop();
                _autoScrollTimer.Tick -= OnAutoScrollTick;
                _autoScrollTimer = null;
            }

            if (_hostWindow != null)
            {
                _hostWindow.PreviewKeyDown -= OnHostWindowPreviewKeyDown;
                _hostWindow = null;
            }

            if (_adorner != null && _adornerLayer != null)
            {
                _adornerLayer.Remove(_adorner);
            }

            _adorner = null;
            _adornerLayer = null;

            if (_pressedContainer != null)
            {
                _pressedContainer.Opacity = 1.0;
            }

            bool wasDragging = _isDragging;
            _isDragging = false;
            _currentInsertSlot = -1;
            ClearPending();

            if (wasDragging && _itemsControl.IsMouseCaptured)
            {
                _itemsControl.ReleaseMouseCapture();
            }
        }

        private void ClearPending()
        {
            _pressedContainer = null;
            _pressedItem = null;
            _pressedIndex = -1;
            _grabOffsetY = 0;
        }

        /// <summary>
        /// Programmatically shows the exact mid-drag adorner (2 px accent insertion line + semi-transparent drag visual)
        /// for deterministic UI screenshot verification without requiring synthetic Win32 mouse capture.
        /// </summary>
        public bool BeginVisualDragPreview(int sourceIndex, int insertSlot)
        {
            EndDragVisualsOnly();
            int count = _itemsControl.Items.Count;
            if (sourceIndex < 0 || sourceIndex >= count)
            {
                return false;
            }

            if (!(_itemsControl.ItemContainerGenerator.ContainerFromIndex(sourceIndex) is FrameworkElement container))
            {
                return false;
            }

            _pressedContainer = container;
            _pressedItem = _itemsControl.Items[sourceIndex];
            _pressedIndex = sourceIndex;
            _isDragging = true;
            _currentInsertSlot = Math.Max(0, Math.Min(count, insertSlot));

            double lineY = 1.0;
            if (_currentInsertSlot < count &&
                _itemsControl.ItemContainerGenerator.ContainerFromIndex(_currentInsertSlot) is FrameworkElement targetContainer)
            {
                lineY = Math.Max(1.0, targetContainer.TransformToAncestor(_itemsControl).Transform(new Point(0, 0)).Y);
            }
            else if (count > 0 &&
                     _itemsControl.ItemContainerGenerator.ContainerFromIndex(count - 1) is FrameworkElement lastContainer)
            {
                Point p = lastContainer.TransformToAncestor(_itemsControl).Transform(new Point(0, 0));
                lineY = p.Y + lastContainer.ActualHeight;
            }

            double ghostTop = Math.Max(0, lineY - container.ActualHeight * 0.55);
            ImageSource snapshot = DragReorderAdorner.CaptureSnapshot(container);
            container.Opacity = 0.35;

            _adornerLayer = AdornerLayer.GetAdornerLayer(_itemsControl);
            if (_adornerLayer == null)
            {
                EndDragVisualsOnly();
                return false;
            }

            _adorner = new DragReorderAdorner(_itemsControl, container, snapshot, ghostTop, lineY, true);
            _adornerLayer.Add(_adorner);
            return true;
        }

        public void EndVisualDragPreview()
        {
            EndDragVisualsOnly();
        }
    }
}
