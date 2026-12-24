using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using MADTOM.Plugins.NoxAI.ViewModels;

namespace MADTOM.Plugins.NoxAI.Controls;

/// <summary>
/// A vertical <see cref="VirtualizingPanel"/> tailored for heterogeneous chat timelines
/// (mixing compact ~28px trace rows with tall multi-turn API call cards).
/// Unlike Avalonia's built-in <see cref="VirtualizingStackPanel"/>, which re-estimates ALL
/// unrealized items from the average height of currently visible items (causing severe
/// scrollbar thumb jitter and scroll-up feedback loops), this panel:
/// <list type="bullet">
/// <item>Computes a content-aware initial height estimate per item.</item>
/// <item>Remembers each item's exact measured height after it is realized, even after recycling.</item>
/// <item>Maintains total extent as the exact sum of per-item heights.</item>
/// </list>
/// </summary>
public sealed class ChatVirtualizingPanel : VirtualizingPanel
{
    private const double MinItemHeight = 16.0;
    private const double DefaultFallbackWidth = 800.0;
    private const double MinOverscanPx = 420.0;
    private const int MaxRecycledPerKey = 32;

    private static readonly object DefaultRecycleKey = new();

    private readonly List<double> _itemHeights = new();
    private readonly List<bool> _itemMeasured = new();
    private readonly List<bool> _itemEstimatedLoaded = new();

    private readonly Dictionary<int, Control> _realized = new();
    private readonly Dictionary<object, Stack<Control>> _recyclePool = new();
    private readonly Dictionary<Control, object> _containerRecycleKeys = new(ReferenceEqualityComparer.Instance);

    private Rect _viewport;
    private bool _hasViewport;
    private double _lastEstimateWidth = DefaultFallbackWidth;
    private int _scrollIntoViewIndex = -1;

    public ChatVirtualizingPanel()
    {
        EffectiveViewportChanged += OnEffectiveViewportChanged;
    }

    internal IEnumerable<RawApiCallItemModel> RealizedCallsNewestFirst() =>
        _realized.Keys.OrderByDescending(index => index).Select(index => Items[index]).OfType<RawApiCallItemModel>();

    internal object? ItemAtOffset(double offset, out double top)
    {
        top = 0;
        for (int index = 0; index < _itemHeights.Count; index++)
        {
            if (top + _itemHeights[index] > offset) return Items[index];
            top += _itemHeights[index];
        }
        return null;
    }

    internal double? TopOfItem(object item)
    {
        double top = 0;
        for (int index = 0; index < _itemHeights.Count; index++)
        {
            if (ReferenceEquals(Items[index], item)) return top;
            top += _itemHeights[index];
        }
        return null;
    }

    private void OnEffectiveViewportChanged(object? sender, EffectiveViewportChangedEventArgs e)
    {
        var vp = e.EffectiveViewport;
        if (double.IsNaN(vp.Height) || double.IsInfinity(vp.Height) || vp.Height <= 0 || vp.Width <= 0)
            return;

        bool changed = !_hasViewport ||
                       Math.Abs(vp.Top - _viewport.Top) > 1.0 ||
                       Math.Abs(vp.Height - _viewport.Height) > 1.0 ||
                       Math.Abs(vp.Width - _viewport.Width) > 1.0;

        _viewport = vp;
        _hasViewport = true;

        if (changed)
        {
            InvalidateMeasure();
        }
    }

    protected override void OnItemsControlChanged(ItemsControl? oldValue)
    {
        base.OnItemsControlChanged(oldValue);
        ClearAllRealizedAndPool();
        SyncHeightArraysFromItems();
        InvalidateMeasure();
    }

