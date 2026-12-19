using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Microsoft.Win32;

namespace TaskbarLyrics
{
    sealed class TaskbarWindow : Window
    {
        const int ExtendedStyle = -20;
        const uint PreviousInZOrder = 3;
        const uint OwnerWindow = 4;
        const uint ForegroundEvent = 0x0003;
        const uint SkipOwnProcess = 0x0002;
        const uint ShowWithoutActivation = 0x0040 | 0x0010 | 0x0200;
        static readonly IntPtr TopmostWindow = new IntPtr(-1);
        readonly WindowInteropHelper interop;
        readonly IntPtr handle;
        readonly TextBlock line, nextLine;
        readonly Canvas lineViewport;
        readonly TranslateTransform lineShift = new TranslateTransform();
        readonly Image cover;
        readonly TextBlock coverPlaceholder;
        readonly DockPanel row;
        readonly Grid art;
        readonly StackPanel words;
        readonly Border caption;
        readonly VerticalLyrics columns = new VerticalLyrics { Visibility = Visibility.Collapsed };
        readonly TaskbarButtons buttons = new TaskbarButtons();
        readonly WinEventProc foregroundChanged;
        IntPtr foregroundHook;
        Settings placementSettings;
        Rect previousBounds;
        int? foregroundColor;
        bool customInk, hasTrack;
        Brush normalInk = Brushes.White, edgeInk = Brushes.White;
        Brush edgeBackground = DarkBackground;
        static readonly Brush DarkBackground = new SolidColorBrush(Color.FromArgb(239, 40, 43, 51));
        static readonly Brush LightBackground = new SolidColorBrush(Color.FromArgb(243, 248, 248, 250));

        public TaskbarWindow()
        {
            Title = "任务栏歌词";
            Width = 320;
            Height = 32;
            ResizeMode = ResizeMode.NoResize;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowActivated = false;
            ShowInTaskbar = false;
            Focusable = false;
            IsHitTestVisible = false;
            Topmost = true;
            line = MakeLine(13, FontWeights.SemiBold);
            line.TextTrimming = TextTrimming.None;
            line.RenderTransform = lineShift;
            lineViewport = new Canvas { ClipToBounds = true, Height = 18 };
            lineViewport.Children.Add(line);
            lineViewport.SizeChanged += (sender, args) => { if (args.WidthChanged) UpdateScroll(); };
            lineViewport.IsVisibleChanged += (sender, args) => UpdateScroll();
            nextLine = MakeLine(11, FontWeights.Normal);
            nextLine.Opacity = 0.62;
            cover = new Image { Stretch = Stretch.UniformToFill };
            coverPlaceholder = new TextBlock {
                Text = "♪", FontSize = 19, Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            };
            art = new Grid {
                Width = 30, Height = 30, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0),
                Background = new SolidColorBrush(Color.FromRgb(57, 72, 88)),
                Clip = new RectangleGeometry(new Rect(0, 0, 30, 30), 6, 6)
            };
            art.Children.Add(coverPlaceholder);
            art.Children.Add(cover);
            words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            words.Children.Add(lineViewport);
            words.Children.Add(nextLine);
            caption = new Border { Child = words, VerticalAlignment = VerticalAlignment.Center };
            row = new DockPanel { Margin = new Thickness(2, 0, 8, 0), ClipToBounds = true, IsHitTestVisible = false };
            DockPanel.SetDock(art, Dock.Left);
            row.Children.Add(art);
            var lyrics = new Grid();
            lyrics.Children.Add(caption);
            lyrics.Children.Add(columns);
            row.Children.Add(lyrics);
            Content = row;
            interop = new WindowInteropHelper(this);
            handle = interop.EnsureHandle();
            // Layered + transparent passes pointer input through to other processes, including on opaque pixels.
            const int noActivate = 0x08000000, toolWindow = 0x80, transparent = 0x20;
            SetWindowLong(handle, ExtendedStyle, GetWindowLong(handle, ExtendedStyle) | noActivate | toolWindow | transparent);
            foregroundChanged = OnForegroundChanged;
            foregroundHook = SetWinEventHook(ForegroundEvent, ForegroundEvent, IntPtr.Zero, foregroundChanged,
                0, 0, SkipOwnProcess);
        }

