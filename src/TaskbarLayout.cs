using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;

namespace TaskbarLyrics
{
    static class TaskbarLayout
    {
        public static Rect Caption(Rect anchor, Rect screen, double scale, double textWidth, bool twoLines)
        {
            bool right = anchor.Left + anchor.Width / 2 > screen.Left + screen.Width / 2;
            double gap = Math.Ceiling(8 * scale);
            double available = (right ? anchor.Left - screen.Left : screen.Right - anchor.Right) - 2 * gap;
            double width = Math.Min(available, Math.Ceiling(Math.Min(360, textWidth + 30) * scale));
            double height = Math.Ceiling((twoLines ? 54 : 36) * scale);
            if (width < 32 * scale || height > screen.Height) return Rect.Empty;
            double x = right ? anchor.Left - gap - width : anchor.Right + gap;
            double y = Math.Floor(anchor.Top + (anchor.Height - height) / 2);
            return new Rect(x, Math.Max(screen.Top, Math.Min(screen.Bottom - height, y)), width, height);
        }

        public static bool ShowCaption(SideMode mode, Rect anchor, Rect caption, Point pointer, double scale)
        {
            if (caption.IsEmpty) return false;
            if (mode == SideMode.Hover)
            {
                var center = new Point(anchor.Left + anchor.Width / 2, anchor.Top + anchor.Height / 2);
                return anchor.Contains(pointer) && Math.Abs(pointer.X - center.X) <= 15 * scale &&
                    Math.Abs(pointer.Y - center.Y) <= 15 * scale;
            }
            // Keep using the original rectangle while hidden so the text cannot flicker back under the mouse.
            caption.Inflate(8 * scale, 8 * scale);
            return mode == SideMode.Edge && !caption.Contains(pointer);
        }

        public static Rect Bounds(Rect bar, Rect screen, double scale, Settings settings, Rect? gap)
        {
            bool vertical = bar.Height > bar.Width;
            Rect visible = Rect.Intersect(bar, screen);
            if (visible.IsEmpty || (vertical ? visible.Width < bar.Width / 2 : visible.Height < bar.Height / 2))
                return Rect.Empty;

            if (!vertical)
            {
                if (bar.Width < 450 || bar.Height < 16) return Rect.Empty;
                double width = Math.Min(Math.Floor(settings.Width * scale), Math.Floor(bar.Width / 3));
                double inset = Math.Min(Math.Floor(settings.Inset * scale), bar.Width - width);
                double x = settings.Left ? bar.Left + inset : bar.Right - inset - width;
                return new Rect(x, bar.Top, width, bar.Height);
            }

            if (visible.Width < 16 || visible.Height < 60 * scale) return Rect.Empty;
            double height = Math.Floor(settings.VerticalHeight * scale);
            double y;
            if (settings.AutoVertical && gap.HasValue)
            {
                Rect space = Rect.Intersect(visible, gap.Value);
                double padding = Math.Ceiling(4 * scale);
                if (space.IsEmpty || space.Height < 38 * scale + 2 * padding) return Rect.Empty;
                height = Math.Min(height, space.Height - 2 * padding);
                y = Math.Floor(space.Top + (space.Height - height) / 2);
            }
            else
            {
                height = Math.Min(height, visible.Height);
                double inset = Math.Min(Math.Floor(settings.VerticalInset * scale), visible.Height - height);
                y = settings.FromTop ? visible.Top + inset : visible.Bottom - inset - height;
            }
            return new Rect(visible.Left, y, visible.Width, height);
        }

        public static Rect LargestGap(Rect bar, List<Rect> buttons)
        {
            buttons.Sort((a, b) => a.Top.CompareTo(b.Top));
            double start = bar.Top;
            double bestStart = start, bestHeight = 0;
            foreach (Rect button in buttons)
            {
                if (!bar.IntersectsWith(button)) continue;
                if (button.Top - start > bestHeight)
                {
                    bestStart = start;
                    bestHeight = button.Top - start;
                }
                start = Math.Max(start, button.Bottom);
            }
            if (bar.Bottom - start > bestHeight)
                return new Rect(bar.Left, start, bar.Width, bar.Bottom - start);
            return bestHeight > 0 ? new Rect(bar.Left, bestStart, bar.Width, bestHeight) : Rect.Empty;
        }
    }

    // The XAML buttons can extend well past Explorer's legacy task-list HWND.
    // Query them off the dispatcher, with at most one outstanding UIA request.
    sealed class TaskbarButtons
    {
        readonly Stopwatch clock = Stopwatch.StartNew();
        Task<Rect?> scan;
        IntPtr owner;
        Rect scannedBar;
        Rect? gap;
        long refreshAt;

        public Rect? GetGap(IntPtr taskbar, Rect bar)
        {
            bool changed = taskbar != owner || bar != scannedBar;
            if (scan != null && scan.IsCompleted)
            {
                try
                {
                    Rect? result = scan.GetAwaiter().GetResult();
                    if (!changed) gap = result;
                }
                catch (Exception error)
                {
                    // Explorer can disappear or invalidate a button during a scan.
                    Debug.WriteLine(error);
                    if (gap == Rect.Empty) gap = null;
                }
                scan = null;
                refreshAt = clock.ElapsedMilliseconds + 1500;
            }
            if (scan == null && (changed || clock.ElapsedMilliseconds >= refreshAt))
            {
                if (changed) gap = Rect.Empty;
                owner = taskbar;
                scannedBar = bar;
                scan = Task.Run(() => ReadGap(taskbar, bar));
            }
            return changed ? Rect.Empty : gap;
        }

        static Rect? ReadGap(IntPtr taskbar, Rect bar)
        {
            var root = AutomationElement.FromHandle(taskbar);
            var condition = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button);
            var cache = new CacheRequest { AutomationElementMode = AutomationElementMode.None };
            cache.Add(AutomationElement.BoundingRectangleProperty);
            cache.Add(AutomationElement.IsOffscreenProperty);
            var buttons = new List<Rect>();
            using (cache.Activate())
            {
                foreach (AutomationElement button in root.FindAll(TreeScope.Descendants, condition))
                {
                    var info = button.Cached;
                    var bounds = info.BoundingRectangle;
                    if (!info.IsOffscreen && bounds.Width > 0 && bounds.Height > 0 && bounds.IntersectsWith(bar))
                        buttons.Add(bounds);
                }
            }
            // Older shells may not expose taskbar buttons. Use the saved manual position there.
            if (buttons.Count == 0) return null;
            return TaskbarLayout.LargestGap(bar, buttons);
        }
    }
}
