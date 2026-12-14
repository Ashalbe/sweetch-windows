using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Input;
using System.Globalization;
using Sweetch.Core;
using Sweetch.App.Native;
using Sweetch.App.UI;
using static Sweetch.App.UI.Controls;
using static Sweetch.Core.Loc;

namespace Sweetch.App.Speech;

internal sealed class DictationWindow : Window
{
    private readonly TextBlock _status, _hint;
    private readonly Border _pause, _finish;
    private readonly TextBlock _pauseLabel;
    private readonly TextBox _editor;
    private readonly Border _surface;
    private readonly Win32.RECT _initialWorkArea;
    private readonly string _shortcut;
    private bool _recording, _preserveCaret, _allowClose;
    private bool _userMoved, _dragging, _resizing, _layoutReady;
    public string DraftText => _editor.Text;
    public int SelectionStart => _editor.SelectionStart;
    public int SelectionLength => _editor.SelectionLength;
    public IntPtr Handle => new WindowInteropHelper(this).Handle;

    public DictationWindow(Action finish, Action cancel, string shortcut, bool livePreview = true, bool inline = false,
        Action? pauseResume = null, bool terminal = false, IntPtr anchorWindow = default, Action? moved = null)
    {
        _shortcut = shortcut;
        Win32.POINT anchor;
        if (anchorWindow != IntPtr.Zero && Win32.GetWindowRect(anchorWindow, out var target))
            anchor = new Win32.POINT { X = target.Left + (target.Right - target.Left) / 2, Y = target.Top + (target.Bottom - target.Top) / 2 };
        else Win32.GetCursorPos(out anchor);
        _initialWorkArea = Win32.WorkAreaAt(anchor);
        FontFamily = Theme.UiFont;
        Title = T("Sweetch dictation", "Sweetch — диктовка");
        Width = Math.Min(440, SystemParameters.WorkArea.Width - 48); Height = 240;
        ResizeMode = ResizeMode.NoResize; WindowStyle = WindowStyle.None;
        AllowsTransparency = true; Background = Brushes.Transparent; ShowInTaskbar = false;
        ShowActivated = false; Topmost = true;
        // Show never steals focus; an explicit click may activate the editable draft.
        SourceInitialized += (_, _) => Win32.AddExStyle(Handle, Win32.WS_EX_TOOLWINDOW);
        Loaded += (_, _) => ResizeForDraft();
        SizeChanged += (_, _) => PositionWindow();
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(ResizeForDraft);
        Closing += (_, e) => { if (!_allowClose && IsVisible) { e.Cancel = true; cancel(); } };
        var panel = new StackPanel();
        var header = new DockPanel();
        var grip = Icon(Glyphs.Drag, 18, Theme.Muted);
        grip.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(grip, Dock.Right); header.Children.Add(grip);
        header.Children.Add(Text(T("Dictation", "Диктовка"), 18, FontWeights.SemiBold));
        var dragArea = new Border { Background = Brushes.Transparent, Cursor = Cursors.SizeAll, Child = header,
            ToolTip = T("Drag to move this window", "Перетащите, чтобы переместить окно") };
        dragArea.MouseLeftButtonDown += (_, e) =>
        {
            if (e.LeftButton != MouseButtonState.Pressed) return;
            _userMoved = true; _dragging = true;
            try { DragMove(); }
            catch (InvalidOperationException) { }
            finally { _dragging = false; ResizeForDraft(); moved?.Invoke(); }
            e.Handled = true;
        };
        panel.Children.Add(dragArea);
        _status = Text("", 12, brush: Theme.Muted); _status.Margin = new Thickness(0, 8, 0, 12);
        panel.Children.Add(_status);
        _editor = new TextBox
        {
            Name = "DictationEditor",
            Height = 60, FontSize = 15, FontFamily = Theme.UiFont,
            TextWrapping = TextWrapping.Wrap, AcceptsReturn = true, AcceptsTab = false,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, IsReadOnly = true, IsReadOnlyCaretVisible = true,
            Background = Theme.Page, Foreground = Theme.Text, BorderBrush = Theme.PanelBorder,
            BorderThickness = new Thickness(1), Padding = new Thickness(10), Margin = new Thickness(0, 0, 0, 10),
        };
        _editor.PreviewMouseLeftButtonDown += (_, _) =>
        {
            if (!_recording) return;
            _preserveCaret = true;
            pauseResume?.Invoke();
        };
        panel.Children.Add(_editor);
        _hint = Text(terminal
            ? T("Terminal: review the complete text, then press Insert. Enter is not sent.", "Терминал: проверьте весь текст и нажмите «Вставить». Enter не отправляется.")
            : T("Pause to edit. Continue inserts at the cursor or replaces selected text; Insert finishes.",
                "На паузе текст можно исправить. Продолжение — с курсора или вместо выделения; «Вставить» завершает."), 12, brush: Theme.Muted);
        _hint.Margin = new Thickness(0, 0, 0, 12);
        panel.Children.Add(_hint);
        var buttons = new WrapPanel();
        _pause = Button(T("Pause", "Пауза"), () => pauseResume?.Invoke(), primary: true);
        _pauseLabel = ((StackPanel)_pause.Child).Children.OfType<TextBlock>().Last();
        buttons.Children.Add(_pause);
        _finish = Button(T("Insert", "Вставить"), finish); _finish.Margin = new Thickness(10, 0, 0, 0);
        buttons.Children.Add(_finish);
        var cancelButton = Button(T("Cancel", "Отмена"), cancel); cancelButton.Margin = new Thickness(10, 0, 0, 0);
        buttons.Children.Add(cancelButton);
        panel.Children.Add(buttons);
        _surface = new Border { Padding = new Thickness(20, 16, 20, 14), Background = Theme.Card,
            BorderBrush = Theme.Ink, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(18),
            Child = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled } };
        Content = _surface;
        _editor.TextChanged += (_, _) => ResizeForDraft();
        _layoutReady = true;
        SetRecording();
    }

    private Win32.RECT WorkArea()
    {
        if (_userMoved && Handle != IntPtr.Zero && Win32.GetWindowRect(Handle, out var rect))
            return Win32.WorkAreaAt(new Win32.POINT { X = rect.Left + (rect.Right - rect.Left) / 2, Y = rect.Top + (rect.Bottom - rect.Top) / 2 });
        return _initialWorkArea;
    }

    private void ResizeForDraft()
    {
        if (!_layoutReady || _resizing || _dragging) return;
        _resizing = true;
        try
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            var work = WorkArea();
            var maxWidth = Math.Min(620, Math.Max(180, (work.Right - work.Left) / dpi.DpiScaleX - 48));
            var minWidth = Math.Min(440, maxWidth);
            var desiredWidth = Math.Clamp(440 + Math.Max(0, _editor.Text.Length - 80) * 0.45, minWidth, maxWidth);
            Width = Math.Clamp(Math.Max(Width, desiredWidth), minWidth, maxWidth);
            var maxHeight = Math.Min(460, Math.Max(160, (work.Bottom - work.Top) / dpi.DpiScaleY - 48));
            var previousHeight = _editor.Height;
            _surface.Measure(new Size(Width, double.PositiveInfinity));
            var chrome = _surface.DesiredSize.Height - previousHeight;
            var maxEditor = Math.Max(40, maxHeight - chrome);
            double textHeight;
            if (_editor.Text.Length > 2000) textHeight = maxEditor;
            else
            {
                var text = new FormattedText(_editor.Text + "\u200B", CultureInfo.CurrentUICulture, FlowDirection,
                    new Typeface(_editor.FontFamily, _editor.FontStyle, _editor.FontWeight, _editor.FontStretch),
                    _editor.FontSize, Theme.Text, dpi.PixelsPerDip) { MaxTextWidth = Math.Max(80, Width - 64) };
                textHeight = Math.Ceiling(text.Height) + 26;
            }
            _editor.Height = Math.Clamp(Math.Max(previousHeight, textHeight), Math.Min(60, maxEditor), maxEditor);
            Height = Math.Min(maxHeight, chrome + _editor.Height);
        }
        finally { _resizing = false; }
        PositionWindow();
    }

    private void PositionWindow()
    {
        if (_dragging) return;
        if (Handle == IntPtr.Zero)
        {
            var work = SystemParameters.WorkArea;
            Left = work.Left + (work.Width - Width) / 2;
            Top = work.Top + (work.Height - Height) / 2;
            return;
        }
        if (!IsLoaded || !Win32.GetWindowRect(Handle, out var rect)) return;
        var area = WorkArea();
        var width = rect.Right - rect.Left; var height = rect.Bottom - rect.Top;
        var dpi = VisualTreeHelper.GetDpi(this);
        var gapX = (int)Math.Round(12 * dpi.DpiScaleX); var gapY = (int)Math.Round(12 * dpi.DpiScaleY);
        var x = _userMoved ? rect.Left : area.Left + (area.Right - area.Left - width) / 2;
        var y = _userMoved ? rect.Top : area.Top + (area.Bottom - area.Top - height) / 2;
        x = Math.Clamp(x, area.Left + gapX, Math.Max(area.Left + gapX, area.Right - width - gapX));
        y = Math.Clamp(y, area.Top + gapY, Math.Max(area.Top + gapY, area.Bottom - height - gapY));
        Win32.SetWindowPos(Handle, IntPtr.Zero, x, y, 0, 0,
            Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE | Win32.SWP_NOZORDER);
    }

    public void ApplyDraft(string text, int caret)
    {
        var selected = _editor.SelectionStart;
        var selectedLength = _editor.SelectionLength;
        if (_editor.Text != text) _editor.Text = text;
        _editor.Select(Math.Clamp(_preserveCaret ? selected : caret, 0, text.Length),
            _preserveCaret ? Math.Min(selectedLength, text.Length - Math.Clamp(selected, 0, text.Length)) : 0);
        if (!_preserveCaret) _editor.ScrollToEnd();
    }
    public void SetPreview(string text) => ApplyDraft(text, text.Length);
    public void SetElapsed(int seconds)
    {
        _status.Text = $"{seconds / 60:00}:{seconds % 60:00}  ·  {_shortcut} " + T("to insert", "— вставить");
    }
    public void SetRecording()
    {
        _recording = true; _preserveCaret = false; _editor.IsReadOnly = true;
        _pauseLabel.Text = T("Pause", "Пауза"); _pause.IsEnabled = _finish.IsEnabled = true;
        SetElapsed(0);
        ResizeForDraft();
    }
    public void SetProcessing()
    {
        _recording = false; _editor.IsReadOnly = true;
        _status.Text = T("Preparing the final segment…", "Уточняю последний фрагмент…");
        _pause.IsEnabled = _finish.IsEnabled = false;
        ResizeForDraft();
    }
    public void SetPaused()
    {
        _recording = false; _editor.IsReadOnly = false;
        _status.Text = T("Paused — edit text or move the cursor", "Пауза — можно править текст и переставлять курсор");
        _pauseLabel.Text = T("Continue", "Продолжить"); _pause.IsEnabled = _finish.IsEnabled = true;
        ResizeForDraft();
    }
    public void SetPreviewUnavailable()
    {
        _hint.Text = T("Preview unavailable. Recognition will be retried on pause.", "Предпросмотр недоступен. На паузе распознавание будет повторено.");
        ResizeForDraft();
    }
    public void ShowFallback(bool interrupted)
    {
        _hint.Text = interrupted
            ? T("Field update paused. The complete draft remains here for review and copying.", "Обновление внешнего поля остановлено. Полный текст остаётся здесь для проверки и копирования.")
            : T("This field uses complete insertion after review.", "Для этого поля весь текст вставляется после проверки.");
        ResizeForDraft();
    }
    public void Dismiss() { _allowClose = true; Close(); }
}
