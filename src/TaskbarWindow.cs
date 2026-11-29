using System;
using System.Runtime.InteropServices;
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
        readonly WinEventProc foregroundChanged;
        IntPtr foregroundHook;
        Settings placementSettings;
        Rect previousBounds;
        int? foregroundColor;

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
            var art = new Grid {
                Width = 30, Height = 30, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0),
                Background = new SolidColorBrush(Color.FromRgb(57, 72, 88)),
                Clip = new RectangleGeometry(new Rect(0, 0, 30, 30), 6, 6)
            };
            art.Children.Add(coverPlaceholder);
            art.Children.Add(cover);
            var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            words.Children.Add(lineViewport);
            words.Children.Add(nextLine);
            var row = new DockPanel { Margin = new Thickness(2, 0, 8, 0), ClipToBounds = true, IsHitTestVisible = false };
            DockPanel.SetDock(art, Dock.Left);
            row.Children.Add(art);
            row.Children.Add(words);
            Content = row;
            interop = new WindowInteropHelper(this);
            handle = interop.EnsureHandle();
            SetWindowLong(handle, ExtendedStyle, GetWindowLong(handle, ExtendedStyle) | 0x08000000 | 0x80 | 0x20);
            foregroundChanged = OnForegroundChanged;
            foregroundHook = SetWinEventHook(ForegroundEvent, ForegroundEvent, IntPtr.Zero, foregroundChanged,
                0, 0, SkipOwnProcess);
        }

        public bool HasNativeWindow { get { return IsWindow(handle); } }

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
            lineShift.BeginAnimation(TranslateTransform.XProperty, null);
            line.Measure(new Size(Double.PositiveInfinity, Double.PositiveInfinity));
            lineViewport.Height = line.DesiredSize.Height;
            var overflow = line.DesiredSize.Width - lineViewport.ActualWidth;
            if (!lineViewport.IsVisible || lineViewport.ActualWidth <= 0 || overflow < 0.5) return;

            const double hold = 0.4;
            var travel = Math.Min(2.5, Math.Max(0.3, overflow / 100));
            var scroll = new DoubleAnimationUsingKeyFrames { RepeatBehavior = RepeatBehavior.Forever };
            scroll.KeyFrames.Add(new LinearDoubleKeyFrame(0, TimeSpan.FromSeconds(hold)));
            scroll.KeyFrames.Add(new LinearDoubleKeyFrame(-overflow, TimeSpan.FromSeconds(hold + travel)));
            scroll.KeyFrames.Add(new LinearDoubleKeyFrame(-overflow, TimeSpan.FromSeconds(2 * hold + travel)));
            scroll.KeyFrames.Add(new LinearDoubleKeyFrame(0, TimeSpan.FromSeconds(2 * (hold + travel))));
            lineShift.BeginAnimation(TranslateTransform.XProperty, scroll);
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
            if (bar.Width < bar.Height || bar.Width < 450 || bar.Height < 16 ||
                Math.Min(bar.Bottom, desktop.Screen.Bottom) - Math.Max(bar.Top, desktop.Screen.Top) < bar.Height / 2)
            {
                Conceal();
                return;
            }

            var dpi = GetDpiForWindow(taskbar);
            double scale = dpi > 0 ? dpi / 96.0 : 1;
            int width = Math.Min((int)(settings.Width * scale), bar.Width / 3);
            int inset = Math.Min((int)(settings.Inset * scale), bar.Width - width);
            int x = settings.Left ? bar.Left + inset : bar.Right - inset - width;
            PlaceAboveTaskbar(taskbar, new Rect(x, bar.Top, width, bar.Height), raise);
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
            if (!customColor.HasValue)
            {
                var value = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                    "SystemUsesLightTheme", 0);
                customColor = value is int && (int)value == 1 ? 0 : 0xFFFFFF;
            }
            int rgb = customColor.Value;
            if (foregroundColor == rgb) return;
            foregroundColor = rgb;
            var brush = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
            brush.Freeze();
            line.Foreground = brush;
            nextLine.Foreground = brush;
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
        struct NativeRect
        {
            public int Left, Top, Right, Bottom;
            public int Width { get { return Right - Left; } }
            public int Height { get { return Bottom - Top; } }
        }

        [StructLayout(LayoutKind.Sequential)]
        struct MonitorInfo { public int Size; public NativeRect Screen, Work; public int Flags; }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string name, string title);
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