    protected override void OnItemsChanged(IReadOnlyList<object?> items, NotifyCollectionChangedEventArgs e)
    {
        base.OnItemsChanged(items, e);
        double width = _lastEstimateWidth;

        switch (e.Action)
        {
            case NotifyCollectionChangedAction.Add when e.NewItems != null && e.NewStartingIndex >= 0 && e.NewStartingIndex <= _itemHeights.Count:
            {
                int insertAt = e.NewStartingIndex;
                int count = e.NewItems.Count;

                // Shift realized container indices >= insertAt upwards without destroying them.
                ShiftRealizedIndices(insertAt, count);

                var newHeights = new double[count];
                var newMeasured = new bool[count];
                var newLoaded = new bool[count];
                for (int i = 0; i < count; i++)
                {
                    var item = e.NewItems[i];
                    newHeights[i] = EstimateItemHeight(item, width);
                    newLoaded[i] = item is RawApiCallItemModel call && call.IsDetailsLoaded;
                }
                _itemHeights.InsertRange(insertAt, newHeights);
                _itemMeasured.InsertRange(insertAt, newMeasured);
                _itemEstimatedLoaded.InsertRange(insertAt, newLoaded);
                break;
            }

            case NotifyCollectionChangedAction.Remove when e.OldItems != null && e.OldStartingIndex >= 0 && e.OldStartingIndex + e.OldItems.Count <= _itemHeights.Count:
            {
                int removeAt = e.OldStartingIndex;
                int count = e.OldItems.Count;

                for (int i = removeAt; i < removeAt + count; i++)
                {
                    if (_realized.Remove(i, out var container))
                    {
                        RecycleContainer(container);
                    }
                }

                ShiftRealizedIndices(removeAt + count, -count);
                _itemHeights.RemoveRange(removeAt, count);
                _itemMeasured.RemoveRange(removeAt, count);
                _itemEstimatedLoaded.RemoveRange(removeAt, count);
                break;
            }

            case NotifyCollectionChangedAction.Replace when e.NewItems != null && e.NewStartingIndex >= 0 && e.NewStartingIndex + e.NewItems.Count <= _itemHeights.Count:
            {
                int start = e.NewStartingIndex;
                for (int i = 0; i < e.NewItems.Count; i++)
                {
                    int idx = start + i;
                    if (_realized.Remove(idx, out var container))
                    {
                        RecycleContainer(container);
                    }
                    var item = e.NewItems[i];
                    _itemHeights[idx] = EstimateItemHeight(item, width);
                    _itemMeasured[idx] = false;
                    _itemEstimatedLoaded[idx] = item is RawApiCallItemModel call && call.IsDetailsLoaded;
                }
                break;
            }

            default:
                // Reset or Move: recycle all realized containers and rebuild estimates cleanly.
                RecycleAllRealized();
                SyncHeightArraysFromItems();
                break;
        }

        _scrollIntoViewIndex = -1;
        InvalidateMeasure();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var items = Items;
        int count = items.Count;

        double measureWidth = !double.IsInfinity(availableSize.Width) && !double.IsNaN(availableSize.Width) && availableSize.Width > 0
            ? availableSize.Width
            : (_hasViewport && _viewport.Width > 0 ? _viewport.Width : DefaultFallbackWidth);

        if (_itemHeights.Count != count)
        {
            RecycleAllRealized();
            SyncHeightArraysFromItems(measureWidth);
        }

        if (count == 0)
        {
            RecycleAllRealized();
            return new Size(double.IsInfinity(availableSize.Width) ? 0 : availableSize.Width, 0);
        }

        // If viewport width changed noticeably, refresh estimates for unmeasured items only.
        bool widthChanged = Math.Abs(measureWidth - _lastEstimateWidth) > 24.0;
        if (widthChanged)
        {
            _lastEstimateWidth = measureWidth;
        }

        for (int i = 0; i < count; i++)
        {
            if (!_itemMeasured[i])
            {
                var item = items[i];
                bool isLoaded = item is RawApiCallItemModel call && call.IsDetailsLoaded;
                if (widthChanged || isLoaded != _itemEstimatedLoaded[i])
                {
                    _itemHeights[i] = EstimateItemHeight(item, measureWidth);
                    _itemEstimatedLoaded[i] = isLoaded;
                }
            }
        }

        // Determine realization range from effective viewport + overscan buffer.
        int firstIndex;
        int lastIndex;
        if (_hasViewport && _viewport.Height > 0)
        {
            double overscan = Math.Max(MinOverscanPx, _viewport.Height * 0.75);
            double minY = Math.Max(0, _viewport.Top - overscan);
            double maxY = _viewport.Bottom + overscan;
            FindIndexRange(minY, maxY, out firstIndex, out lastIndex);
        }
        else
        {
            // Before first EffectiveViewportChanged: realize a small initial slice at the end or start.
            int anchor = _scrollIntoViewIndex >= 0 && _scrollIntoViewIndex < count ? _scrollIntoViewIndex : count - 1;
            firstIndex = Math.Max(0, anchor - 12);
            lastIndex = Math.Min(count - 1, anchor + 4);
        }

        // Recycle containers outside [firstIndex, lastIndex] (keep focused or scroll-target container alive).
        List<int>? toRecycle = null;
        foreach (var kvp in _realized)
        {
            int idx = kvp.Key;
            if ((idx < firstIndex || idx > lastIndex) && idx != _scrollIntoViewIndex && !kvp.Value.IsKeyboardFocusWithin)
            {
                (toRecycle ??= new List<int>()).Add(idx);
            }
        }
        if (toRecycle != null)
        {
            foreach (int idx in toRecycle)
            {
                if (_realized.Remove(idx, out var container))
                {
                    RecycleContainer(container);
                }
            }
        }

        // Realize and measure items in [firstIndex, lastIndex] (plus scroll target if set).
        var itemConstraint = new Size(measureWidth, double.PositiveInfinity);
        for (int i = firstIndex; i <= lastIndex; i++)
        {
            RealizeAndMeasure(i, items[i], itemConstraint);
        }
        if (_scrollIntoViewIndex >= 0 && _scrollIntoViewIndex < count)
        {
            if (_scrollIntoViewIndex < firstIndex || _scrollIntoViewIndex > lastIndex)
            {
                RealizeAndMeasure(_scrollIntoViewIndex, items[_scrollIntoViewIndex], itemConstraint);
            }
            if (_hasViewport)
            {
                _scrollIntoViewIndex = -1;
            }
        }
        // Also re-measure any focused container kept outside the viewport window.
        foreach (var kvp in _realized)
        {
            int idx = kvp.Key;
            if ((idx < firstIndex || idx > lastIndex) && idx != _scrollIntoViewIndex)
            {
                kvp.Value.Measure(itemConstraint);
                _itemHeights[idx] = Math.Max(MinItemHeight, kvp.Value.DesiredSize.Height);
                _itemMeasured[idx] = true;
            }
        }

        double totalHeight = 0;
        for (int i = 0; i < count; i++)
        {
            totalHeight += _itemHeights[i];
        }

        return new Size(measureWidth, totalHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        int count = Math.Min(Items.Count, _itemHeights.Count);
        double y = 0;
        for (int i = 0; i < count; i++)
        {
            double h = _itemHeights[i];
            if (_realized.TryGetValue(i, out var container))
            {
                container.Arrange(new Rect(0, y, finalSize.Width, h));
            }
            y += h;
        }
        return new Size(finalSize.Width, Math.Max(y, finalSize.Height));
    }

    protected override Control? ScrollIntoView(int index)
    {
        var items = Items;
        if (index < 0 || index >= items.Count) return null;

        if (_itemHeights.Count != items.Count)
        {
            SyncHeightArraysFromItems();
        }

        _scrollIntoViewIndex = index;
        double measureWidth = Bounds.Width > 0 ? Bounds.Width : (_hasViewport && _viewport.Width > 0 ? _viewport.Width : _lastEstimateWidth);
        var container = RealizeAndMeasure(index, items[index], new Size(measureWidth, double.PositiveInfinity));
        InvalidateMeasure();

        if (container != null)
        {
            double y = 0;
            for (int i = 0; i < index; i++) y += _itemHeights[i];
            container.Arrange(new Rect(0, y, measureWidth, _itemHeights[index]));
            container.BringIntoView();
        }

        return container;
    }

    protected override Control? ContainerFromIndex(int index) =>
        _realized.TryGetValue(index, out var container) ? container : null;

    protected override int IndexFromContainer(Control container)
    {
        foreach (var kvp in _realized)
        {
            if (ReferenceEquals(kvp.Value, container)) return kvp.Key;
        }
        return -1;
    }

    protected override IEnumerable<Control> GetRealizedContainers() => _realized.Values;

    protected override IInputElement? GetControl(NavigationDirection direction, IInputElement? from, bool wrap)
    {
        int count = Items.Count;
        if (count == 0) return null;

        int fromIndex = from is Control c ? IndexFromContainer(c) : -1;
        int targetIndex = direction switch
        {
            NavigationDirection.First => 0,
            NavigationDirection.Last => count - 1,
            NavigationDirection.Up or NavigationDirection.Previous => fromIndex > 0 ? fromIndex - 1 : (wrap ? count - 1 : 0),
            NavigationDirection.Down or NavigationDirection.Next => fromIndex >= 0 && fromIndex < count - 1 ? fromIndex + 1 : (wrap ? 0 : count - 1),
            _ => -1
        };

        if (targetIndex < 0 || targetIndex >= count) return null;
        return ScrollIntoView(targetIndex);
    }

    private Control? RealizeAndMeasure(int index, object? item, Size constraint)
    {
        if (!_realized.TryGetValue(index, out var container))
        {
            var generator = ItemContainerGenerator;
            if (generator == null) return null;

            if (generator.NeedsContainer(item, index, out var recycleKey))
            {
                object poolKey = recycleKey ?? DefaultRecycleKey;
                if (_recyclePool.TryGetValue(poolKey, out var stack) && stack.Count > 0)
                {
                    container = stack.Pop();
                    container.IsVisible = true;
                }
                else
                {
                    container = generator.CreateContainer(item, index, recycleKey);
                    AddInternalChild(container);
                }

                _containerRecycleKeys[container] = poolKey;
                generator.PrepareItemContainer(container, item, index);
                generator.ItemContainerPrepared(container, item, index);
            }
            else if (item is Control itemControl)
            {
                container = itemControl;
                if (container.Parent == null)
                {
                    AddInternalChild(container);
                }
                container.IsVisible = true;
            }
            else
            {
                return null;
            }

            _realized[index] = container;
        }

        container.Measure(constraint);
        double measured = Math.Max(MinItemHeight, container.DesiredSize.Height);
        _itemHeights[index] = measured;
        _itemMeasured[index] = true;
        return container;
    }

    private void RecycleContainer(Control container)
    {
        var generator = ItemContainerGenerator;
        if (_containerRecycleKeys.TryGetValue(container, out var poolKey))
        {
            generator?.ClearItemContainer(container);
            container.IsVisible = false;
            if (!_recyclePool.TryGetValue(poolKey, out var stack))
            {
                _recyclePool[poolKey] = stack = new Stack<Control>();
            }
            if (stack.Count < MaxRecycledPerKey)
            {
                stack.Push(container);
            }
            else
            {
                _containerRecycleKeys.Remove(container);
                RemoveInternalChild(container);
            }
        }
        else
        {
            RemoveInternalChild(container);
        }
    }

    private void RecycleAllRealized()
    {
        if (_realized.Count == 0) return;
        foreach (var container in _realized.Values)
        {
            RecycleContainer(container);
        }
        _realized.Clear();
    }

    private void ClearAllRealizedAndPool()
    {
        RecycleAllRealized();
        foreach (var stack in _recyclePool.Values)
        {
            while (stack.Count > 0)
            {
                var c = stack.Pop();
                _containerRecycleKeys.Remove(c);
                RemoveInternalChild(c);
            }
        }
        _recyclePool.Clear();
        _containerRecycleKeys.Clear();
    }

    private void ShiftRealizedIndices(int startIndex, int delta)
    {
        if (_realized.Count == 0 || delta == 0) return;

        var shifted = new List<(int OldIndex, int NewIndex, Control Container)>();
        foreach (var kvp in _realized)
        {
            if (kvp.Key >= startIndex)
            {
                shifted.Add((kvp.Key, kvp.Key + delta, kvp.Value));
            }
        }
        if (shifted.Count == 0) return;

        foreach (var entry in shifted)
        {
            _realized.Remove(entry.OldIndex);
        }

        var generator = ItemContainerGenerator;
        foreach (var entry in shifted)
        {
            _realized[entry.NewIndex] = entry.Container;
            generator?.ItemContainerIndexChanged(entry.Container, entry.OldIndex, entry.NewIndex);
        }
    }

    private void SyncHeightArraysFromItems(double? widthOverride = null)
    {
        double width = widthOverride ?? _lastEstimateWidth;
        var items = Items;
        _itemHeights.Clear();
        _itemMeasured.Clear();
        _itemEstimatedLoaded.Clear();
        _itemHeights.Capacity = Math.Max(_itemHeights.Capacity, items.Count);
        _itemMeasured.Capacity = Math.Max(_itemMeasured.Capacity, items.Count);
        _itemEstimatedLoaded.Capacity = Math.Max(_itemEstimatedLoaded.Capacity, items.Count);

        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            _itemHeights.Add(EstimateItemHeight(item, width));
            _itemMeasured.Add(false);
            _itemEstimatedLoaded.Add(item is RawApiCallItemModel call && call.IsDetailsLoaded);
        }
    }

