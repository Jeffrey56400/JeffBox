using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using TodoApp.Services;
using TextBox = System.Windows.Controls.TextBox;
using Button = System.Windows.Controls.Button;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Point = System.Windows.Point;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using Application = System.Windows.Application;
using Orientation = System.Windows.Controls.Orientation;

namespace TodoApp.Views;

/// <summary>
/// 应用内 Win11 Fluent 主题化对话框：轻遮罩 + 12px 圆角 1px 微描边卡片 + CubicEase 缩放淡入，
/// 取代系统 MessageBox 和带系统标题栏的 InputDialog。
/// 挂在主窗口根网格上，Task 返回结果；Esc / 点遮罩 = 取消；并发请求排队依次展示。
/// </summary>
public static class ThemeDialog
{
    readonly record struct DialogRequest(Action Show, Action Cancel);

    static readonly Queue<DialogRequest> Pending = new();
    static bool _showing;
    static Action? _activeCancel;
    static Window? _hookedWin;
    static IInputElement? _restoreFocus;

    /// <summary>当前是否有对话框正在显示并等待用户操作（淡出动画期间不阻塞后续弹窗）</summary>
    public static bool IsOpen => _showing;

    /// <summary>挂载弹窗前若主窗口隐藏或最小化，先由宿主回调恢复可见</summary>
    public static Action? EnsureOwnerVisible { get; set; }

    /// <summary>供宿主 Window_PreviewKeyDown 最前拦截 Esc：只关闭当前最顶层弹窗</summary>
    public static bool TryHandleEscape()
    {
        if (_activeCancel is not { } cancel) return false;
        cancel();
        return true;
    }

    /// <summary>单键提示弹窗（全局错误/警告提示，取代易被系统屏蔽的托盘气泡）</summary>
    public static Task AlertAsync(string title, string message) =>
        AlertAsync(title, message, null, danger: false);

