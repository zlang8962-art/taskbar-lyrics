using System;
using System.Collections.Generic;
using System.Web.Script.Serialization;
using System.Windows;
using TaskbarLyrics;

static class LayoutChecks
{
    static void Check(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException(description);
        Console.WriteLine("PASS " + description);
    }

    static void Main()
    {
        var json = new JavaScriptSerializer();
        var settings = json.Deserialize<Settings>(@"{""Width"":270,""Inset"":105,""Left"":true}");
        Check(settings.AutoVertical && settings.VerticalHeight == 220,
            "old settings enable automatic vertical placement");
        Check(settings.SideDisplay == SideMode.Edge, "old settings default to edge caption");
        var screen = new Rect(0, 0, 2560, 1600);
        var right = new Rect(2488, 0, 72, 1600);
        var bottom = new Rect(0, 1528, 2560, 72);
        var buttons = new List<Rect> {
            new Rect(2488, 1150, 72, 450), new Rect(2488, 100, 72, 841),
            new Rect(2488, 0, 72, 110), new Rect(2488, 400, 72, 66)
        };
        var gap = TaskbarLayout.LargestGap(right, buttons);
        var anchor = new Rect(2488, 947, 72, 197);
        var label = TaskbarLayout.Caption(anchor, screen, 1.5, 180, false);
        Check(label == new Rect(2161, 1018, 315, 54), "single line fits left of the right taskbar");
        Check(!TaskbarLayout.ShowCaption(SideMode.Edge, anchor, label, new Point(2300, 1030), 1.5) &&
            !TaskbarLayout.ShowCaption(SideMode.Edge, anchor, label, new Point(2155, 1030), 1.5) &&
            TaskbarLayout.ShowCaption(SideMode.Edge, anchor, label, new Point(2100, 1030), 1.5),
            "pointer hides the label with a safety margin, moving away restores it");
        Check(TaskbarLayout.ShowCaption(SideMode.Hover, anchor, label, new Point(2524, 1045), 1.5) &&
            !TaskbarLayout.ShowCaption(SideMode.Hover, anchor, label, new Point(2524, 980), 1.5),
            "only the cover opens the hover label");
        Check(!TaskbarLayout.ShowCaption(SideMode.Inside, anchor, label, new Point(0, 0), 1.5),
            "inside mode has no popup");
        Check(TaskbarLayout.Caption(anchor, screen, 1.5, 900, true).Width == 540,
            "long labels have a fixed maximum width");
        foreach (SideMode mode in Enum.GetValues(typeof(SideMode)))
        {
            settings.SideDisplay = mode;
            Check(json.Deserialize<Settings>(json.Serialize(settings)).SideDisplay == mode,
                "serialized mode " + mode);
        }
        Check(gap == new Rect(2488, 941, 72, 209), "overlapping and unordered button bounds");
        Check(TaskbarLayout.Bounds(right, screen, 1.5, settings, gap) == new Rect(2488, 947, 72, 197),
            "right bar at 150 percent with padding");
        buttons.Add(new Rect(2488, 941, 72, 132));
        gap = TaskbarLayout.LargestGap(right, buttons);
        Check(TaskbarLayout.Bounds(right, screen, 1.5, settings, gap) == new Rect(2488, 1079, 72, 65),
            "more buttons shrink the lyric area");
        buttons.Add(new Rect(2488, 1073, 72, 77));
        Check(TaskbarLayout.Bounds(right, screen, 1.5, settings, TaskbarLayout.LargestGap(right, buttons)).IsEmpty,
            "a full taskbar never paints over a button");
        Check(TaskbarLayout.Bounds(new Rect(2558, 0, 72, 1600), screen, 1.5, settings, null).IsEmpty,
            "auto-hidden right bar");
        Check(TaskbarLayout.Bounds(new Rect(0, 1598, 2560, 72), screen, 1.5, settings, null).IsEmpty,
            "auto-hidden bottom bar");

        settings.AutoVertical = false;
        settings.VerticalInset = 100;
        settings.VerticalHeight = 240;
        settings = json.Deserialize<Settings>(json.Serialize(settings));
        Check(TaskbarLayout.Bounds(right, screen, 1.5, settings, Rect.Empty) == new Rect(2488, 1090, 72, 360),
            "saved manual placement from bottom");
        settings.FromTop = true;
        Check(TaskbarLayout.Bounds(right, screen, 1.5, settings, null) == new Rect(2488, 150, 72, 360),
            "manual placement from top");
        Check(TaskbarLayout.Bounds(bottom, screen, 1.5, settings, null) == new Rect(157, 1528, 405, 72),
            "original bottom settings remain independent");
        settings.Left = false;
        Check(TaskbarLayout.Bounds(bottom, screen, 1.5, settings, null) == new Rect(1998, 1528, 405, 72),
            "original alignment from right");
        settings.Width = 650;
        Check(TaskbarLayout.Bounds(new Rect(0, 1552, 1024, 48), screen, 1, settings, null).Width == 341,
            "original one-third bottom width limit");

        foreach (double scale in new[] { 1.0, 1.25, 1.5, 1.75, 2.0 })
        {
            var monitor = new Rect(-1920, -100, 1920, 1080);
            var bar = new Rect(-48 * scale, -100, 48 * scale, 1080);
            settings.VerticalInset = 4000;
            settings.VerticalHeight = 650;
            var bounds = TaskbarLayout.Bounds(bar, monitor, scale, settings, null);
            Check(!bounds.IsEmpty && bar.Contains(bounds), "negative coordinates and clamped placement at " + scale);
            var popup = TaskbarLayout.Caption(bounds, monitor, scale, 900, true);
            Check(monitor.Contains(popup) && !bar.IntersectsWith(popup), "caption clears the bar at " + scale);
        }
    }
}
