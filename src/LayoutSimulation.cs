namespace DDS;

public static class LayoutSimulation
{
    public const string Home = "XMI27B2";
    public const string Office = "CMT27B1";
    public const string Laptop = "EDO4245";

    public static List<MonitorInfo> Preset(string primary, string? secondary = null)
    {
        var first = Monitor(primary, 0, true);
        return secondary == null ? new() { first } : new() { first, Monitor(secondary, first.Bounds.Width, false) };
    }

    static MonitorInfo Monitor(string model, int x, bool primary) => model switch
    {
        Home => Create(model, 2560, 1440, 96, x, primary),
        Office => Create(model, 1920, 1080, 96, x, primary),
        Laptop => Create(model, 2560, 1600, 168, x, primary, true),
        _ => throw new ArgumentOutOfRangeException(nameof(model)),
    };

    public static MonitorInfo Create(string model, int width, int height, int dpi, int x = 0, bool primary = true,
        bool internalScreen = false)
    {
        var bounds = new Rectangle(x, 0, width, height);
        var work = new Rectangle(x, 0, width, height - (primary ? 48 * dpi / 96 : 0));
        return new MonitorInfo(model, model, bounds, work, primary, dpi, internalScreen);
    }

    public static Size Grid(List<MonitorInfo> monitors)
    {
        int dpi = (monitors.FirstOrDefault(m => m.Primary) ?? monitors[0]).Dpi;
        return new Size(80 * dpi / 96, 100 * dpi / 96);
    }

    public static List<IconPos> Preview(StoreData store, Profile source, Snapshot snapshot, List<MonitorInfo> target,
        Size spacing, IReadOnlyList<IconPos> icons, bool preferTarget = true)
    {
        var key = DisplayInfo.KeyOf(target);
        if (preferTarget && LayoutEngine.Choose(store.Displays.Values, key, target) is { } saved
            && saved.kind != SourceKind.Nearest)
            return LayoutEngine.BuildAll(store.Displays.Values, saved.p, saved.s, target, spacing, icons, out _);
        return LayoutEngine.BuildAll(store.Displays.Values, source, snapshot, target, spacing, icons, out _);
    }

    public static bool Place(List<IconPos> icons, string key, Point point, List<MonitorInfo> monitors, Size spacing)
    {
        var monitor = monitors.FirstOrDefault(m => m.Work.Contains(point));
        int index = icons.FindIndex(i => StringComparer.OrdinalIgnoreCase.Equals(i.Key, key));
        if (monitor == null || index < 0) return false;
        var work = monitor.Work;
        Point Cell(Point p) => new(
            Math.Clamp((p.X - work.Left + spacing.Width / 2) / spacing.Width, 0, Math.Max(0, work.Width / spacing.Width - 1)),
            Math.Clamp((p.Y - work.Top + spacing.Height / 2) / spacing.Height, 0, Math.Max(0, work.Height / spacing.Height - 1)));
        var cell = new Point(
            Math.Min((point.X - work.Left) / spacing.Width, Math.Max(0, work.Width / spacing.Width - 1)),
            Math.Min((point.Y - work.Top) / spacing.Height, Math.Max(0, work.Height / spacing.Height - 1)));
        var current = icons[index];
        int occupied = icons.FindIndex(i => work.Contains(i.X, i.Y) && Cell(new Point(i.X, i.Y)) == cell);
        if (occupied == index) return false;
        if (occupied >= 0)
            icons[occupied] = icons[occupied] with { X = current.X, Y = current.Y };
        icons[index] = current with { X = work.Left + cell.X * spacing.Width, Y = work.Top + cell.Y * spacing.Height };
        return true;
    }
}
