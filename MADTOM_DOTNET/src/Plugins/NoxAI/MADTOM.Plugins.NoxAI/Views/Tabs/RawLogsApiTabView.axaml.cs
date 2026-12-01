using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using MADTOM.PluginContracts.Controls;
using MADTOM.Plugins.NoxAI.Controls;
using Avalonia.VisualTree;
using MADTOM.Plugins.NoxAI.ViewModels;

namespace MADTOM.Plugins.NoxAI.Views.Tabs;

public partial class RawLogsApiTabView : UserControl
{
    private RawLogsApiTabViewModel? _currentVm;
    private ChatVirtualizingPanel? _chatPanel;
    private Avalonia.Media.Imaging.Bitmap? _popupBitmap;

    public RawLogsApiTabView()
    {
        InitializeComponent();
        LogViewer.NeedChunk += (_, chunkId) =>
        {
            if (DataContext is RawLogsApiTabViewModel vm)
            {
                vm.RequestChunk(chunkId);
            }
        };

        ImagePreviewModal.CloseCommand = new RelayCommand(CloseImagePreview);
        ChatHistoryListBox.LayoutUpdated += OnChatLayoutUpdated;
        ChatHistoryListBox.TemplateApplied += OnChatHistoryListBoxTemplateApplied;
        ChatHistoryListBox.AddHandler(PointerWheelChangedEvent, OnChatPointerWheelChanged,
            Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        DataContextChanged += OnDataContextChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnChatHistoryListBoxTemplateApplied(object? sender, Avalonia.Controls.Primitives.TemplateAppliedEventArgs e)
    {
        AttachChatScrollViewer(e.NameScope.Find<ScrollViewer>("PART_ScrollViewer"));
    }

    private void AttachChatScrollViewer(ScrollViewer? scrollViewer)
    {
        scrollViewer ??= ChatHistoryListBox.FindDescendantOfType<ScrollViewer>();
        if (ReferenceEquals(_chatHistoryScrollViewer, scrollViewer)) return;
        DetachChatScrollViewer();
        _chatHistoryScrollViewer = scrollViewer;
        if (_chatHistoryScrollViewer != null)
        {
            _chatHistoryScrollViewer.ScrollChanged += OnChatScrollChanged;
            if (_chatStickToBottom)
            {
                ScrollChatToEnd();
            }
        }
    }

    private void DetachChatScrollViewer()
    {
        if (_chatHistoryScrollViewer != null)
        {
            _chatHistoryScrollViewer.ScrollChanged -= OnChatScrollChanged;
            _chatHistoryScrollViewer = null;
        }
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_currentVm != null)
        {
            _currentVm.ScrollToTopRequested -= OnScrollToTopRequested;
            _currentVm.LogNavigationRequested -= OnLogNavigationRequested;
            _currentVm.ChatHistoryReset -= OnChatHistoryReset;
            _currentVm.ChatOlderPrepending -= OnChatOlderPrepending;
            _currentVm.ChatDetailsChanging -= CaptureChatAnchor;
        }

        if (DataContext is RawLogsApiTabViewModel vm)
        {
            _currentVm = vm;
            _currentVm.ScrollToTopRequested += OnScrollToTopRequested;
            _currentVm.LogNavigationRequested += OnLogNavigationRequested;
            _currentVm.ChatHistoryReset += OnChatHistoryReset;
            _currentVm.ChatOlderPrepending += OnChatOlderPrepending;
            _currentVm.ChatDetailsChanging += CaptureChatAnchor;
        }
        else
        {
            _currentVm = null;
        }
    }

    // ------------------------------------------------------------------ Chats: bottom-anchored history

    private ScrollViewer? _chatHistoryScrollViewer;
    private bool _chatStickToBottom = true;
    private bool _chatScrollToEndQueued;
    private bool _isAdjustingChatScroll;
    private object? _chatAnchorItem;
    private double _chatAnchorInset;

    private void OnChatHistoryReset()
    {
        _chatStickToBottom = true;
        _chatAnchorItem = null;
        ChatJumpToNewest.IsVisible = false;
        ScrollChatToEnd();
    }

    private void OnChatOlderPrepending() => CaptureChatAnchor();

    private void CaptureChatAnchor()
    {
        if (_chatStickToBottom || _chatAnchorItem != null ||
            _chatHistoryScrollViewer is not { } sv || _chatPanel == null) return;
        _chatAnchorItem = _chatPanel.ItemAtOffset(sv.Offset.Y, out double top);
        _chatAnchorInset = sv.Offset.Y - top;
    }

    private void OnChatLayoutUpdated(object? sender, EventArgs e)
    {
        _chatPanel = ChatHistoryListBox.ItemsPanelRoot as ChatVirtualizingPanel;
        if (_chatAnchorItem is { } anchor && _chatHistoryScrollViewer is { } sv)
        {
            _chatAnchorItem = null;
            if (!_chatStickToBottom && _chatPanel?.TopOfItem(anchor) is double top)
            {
                _isAdjustingChatScroll = true;
                try { sv.Offset = new Vector(sv.Offset.X, top + _chatAnchorInset); }
                finally { _isAdjustingChatScroll = false; }
            }
        }
        if (_chatPanel != null && ChatHistoryListBox.IsEffectivelyVisible && !_chatScrollToEndQueued)
            _currentVm?.LoadRealizedChatCalls(_chatPanel.RealizedCallsNewestFirst());
    }

    private void OnChatJumpToNewest(object? sender, RoutedEventArgs e) => OnChatHistoryReset();

    private void OnChatPointerWheelChanged(object? sender, Avalonia.Input.PointerWheelEventArgs e)
    {
        if (e.Delta.Y <= 0.01) return;
        _chatStickToBottom = false;
        _chatAnchorItem = null;
        // At the top, the wheel can have no offset delta, including when a page fits the viewport.
        if (_chatHistoryScrollViewer is { Offset.Y: <= 1 } && _currentVm is { ChatHasOlder: true } vm)
            Dispatcher.UIThread.Post(() => vm.LoadOlderChatHistory(), DispatcherPriority.Background);
    }

    private void ScrollChatToEnd()
    {
        if (_chatScrollToEndQueued) return;
        _chatScrollToEndQueued = true;
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            _chatScrollToEndQueued = false;
            if (!_chatStickToBottom) return;

            _isAdjustingChatScroll = true;
            try
            {
                if (_currentVm is { ChatHistory.Count: > 0 } vm)
                {
                    ChatHistoryListBox.ScrollIntoView(vm.ChatHistory[^1]);
                }

                if (_chatHistoryScrollViewer is { } sv)
                {
                    double maxOffset = Math.Max(0, sv.Extent.Height - sv.Viewport.Height);
                    sv.Offset = new Vector(sv.Offset.X, maxOffset);
                }
            }
            finally
            {
                _isAdjustingChatScroll = false;
            }
        }, Avalonia.Threading.DispatcherPriority.Render);
    }

    private void OnChatScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (_isAdjustingChatScroll || _chatHistoryScrollViewer is not { } sv) return;

        double maxOffset = Math.Max(0, sv.Extent.Height - sv.Viewport.Height);
        bool atBottom = maxOffset <= 1 || sv.Offset.Y >= maxOffset - 40;
        bool extentChanged = Math.Abs(e.ExtentDelta.Y) > 0.5;
        bool scrolledUp = e.OffsetDelta.Y < -0.5;
        bool scrolledDown = e.OffsetDelta.Y > 0.5;

        bool layoutChanged = extentChanged || Math.Abs(e.ViewportDelta.Y) > 0.5;
        if (layoutChanged)
        {
            if (_chatStickToBottom && !atBottom) ScrollChatToEnd();
        }
        else if (_chatAnchorItem == null)
        {
            if (scrolledUp && !atBottom) _chatStickToBottom = false;
            else if (atBottom && scrolledDown) _chatStickToBottom = true;
        }

        ChatJumpToNewest.IsVisible = !_chatStickToBottom && !atBottom;

        // Near the top (on upward user scroll): extend the window upwards (one step at a time).
        if (!layoutChanged && scrolledUp && !_chatStickToBottom && _chatAnchorItem == null &&
            sv.Offset.Y < Math.Max(120, sv.Viewport.Height * 0.5) &&
            DataContext is RawLogsApiTabViewModel vm && vm.ChatHasOlder)
        {
            vm.LoadOlderChatHistory(); // anchors via ChatOlderPrepending
        }
    }

    private void OnPreviewImage(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: RawApiCallImageItem image })
            OpenImagePreview(image);
    }

    internal void OpenImagePreview(RawApiCallImageItem image)
    {
        if (image.EncodedBytes is not { Length: > 0 } bytes) return;
        CloseImagePreview();
        try
        {
            using var stream = new System.IO.MemoryStream(bytes);
            _popupBitmap = new Avalonia.Media.Imaging.Bitmap(stream);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return; }
        ImagePreviewModal.Subtitle = image.Label;
        ImagePreviewViewer.Source = _popupBitmap;
        ImagePreviewModal.IsOpen = true;
        ImagePreviewModal.Focus();
    }

    private void CloseImagePreview()
    {
        ImagePreviewModal.IsOpen = false;
        ImagePreviewViewer.Source = null;
        _popupBitmap?.Dispose();
        _popupBitmap = null;
    }

    private void OnLogNavigationRequested(ulong seq) => Avalonia.Threading.Dispatcher.UIThread.Post(() => LogViewer.ScrollToSequence(seq));

    private async void OnLogSearchKeyDown(object? sender, Avalonia.Input.KeyEventArgs e)
    {
        if (DataContext is not RawLogsApiTabViewModel vm) return;
        if (e.Key == Avalonia.Input.Key.Enter) { e.Handled = true; await vm.SearchLogsAsync(); }
        else if (e.Key == Avalonia.Input.Key.Escape) { e.Handled = true; vm.ClearLogSearch(); }
    }

    private async void OnApiSearchKeyDown(object? sender, Avalonia.Input.KeyEventArgs e)
    {
        if (DataContext is not RawLogsApiTabViewModel vm) return;
        if (e.Key == Avalonia.Input.Key.Enter) { e.Handled = true; await vm.SearchApiContentAsync(); }
        else if (e.Key == Avalonia.Input.Key.Escape) { e.Handled = true; vm.ApiFilter = string.Empty; }
    }

    private async void OnChatContentSearchKeyDown(object? sender, Avalonia.Input.KeyEventArgs e)
    {
        if (DataContext is not RawLogsApiTabViewModel vm) return;
        if (e.Key == Avalonia.Input.Key.Enter) { e.Handled = true; await vm.SearchChatHistoryAsync(); }
        else if (e.Key == Avalonia.Input.Key.Escape) { e.Handled = true; vm.ClearChatHistorySearch(); }
    }

    private ScrollViewer? _attachedScrollViewer;

    private void OnLoaded(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_currentVm != null) _currentVm.IsTabActive = true;
        DetachScrollViewer();
        _attachedScrollViewer = ApiCallsListBox.FindDescendantOfType<ScrollViewer>();
        if (_attachedScrollViewer != null)
        {
            _attachedScrollViewer.ScrollChanged += OnScrollChanged;
        }
        AttachChatScrollViewer(null);
    }

    private void OnUnloaded(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_currentVm != null) _currentVm.IsTabActive = false;
        DetachScrollViewer();
        DetachChatScrollViewer();
        CloseImagePreview();
    }

    private void DetachScrollViewer()
    {
        if (_attachedScrollViewer != null)
        {
            _attachedScrollViewer.ScrollChanged -= OnScrollChanged;
            _attachedScrollViewer = null;
        }
    }

    private void OnScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (_attachedScrollViewer != null && DataContext is RawLogsApiTabViewModel vm)
        {
            bool isDown = _attachedScrollViewer.Offset.Y > 30;
            vm.IsScrolledDown = isDown;
            vm.ShowGoToNewestButton = isDown;
        }
    }

    private void OnScrollToTopRequested()
    {
        var scrollViewer = ApiCallsListBox.FindDescendantOfType<ScrollViewer>();
        if (scrollViewer != null)
        {
            scrollViewer.Offset = new Vector(0, 0);
        }
        else if (ApiCallsListBox.ItemCount > 0)
        {
            ApiCallsListBox.ScrollIntoView(0);
        }
    }

    private async void OnCopyTagClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (sender is not Control control) return;
        string? text = control.Tag?.ToString();
        if (string.IsNullOrEmpty(text)) return;

        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard == null) return;

        try
        {
            await clipboard.SetTextAsync(text);
            if (sender is Button btn && btn.Content is string original && original != "✓")
            {
                btn.Content = "✓";
                await System.Threading.Tasks.Task.Delay(1200);
                if (ReferenceEquals(btn.Content, "✓") || btn.Content as string == "✓")
                {
                    btn.Content = original;
                }
            }
        }
        catch
        {
            // Ignore transient clipboard failures on headless / restricted sessions
        }
    }
}
