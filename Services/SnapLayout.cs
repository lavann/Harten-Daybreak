using System;
using System.Collections.Generic;

namespace Daybreak;

internal enum SnapZone
{
    Left, Right, Top, Bottom, TopLeft, TopRight, BottomLeft, BottomRight,
    FirstThird, MiddleThird, LastThird, LeftTwoThirds, RightTwoThirds, Centre, Fill
}

// Absolute physical pixels. Right and bottom are exclusive, even on displays
// to the left of or above the primary monitor.
internal static class SnapLayout
{
    private static bool Usable(WorkspaceBounds rect) => rect.Width > 0 && rect.Height > 0 &&
        (long)rect.Left + rect.Width <= int.MaxValue && (long)rect.Top + rect.Height <= int.MaxValue;

    private static void Require(WorkspaceBounds rect, string parameter)
    {
        if (!Usable(rect)) throw new ArgumentOutOfRangeException(parameter, "A non-empty screen rectangle is required.");
    }

    internal static WorkspaceBounds Target(WorkspaceBounds area, SnapZone zone)
    {
        Require(area, nameof(area));
        // Map both sides of each partition with the same rounding as workspace
        // restore. Adjacent zones meet exactly, including odd work-area sizes.
        WorkspaceBounds Partition(int left, int top, int width, int height, int units = 2)
        {
            var x = WorkspaceLayout.MapAxis(left, width, 0, units, area.Left, area.Width);
            var y = WorkspaceLayout.MapAxis(top, height, 0, units, area.Top, area.Height);
            return new(x.Start, y.Start, x.Size, y.Size);
        }

        return zone switch
        {
            SnapZone.Left => Partition(0, 0, 1, 2),
            SnapZone.Right => Partition(1, 0, 1, 2),
            SnapZone.Top => Partition(0, 0, 2, 1),
            SnapZone.Bottom => Partition(0, 1, 2, 1),
            SnapZone.TopLeft => Partition(0, 0, 1, 1),
            SnapZone.TopRight => Partition(1, 0, 1, 1),
            SnapZone.BottomLeft => Partition(0, 1, 1, 1),
            SnapZone.BottomRight => Partition(1, 1, 1, 1),
            SnapZone.FirstThird => Partition(0, 0, 1, 3, 3),
            SnapZone.MiddleThird => Partition(1, 0, 1, 3, 3),
            SnapZone.LastThird => Partition(2, 0, 1, 3, 3),
            SnapZone.LeftTwoThirds => Partition(0, 0, 2, 3, 3),
            SnapZone.RightTwoThirds => Partition(1, 0, 2, 3, 3),
            SnapZone.Centre => Centre(area),
            SnapZone.Fill => area,
            _ => throw new ArgumentOutOfRangeException(nameof(zone))
        };
    }

    private static WorkspaceBounds Centre(WorkspaceBounds area)
    {
        int width = (int)((area.Width * 3L + 2) / 4);
        int height = (int)((area.Height * 3L + 2) / 4);
        return new(area.Left + (area.Width - width) / 2, area.Top + (area.Height - height) / 2, width, height);
    }

    internal static WorkspaceBounds Move(WorkspaceBounds bounds, WorkspaceBounds sourceArea, WorkspaceBounds destinationArea)
    {
        Require(bounds, nameof(bounds));
        Require(sourceArea, nameof(sourceArea));
        Require(destinationArea, nameof(destinationArea));
        var x = WorkspaceLayout.MapAxis(bounds.Left, bounds.Width, sourceArea.Left, sourceArea.Width,
            destinationArea.Left, destinationArea.Width);
        var y = WorkspaceLayout.MapAxis(bounds.Top, bounds.Height, sourceArea.Top, sourceArea.Height,
            destinationArea.Top, destinationArea.Height);
        return new(x.Start, y.Start, x.Size, y.Size);
    }

    internal static WorkspaceBounds Fit(WorkspaceBounds bounds, WorkspaceBounds area)
    {
        Require(bounds, nameof(bounds));
        Require(area, nameof(area));
        int width = Math.Min(bounds.Width, area.Width), height = Math.Min(bounds.Height, area.Height);
        return new(Math.Clamp(bounds.Left, area.Left, area.Right - width),
            Math.Clamp(bounds.Top, area.Top, area.Bottom - height), width, height);
    }

    internal static WorkspaceScreen Current(WorkspaceBounds bounds, IReadOnlyList<WorkspaceScreen> screens)
    {
        Require(bounds, nameof(bounds));
        ArgumentNullException.ThrowIfNull(screens);
        WorkspaceScreen? best = null;
        long largest = -1;
        foreach (var screen in screens)
        {
            if (screen == null || !Usable(screen.Area)) continue;
            var area = screen.Area;
            long w = Math.Max(0L, (long)Math.Min(bounds.Right, area.Right) - Math.Max(bounds.Left, area.Left));
            long h = Math.Max(0L, (long)Math.Min(bounds.Bottom, area.Bottom) - Math.Max(bounds.Top, area.Top));
            long overlap = w * h;
            // On an exact tie, including after unplugging a display, prefer
            // the primary monitor and otherwise preserve enumeration order.
            if (overlap > largest || (overlap == largest && screen.Primary && best?.Primary != true))
            {
                best = screen;
                largest = overlap;
            }
        }
        return best ?? throw new InvalidOperationException("No usable display work area is available.");
    }

    internal static SnapZone? Edge(WorkspaceBounds area, int x, int y, int threshold, bool sidesOnly = false)
    {
        Require(area, nameof(area));
        if (threshold <= 0) throw new ArgumentOutOfRangeException(nameof(threshold));
        if (x < area.Left || y < area.Top || x >= area.Right || y >= area.Bottom) return null;
        // Prefer the nearest edge if the threshold spans a whole dimension.
        int Side(int near, int far) => Math.Min(near, far) >= threshold ? 0 : near <= far ? -1 : 1;
        if (sidesOnly)
            return Side(x - area.Left, area.Right - 1 - x) switch
            {
                -1 => SnapZone.Left, 1 => SnapZone.Right, _ => null
            };
        return (Side(x - area.Left, area.Right - 1 - x), Side(y - area.Top, area.Bottom - 1 - y)) switch
        {
            (-1, -1) => SnapZone.TopLeft,
            (1, -1) => SnapZone.TopRight,
            (-1, 1) => SnapZone.BottomLeft,
            (1, 1) => SnapZone.BottomRight,
            (-1, 0) => SnapZone.Left,
            (1, 0) => SnapZone.Right,
            (0, -1) => SnapZone.Fill,
            (0, 1) => SnapZone.Bottom,
            _ => null
        };
    }
}