    public static Task AlertAsync(string title, string message, string? okText, bool danger = false)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Enqueue(
            () =>
            {
                var card = new StackPanel();
                if (!string.IsNullOrWhiteSpace(title))
                {
                    var titleTb = new TextBlock
                    {
                        Text = title,
                        FontSize = 14.5,
                        FontWeight = FontWeights.SemiBold,
                        TextWrapping = TextWrapping.Wrap,
                    };
                    titleTb.SetResourceReference(TextBlock.ForegroundProperty, "TextMain");
                    card.Children.Add(titleTb);
                }
                var msgTb = MessageBlock(message);
                if (!string.IsNullOrWhiteSpace(title))
                    msgTb.Margin = new Thickness(0, 8, 0, 0);
                var msgHost = new ScrollViewer
                {
                    MaxHeight = 320,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                    Focusable = false,
                    Content = msgTb,
                };
                card.Children.Add(msgHost);

                var ok = PrimaryButton(okText ?? Loc.Get("Ok"), danger);
                var row = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Margin = new Thickness(0, 18, 0, 0),
                };
                row.Children.Add(ok);
                card.Children.Add(row);

                var buttons = new List<Button> { ok };
                var actions = new List<Action> { () => tcs.TrySetResult() };
                Mount(card, buttons, actions, ok);
            },
            () => tcs.TrySetResult());
        return tcs.Task;
    }

    /// <summary>两态确认。返回 true = 点了确定</summary>
    /// <param name="danger">确定按钮用危险红（删除类操作）</param>
    public static Task<bool> ConfirmAsync(string message, string? okText = null, bool danger = false)
    {
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Enqueue(
            () =>
            {
                var card = new StackPanel();
                card.Children.Add(MessageBlock(message));
                var ok = PrimaryButton(okText ?? Loc.Get("Ok"), danger);
                var cancel = SecondaryButton(Loc.Get("Cancel"));
                card.Children.Add(ButtonRow(cancel, ok));

                var buttons = new List<Button> { ok, cancel };
                var actions = new List<Action>
                {
                    () => tcs.TrySetResult(true),
                    () => tcs.TrySetResult(false),
                };
                Mount(card, buttons, actions, ok);
            },
            () => tcs.TrySetResult(false));
        return tcs.Task;
    }

    /// <summary>保存三态确认：true=保存 false=不保存 null=取消</summary>
    public static Task<bool?> ConfirmSaveAsync(string message)
    {
        var tcs = new TaskCompletionSource<bool?>(TaskCreationOptions.RunContinuationsAsynchronously);
        Enqueue(
            () =>
            {
                var card = new StackPanel();
                card.Children.Add(MessageBlock(message));
                var save = PrimaryButton(Loc.Get("Save"), danger: false);
                var discard = SecondaryButton(Loc.Get("DontSave"));
                var cancel = SecondaryButton(Loc.Get("Cancel"));
                var row = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Margin = new Thickness(0, 18, 0, 0),
                };
                row.Children.Add(cancel);
                row.Children.Add(new Border { Width = 8 });
                row.Children.Add(discard);
                row.Children.Add(new Border { Width = 8 });
                row.Children.Add(save);
                card.Children.Add(row);

                var buttons = new List<Button> { save, discard, cancel };
                var actions = new List<Action>
                {
                    () => tcs.TrySetResult(true),
                    () => tcs.TrySetResult(false),
                    () => tcs.TrySetResult(null),
                };
                Mount(card, buttons, actions, save);
            },
            () => tcs.TrySetResult(null));
        return tcs.Task;
    }

    /// <summary>文本输入。返回 null = 取消；输入去空白后为空时确定按钮禁用</summary>
    public static Task<string?> PromptAsync(string title, string prompt, string initial = "")
    {
        var tcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        Enqueue(
            () =>
            {
                var card = new StackPanel();
                var titleTb = new TextBlock
                {
                    Text = title,
                    FontSize = 14.5,
                    FontWeight = FontWeights.SemiBold,
                };
                titleTb.SetResourceReference(TextBlock.ForegroundProperty, "TextMain");
                card.Children.Add(titleTb);

                var promptTb = new TextBlock
                {
                    Text = prompt,
                    FontSize = 12,
                    Margin = new Thickness(1, 6, 0, 10),
                    TextWrapping = TextWrapping.Wrap,
                };
                promptTb.SetResourceReference(TextBlock.ForegroundProperty, "TextSub");
                card.Children.Add(promptTb);

                var box = new TextBox
                {
                    Text = initial,
                    FontSize = 13,
                    Padding = new Thickness(10, 7, 10, 8),
                    BorderThickness = new Thickness(0),
                    Background = Brushes.Transparent,
                    VerticalContentAlignment = VerticalAlignment.Center,
                };
                box.SetResourceReference(TextBox.ForegroundProperty, "TextMain");
                box.SetResourceReference(TextBox.CaretBrushProperty, "Accent");
                string a11yName = !string.IsNullOrWhiteSpace(prompt)
                    ? prompt
                    : !string.IsNullOrWhiteSpace(title)
                        ? title
                        : Loc.Get("Controls.DialogInputName");
                AutomationProperties.SetName(box, a11yName);

                var focusStrip = new Border
                {
                    Height = 1.5,
                    CornerRadius = new CornerRadius(1),
                    Margin = new Thickness(2, 0, 2, 0),
                    VerticalAlignment = VerticalAlignment.Bottom,
                    IsHitTestVisible = false,
                };
                focusStrip.SetResourceReference(Border.BackgroundProperty, "InputBottomIdle");

                var inputGrid = new Grid();
                inputGrid.Children.Add(box);
                inputGrid.Children.Add(focusStrip);

                var inputShell = new Border
                {
                    CornerRadius = new CornerRadius(6),
                    BorderThickness = new Thickness(1),
                    SnapsToDevicePixels = true,
                    Child = inputGrid,
                };
                inputShell.SetResourceReference(Border.BackgroundProperty, "Surface2");
                inputShell.SetResourceReference(Border.BorderBrushProperty, "Line");

                void SyncInputFocus(object? _, RoutedEventArgs __)
                {
                    bool focused = box.IsKeyboardFocusWithin;
                    focusStrip.Height = focused ? 2.0 : 1.0;
                    focusStrip.SetResourceReference(Border.BackgroundProperty, focused ? "Accent" : "InputBottomIdle");
                    inputShell.SetResourceReference(Border.BorderBrushProperty, focused ? "Accent" : "Line");
                }
                box.GotKeyboardFocus += SyncInputFocus;
                box.LostKeyboardFocus += SyncInputFocus;

                card.Children.Add(inputShell);

                var ok = PrimaryButton(Loc.Get("Ok"), danger: false);
                var cancel = SecondaryButton(Loc.Get("Cancel"));
                card.Children.Add(ButtonRow(cancel, ok));

                ok.IsEnabled = initial.Trim().Length > 0;
                box.TextChanged += (_, _) => ok.IsEnabled = box.Text.Trim().Length > 0;
                box.KeyDown += (_, e) =>
                {
                    if (e.Key == Key.Enter && ok.IsEnabled)
                    {
                        e.Handled = true;
                        ok.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    }
                };

                var buttons = new List<Button> { ok, cancel };
                var actions = new List<Action>
                {
                    () => tcs.TrySetResult(box.Text.Trim()),
                    () => tcs.TrySetResult(null),
                };
                Mount(card, buttons, actions, box, onFocused: () => box.SelectAll());
            },
            () => tcs.TrySetResult(null));
        return tcs.Task;
    }

    internal static Task<int> ChooseAsync(string message, IReadOnlyList<string> choices, int dangerIndex = -1)
    {
        var tcs = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        Enqueue(() =>
        {
            var panel = new StackPanel();
            panel.Children.Add(new ScrollViewer
            {
                Content = MessageBlock(message), MaxHeight = 180, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false
            });
            var buttons = new List<Button>();
            var actions = new List<Action>();
            for (int i = 0; i <= choices.Count; i++)
            {
                int index = i;
                var label = index == choices.Count ? Loc.Get("Cancel") : choices[index];
                var button = index == dangerIndex ? PrimaryButton(label, true) : SecondaryButton(label);
                button.Margin = new Thickness(0, 8, 0, 0);
                button.HorizontalAlignment = HorizontalAlignment.Stretch;
                buttons.Add(button);
                actions.Add(() => tcs.TrySetResult(index == choices.Count ? -1 : index));
                panel.Children.Add(button);
            }
            Mount(panel, buttons, actions, buttons[0]);
        }, () => tcs.TrySetResult(-1));
        return tcs.Task;
    }

    // ---------- 组装与排队 ----------

    static TextBlock MessageBlock(string message)
    {
        var tb = new TextBlock
        {
            Text = message,
            FontSize = 13,
            LineHeight = 19,
            TextWrapping = TextWrapping.Wrap,
        };
        tb.SetResourceReference(TextBlock.ForegroundProperty, "TextBody");
        return tb;
    }

    static Button SecondaryButton(string text)
    {
        var btn = new Button
        {
            Style = (Style)Application.Current.FindResource("ChipBtn"),
            Content = text,
            FontSize = 12.5,
            Padding = new Thickness(14, 6, 14, 6),
            MinWidth = 80,
        };
        btn.SetResourceReference(Control.ForegroundProperty, "TextBody");
        btn.SetResourceReference(Control.BackgroundProperty, "Surface2");
        btn.SetResourceReference(Control.BorderBrushProperty, Theme.CardBorderBrushKey);
        return btn;
    }

    static Button PrimaryButton(string text, bool danger) => new()
    {
        Style = (Style)Application.Current.FindResource(danger ? "DangerBtn" : "AddBtn"),
        Content = text,
        MinWidth = 84,
    };

    static StackPanel ButtonRow(Button cancel, Button ok)
    {
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 18, 0, 0),
        };
        row.Children.Add(cancel);
        row.Children.Add(new Border { Width = 8 });
        row.Children.Add(ok);
        return row;
    }

    static void Enqueue(Action show, Action cancel)
    {
        var disp = Application.Current?.Dispatcher;
        if (disp == null || disp.HasShutdownStarted || disp.HasShutdownFinished)
        {
            cancel();
            return;
        }
        var req = new DialogRequest(show, cancel);
        if (disp.CheckAccess())
            EnqueueOnUi(req);
        else
            disp.BeginInvoke(() => EnqueueOnUi(req));
    }

    static void EnqueueOnUi(DialogRequest req)
    {
        if (!_showing)
        {
            _showing = true;
            req.Show();
        }
        else
        {
            Pending.Enqueue(req);
        }
    }

    static void AdvanceQueue()
    {
        if (Pending.Count > 0)
        {
            var next = Pending.Dequeue();
            next.Show();
        }
        else
        {
            _showing = false;
        }
    }

    static void EnsureWindowHook(Window win)
    {
        if (ReferenceEquals(_hookedWin, win)) return;
        if (_hookedWin != null) _hookedWin.Closed -= OnWindowClosed;
        _hookedWin = win;
        win.Closed += OnWindowClosed;
    }

    static void OnWindowClosed(object? sender, EventArgs e)
    {
        if (sender is Window w) w.Closed -= OnWindowClosed;
        _hookedWin = null;
        _restoreFocus = null;
        var rest = Pending.ToArray();
        Pending.Clear();
        _activeCancel?.Invoke();
        _activeCancel = null;
        _showing = false;
        foreach (var req in rest)
            req.Cancel();
    }

    static void Mount(StackPanel card, List<Button> buttons, List<Action> actions, UIElement focus, Action? onFocused = null)
    {
        var win = Application.Current?.MainWindow;
        if (win != null && (!win.IsVisible || win.WindowState == WindowState.Minimized))
        {
            EnsureOwnerVisible?.Invoke();
            win = Application.Current?.MainWindow;
        }
        var root = win?.Content as Grid;
        if (win == null || root == null)
        {
            _restoreFocus = null;
            actions[^1]();
            AdvanceQueue();
            return;
        }
        EnsureWindowHook(win);

        if (_restoreFocus == null && Keyboard.FocusedElement is DependencyObject prior && win.IsAncestorOf(prior))
            _restoreFocus = prior as IInputElement;

        var shadow = new System.Windows.Media.Effects.DropShadowEffect
        {
            BlurRadius = 28,
            ShadowDepth = 8,
            Direction = 270,
            Opacity = Theme.IsDark ? 0.48 : 0.24,
            Color = Theme.Color("ShadowColor"),
        };

        var cardBorder = new Border
        {
            Width = 388,
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(22, 20, 22, 18),
            Margin = new Thickness(0, 16, 0, 16),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            SnapsToDevicePixels = true,
            Child = card,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new ScaleTransform(0.97, 0.97),
            Effect = AppSettings.Current.LowPowerMode || SystemParameters.HighContrast ? null : shadow,
        };
        cardBorder.SetResourceReference(Border.BackgroundProperty, "Card");
        cardBorder.SetResourceReference(Border.BorderBrushProperty, Theme.CardBorderBrushKey);
        cardBorder.SetBinding(FrameworkElement.MaxHeightProperty,
            new System.Windows.Data.Binding("ActualHeight") { Source = win });

        var mask = new Border { Opacity = 0 };
        mask.SetResourceReference(Border.BackgroundProperty, "OverlayMask");
        var overlay = new Grid();
        KeyboardNavigation.SetTabNavigation(overlay, KeyboardNavigationMode.Cycle);
        KeyboardNavigation.SetControlTabNavigation(overlay, KeyboardNavigationMode.Contained);
        KeyboardNavigation.SetDirectionalNavigation(overlay, KeyboardNavigationMode.Cycle);
        overlay.Children.Add(mask);
        overlay.Children.Add(cardBorder);
        Grid.SetRow(overlay, 0);
        Grid.SetRowSpan(overlay, 2);
        Grid.SetColumn(overlay, 0);
        Grid.SetColumnSpan(overlay, 2);
        root.Children.Add(overlay);

        void OnThemeChanged(string mode)
        {
            shadow.Color = Theme.Color("ShadowColor", mode);
            shadow.Opacity = mode == Theme.Dark ? 0.48 : 0.24;
        }
        Theme.Changed += OnThemeChanged;
        overlay.Unloaded += (_, _) => Theme.Changed -= OnThemeChanged;

        var shownAt = Environment.TickCount64;
        var closing = false;
        void Close(int resultIndex)
        {
            if (closing) return;
            closing = true;
            _activeCancel = null;
            win.PreviewKeyDown -= OnEsc;
            Theme.Changed -= OnThemeChanged;
            overlay.IsHitTestVisible = false;
            overlay.IsEnabled = false;
            actions[resultIndex]();

            if (!Motion.Enabled) root.Children.Remove(overlay);
            else
            {
                var fade = Motion.Transition(1, 0, 140);
                fade.Completed += (_, _) => root.Children.Remove(overlay);
                mask.BeginAnimation(UIElement.OpacityProperty, fade);
                cardBorder.BeginAnimation(UIElement.OpacityProperty, fade);
            }

            var toRestore = Pending.Count == 0 ? _restoreFocus : null;
            if (Pending.Count == 0) _restoreFocus = null;

            // 立即释放占位并出队下一个，不依赖淡出动画结束
            AdvanceQueue();

            if (toRestore is UIElement el && el.IsVisible && el.IsEnabled && el.Focusable &&
                PresentationSource.FromVisual(el) != null)
            {
                el.Focus();
            }
        }

        void OnEsc(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape && TryHandleEscape())
                e.Handled = true;
        }

        _activeCancel = () => Close(actions.Count - 1); // 约定：最后一个动作永远是取消
        win.PreviewKeyDown += OnEsc;
        mask.MouseLeftButtonUp += (_, _) =>
        {
            if (Environment.TickCount64 - shownAt < 250) return; // 防打开瞬间误触
            Close(actions.Count - 1);
        };

        for (int i = 0; i < buttons.Count; i++)
        {
            var idx = i;
            buttons[i].Click += (_, _) => Close(idx);
        }

        mask.Opacity = cardBorder.Opacity = 1;
        var transform = (ScaleTransform)cardBorder.RenderTransform;
        transform.ScaleX = transform.ScaleY = 1;
        if (Motion.Enabled)
        {
            var fadeIn = Motion.Transition(0, 1);
            var scale = Motion.Transition(.97, 1, 180);
            mask.BeginAnimation(UIElement.OpacityProperty, fadeIn);
            cardBorder.BeginAnimation(UIElement.OpacityProperty, fadeIn);
            transform.BeginAnimation(ScaleTransform.ScaleXProperty, scale);
            transform.BeginAnimation(ScaleTransform.ScaleYProperty, scale);
        }

        focus.Focus();
        win.Dispatcher.BeginInvoke(() =>
        {
            if (closing) return;
            focus.Focus();
            onFocused?.Invoke();
        }, DispatcherPriority.Input);
    }
}