        public bool HasNativeWindow { get { return IsWindow(handle); } }
        public bool IsVertical { get; private set; }

        static TextBlock MakeLine(double size, FontWeight weight)
        {
            return new TextBlock {
                FontSize = size, FontWeight = weight, TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.NoWrap, Foreground = Brushes.White
            };
        }

        public void SetArtwork(ImageSource source)
        {
            cover.Source = source;
        }

        public void Render(string value, string upcoming, Settings settings, bool showArtwork = true)
        {
            hasTrack = showArtwork;
            if (line.Text != value)
            {
                line.Text = value;
                UpdateScroll();
            }
            if (nextLine.Text != upcoming) nextLine.Text = upcoming;
            bool hasArtwork = showArtwork && cover.Source != null;
            cover.Visibility = hasArtwork ? Visibility.Visible : Visibility.Collapsed;
            coverPlaceholder.Visibility = hasArtwork ? Visibility.Collapsed : Visibility.Visible;
            placementSettings = settings;
            Place(settings, false);
        }

        void UpdateScroll()
        {
            line.Measure(new Size(Double.PositiveInfinity, Double.PositiveInfinity));
            lineViewport.Height = line.DesiredSize.Height;
            Scroll(lineShift, TranslateTransform.XProperty, lineViewport.IsVisible,
                lineViewport.ActualWidth, line.DesiredSize.Width);
        }

        internal static void Scroll(TranslateTransform shift, DependencyProperty axis, bool visible,
            double viewport, double length)
        {
            shift.BeginAnimation(axis, null);
            var overflow = length - viewport;
            if (!visible || viewport <= 0 || overflow < 0.5) return;

            const double hold = 0.4;
            var travel = Math.Min(2.5, Math.Max(0.3, overflow / 100));
            var scroll = new DoubleAnimationUsingKeyFrames { RepeatBehavior = RepeatBehavior.Forever };
            scroll.KeyFrames.Add(new LinearDoubleKeyFrame(0, TimeSpan.FromSeconds(hold)));
            scroll.KeyFrames.Add(new LinearDoubleKeyFrame(-overflow, TimeSpan.FromSeconds(hold + travel)));
            scroll.KeyFrames.Add(new LinearDoubleKeyFrame(-overflow, TimeSpan.FromSeconds(2 * hold + travel)));
            scroll.KeyFrames.Add(new LinearDoubleKeyFrame(0, TimeSpan.FromSeconds(2 * (hold + travel))));
            shift.BeginAnimation(axis, scroll);
        }

        void Conceal()
        {
            if (IsVisible) Hide();
            previousBounds = Rect.Empty;
        }

        void OnForegroundChanged(IntPtr hook, uint eventId, IntPtr foreground, int objectId, int childId,
            uint threadId, uint eventTime)
        {
            if (placementSettings != null && HasNativeWindow) Place(placementSettings, true);
        }

        public void StopTrackingForeground()
        {
            if (foregroundHook == IntPtr.Zero) return;
            UnhookWinEvent(foregroundHook);
            foregroundHook = IntPtr.Zero;
        }

        protected override void OnClosed(EventArgs args)
        {
            StopTrackingForeground();
            base.OnClosed(args);
        }