    private void FindIndexRange(double minY, double maxY, out int firstIndex, out int lastIndex)
    {
        int count = _itemHeights.Count;
        firstIndex = 0;
        lastIndex = count - 1;

        double y = 0;
        bool foundFirst = false;
        for (int i = 0; i < count; i++)
        {
            double nextY = y + _itemHeights[i];
            if (!foundFirst && nextY >= minY)
            {
                firstIndex = i;
                foundFirst = true;
            }
            if (y > maxY)
            {
                lastIndex = Math.Max(firstIndex, i - 1);
                return;
            }
            y = nextY;
        }

        if (!foundFirst)
        {
            firstIndex = Math.Max(0, count - 1);
            lastIndex = firstIndex;
        }
    }

    /// <summary>
    /// Content-aware height estimate so total scroll extent reflects the actual mix of
    /// compact trace rows and tall API call cards before every item has been realized.
    /// </summary>
    public static double EstimateItemHeight(object? item, double availableWidth)
    {
        double width = availableWidth > 120 ? availableWidth : DefaultFallbackWidth;

        if (item is ChatDatabaseRow message)
            return 38.0 + EstimateWrappedLines(message.Body, Math.Max(180, width - 48), 7.0) * 17;
        if (item is ChatDatabaseBoundary) return 35.0;

        if (item is ChatTraceRowModel trace)
        {
            double contentWidth = Math.Max(180.0, width - 220.0);
            int lines = EstimateWrappedLines(trace.Content, contentWidth, charWidthPx: 6.2);
            return Math.Max(26.0, 14.0 + lines * 15.0);
        }

        if (item is RawApiCallItemModel call)
        {
            double height = 56.0; // Outer border padding/margin + header row
            if (!string.IsNullOrEmpty(call.ErrorMessage))
            {
                height += 10.0 + EstimateWrappedLines(call.ErrorMessage, Math.Max(200.0, width - 36.0), 6.2) * 15.0;
            }

            if (!call.IsDetailsLoaded)
            {
                height += 24.0; // "Loading payload…"
                return height;
            }

            height += 32.0; // Request/Response JSON toggle bar
            double innerWidth = Math.Max(220.0, width - 64.0);

            if (call.HasParsedTurns)
            {
                foreach (var turn in call.ParsedTurns)
                {
                    height += 54.0; // Turn card padding/margin + header ribbon

                    if (turn.HasSystemSections)
                    {
                        foreach (var sec in turn.SystemSections)
                        {
                            height += 44.0 + EstimateWrappedLines(sec.Content, innerWidth - 20.0, 6.4) * 18.0;
                        }
                    }

                    if (turn.HasChatEntries)
                    {
                        foreach (var entry in turn.ChatEntries)
                        {
                            height += 28.0 + (entry.HasHeader ? 18.0 : 0.0) + (entry.HasReactions ? 24.0 : 0.0);
                            if (entry.HasBody)
                                height += EstimateWrappedLines(entry.Body, innerWidth - 20.0, 7.0) * 20.0;
                            if (entry.HasError)
                                height += 26.0 + EstimateWrappedLines(entry.ErrorText, innerWidth - 20.0, 6.2) * 15.0;
                        }
                    }
                    else if (turn.ShowFallbackText)
                    {
                        height += EstimateWrappedLines(turn.Text, innerWidth, 7.0) * 20.0;
                    }

                    if (turn.HasThought)
                    {
                        height += 42.0 + EstimateWrappedLines(turn.ThoughtText, innerWidth - 20.0, 6.4) * 18.0;
                    }

                    if (turn.HasToolCalls)
                    {
                        foreach (var tc in turn.ToolCalls)
                        {
                            height += 38.0 + EstimateWrappedLines(tc.Arguments, innerWidth - 20.0, 6.2) * 15.0;
                        }
                    }

                    if (turn.HasMediaAttachments)
                    {
                        height += 196.0;
                    }
                }
            }

            if (call.ShowRequestJson) height += 426.0;
            if (call.ShowResponseJson) height += 426.0;

            return Math.Max(80.0, height);
        }

        return 40.0;
    }

    private static int EstimateWrappedLines(string? text, double widthPx, double charWidthPx)
    {
        if (string.IsNullOrEmpty(text)) return 1;
        int charsPerLine = Math.Max(16, (int)(widthPx / charWidthPx));
        int lines = 0;
        int runLen = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                lines += Math.Max(1, (runLen + charsPerLine - 1) / charsPerLine);
                runLen = 0;
            }
            else if (text[i] != '\r')
            {
                runLen++;
            }
        }
        lines += Math.Max(1, (runLen + charsPerLine - 1) / charsPerLine);
        return Math.Max(1, lines);
    }
}