        void Place(Settings settings, bool raise)
        {
            var taskbar = FindWindow("Shell_TrayWnd", null);
            var desktop = new MonitorInfo { Size = Marshal.SizeOf(typeof(MonitorInfo)) };
            NativeRect bar;
            if (taskbar == IntPtr.Zero || !IsWindowVisible(taskbar) || !GetWindowRect(taskbar, out bar) ||
                !GetMonitorInfo(MonitorFromWindow(taskbar, 2), ref desktop))
            {
                Conceal();
                return;
            }
            var dpi = GetDpiForWindow(taskbar);
            double scale = dpi > 0 ? dpi / 96.0 : 1;
            IsVertical = bar.Height > bar.Width;
            if (IsVertical && FullScreenApp(taskbar, desktop.Screen))
            {
                Conceal();
                return;
            }
            Rect? gap = IsVertical && settings.AutoVertical ? buttons.GetGap(taskbar, bar.Bounds) : null;
            var bounds = TaskbarLayout.Bounds(bar.Bounds, desktop.Screen.Bounds, scale, settings, gap);
            if (bounds.IsEmpty)
            {
                Conceal();
                return;
            }

            if (IsVertical && settings.SideDisplay != SideMode.Inside)
                bounds = ApplyEdgeLayout(bounds, desktop.Screen.Bounds, scale, settings.SideDisplay);
            else
                ApplyLayout(bounds, scale);
            PlaceAboveTaskbar(taskbar, bounds, raise);
        }

        Rect ApplyEdgeLayout(Rect anchor, Rect screen, double scale, SideMode mode)
        {
            bool twoLines = mode == SideMode.Hover && !String.IsNullOrEmpty(nextLine.Text);
            columns.Visibility = Visibility.Collapsed;
            art.Visibility = Visibility.Visible;
            nextLine.Visibility = twoLines ? Visibility.Visible : Visibility.Collapsed;
            if (line.FontSize != 14)
            {
                line.FontSize = 14;
                line.FontWeight = FontWeights.Medium;
                UpdateScroll();
            }
            double width = line.DesiredSize.Width;
            if (twoLines)
            {
                nextLine.Measure(new Size(Double.PositiveInfinity, Double.PositiveInfinity));
                width = Math.Max(width, nextLine.DesiredSize.Width);
            }
            var box = TaskbarLayout.Caption(anchor, screen, scale, width, twoLines);
            NativePoint pointer;
            bool show = hasTrack && GetCursorPos(out pointer) &&
                TaskbarLayout.ShowCaption(mode, anchor, box, new Point(pointer.X, pointer.Y), scale);
            caption.Visibility = show ? Visibility.Visible : Visibility.Hidden;
            caption.Background = edgeBackground;
            caption.Height = twoLines ? 54 : 36;
            caption.CornerRadius = new CornerRadius(twoLines ? 12 : 18);
            caption.Padding = new Thickness(14, 0, 14, 0);
            line.Foreground = nextLine.Foreground = edgeInk;
            row.Margin = new Thickness(0);
            bool right = box.Left < anchor.Left;
            DockPanel.SetDock(art, right ? Dock.Right : Dock.Left);
            double side = Math.Max(0, (anchor.Width / scale - art.Width) / 2);
            double inner = side + Math.Ceiling(8 * scale) / scale;
            art.Margin = right ? new Thickness(inner, 0, side, 0) : new Thickness(side, 0, inner, 0);
            return Rect.Union(anchor, box);
        }

        void ApplyLayout(Rect bounds, double scale)
        {
            bool vertical = IsVertical;
            caption.Visibility = vertical ? Visibility.Collapsed : Visibility.Visible;
            columns.Visibility = vertical ? Visibility.Visible : Visibility.Collapsed;
            nextLine.Visibility = Visibility.Visible;
            caption.Background = null;
            caption.Height = Double.NaN;
            caption.Padding = new Thickness(0);
            line.Foreground = nextLine.Foreground = normalInk;
            if (line.FontSize != 13)
            {
                line.FontSize = 13;
                line.FontWeight = FontWeights.SemiBold;
                UpdateScroll();
            }
            DockPanel.SetDock(art, vertical ? Dock.Top : Dock.Left);
            row.Margin = vertical ? new Thickness(0, 2, 0, 2) : new Thickness(2, 0, 8, 0);
            art.Margin = vertical ? new Thickness(0, 0, 0, 6) : new Thickness(0, 0, 8, 0);
            art.Visibility = vertical && (bounds.Height < 145 * scale || bounds.Width < 30 * scale)
                ? Visibility.Collapsed : Visibility.Visible;
            if (vertical) columns.Render(line.Text);
        }

        void PlaceAboveTaskbar(IntPtr taskbar, Rect bounds, bool raise)
        {
            // Windows keeps an owned popup above its owner, including when that owner is activated.
            bool attached = GetWindow(handle, OwnerWindow) == taskbar;
            // Explorer can hide the native HWND without updating WPF's IsVisible property.
            if (!raise && attached && previousBounds == bounds && IsVisible && IsWindowVisible(handle) &&
                IsAbove(handle, taskbar)) return;

            if (!attached) interop.Owner = taskbar;
            if (!IsVisible) Show();
            if (SetWindowPos(handle, TopmostWindow, (int)bounds.X, (int)bounds.Y,
                (int)bounds.Width, (int)bounds.Height, ShowWithoutActivation))
                previousBounds = bounds;
        }

        public void RefreshTheme(int? customColor)
        {
            bool custom = customColor.HasValue;
            if (!customColor.HasValue)
            {
                var value = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                    "SystemUsesLightTheme", 0);
                customColor = value is int && (int)value == 1 ? 0 : 0xFFFFFF;
            }
            int rgb = customColor.Value;
            if (foregroundColor == rgb && customInk == custom) return;
            foregroundColor = rgb;
            customInk = custom;
            var brush = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
            brush.Freeze();
            normalInk = brush;
            edgeInk = custom ? brush : Brushes.White;
            var color = brush.Color;
            double luminance = 0.2126 * color.ScR + 0.7152 * color.ScG + 0.0722 * color.ScB;
            edgeBackground = custom && luminance < 0.22 ? LightBackground : DarkBackground;
            System.Windows.Documents.TextElement.SetForeground(columns, brush);
        }

        static bool FullScreenApp(IntPtr taskbar, NativeRect screen)
        {
            var foreground = GetForegroundWindow();
            NativeRect bounds;
            if (foreground == IntPtr.Zero || foreground == taskbar || !GetWindowRect(foreground, out bounds) ||
                bounds.Left > screen.Left || bounds.Top > screen.Top ||
                bounds.Right < screen.Right || bounds.Bottom < screen.Bottom) return false;
            var name = new StringBuilder(64);
            GetClassName(foreground, name, name.Capacity);
            return name.ToString() != "Progman" && name.ToString() != "WorkerW";
        }

        static bool IsAbove(IntPtr target, IntPtr window)
        {
            for (int steps = 0; steps < 256; steps++)
            {
                window = GetWindow(window, PreviousInZOrder);
                if (window == IntPtr.Zero) return false;
                if (window == target) return true;
            }
            return false;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct NativePoint { public int X, Y; }

        [StructLayout(LayoutKind.Sequential)]
        struct NativeRect
        {
            public int Left, Top, Right, Bottom;
            public int Width { get { return Right - Left; } }
            public int Height { get { return Bottom - Top; } }
            public Rect Bounds { get { return new Rect(Left, Top, Width, Height); } }
        }

        [StructLayout(LayoutKind.Sequential)]
        struct MonitorInfo { public int Size; public NativeRect Screen, Work; public int Flags; }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string name, string title);
        [DllImport("user32.dll")] static extern bool GetCursorPos(out NativePoint point);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr handle, StringBuilder name, int size);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr window, out NativeRect rect);
        [DllImport("user32.dll")] static extern bool IsWindow(IntPtr window);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr window, uint command);
        [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr window, int flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
        [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr window);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int cx, int cy, uint flags);
        delegate void WinEventProc(IntPtr hook, uint eventId, IntPtr window, int objectId, int childId, uint threadId, uint time);
        [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint first, uint last, IntPtr module,
            WinEventProc callback, uint processId, uint threadId, uint flags);
        [DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr hook);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] static extern int GetWindowLong(IntPtr window, int index);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] static extern int SetWindowLong(IntPtr window, int index, int value);
    }
}
