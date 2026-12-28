namespace DDS;

/// <summary>Geri yüklenecek kaydın bu ekrana ne kadar uyduğu.</summary>
public enum SourceKind { Exact, SameScreens, Nearest }

public static class LayoutEngine
{
    /// <summary>
    /// Şu anki ekranlar için en uygun kayıt:
    /// 1) bu ekran düzeninin kendi kaydı, 2) aynı monitörlerin başka yerleşimi,
    /// 3) hiç görülmemiş ekran: en çok benzeyen ekran düzeni (aynı monitör modeli, çözünürlük, en-boy oranı, ölçek, sayı).
    /// </summary>
    public static (Profile p, Snapshot s, SourceKind kind)? Choose(IEnumerable<Profile> all, string key, List<MonitorInfo> mons,
        string? previousKey = null)
    {
        var list = all.Where(p => p.Preferred is { Icons.Count: > 0 }).ToList();
        var exact = list.FirstOrDefault(p => p.Key == key);
        if (exact != null) return (exact, exact.Preferred!, SourceKind.Exact);
        var same = list.Where(p => ModelMatches(p, mons) > 0)
            .OrderByDescending(p => ModelMatches(p, mons))
            .ThenBy(p => Math.Abs(MonitorsOf(p).Count - mons.Count))
            .ThenByDescending(p => p.Pinned != null)
            .ThenByDescending(p => !string.IsNullOrWhiteSpace(p.Name))
            .ThenByDescending(p => Similarity(p, mons))
            .ThenByDescending(p => p.Preferred!.SavedUtc)
            .ThenBy(p => p.Key, StringComparer.Ordinal).FirstOrDefault();
        if (same != null) return (same, same.Preferred!, SourceKind.SameScreens);
        var near = list.OrderByDescending(p => p.Key == previousKey)
            .ThenByDescending(p => Similarity(p, mons))
            .ThenByDescending(p => p.Preferred!.SavedUtc)
            .ThenBy(p => p.Key, StringComparer.Ordinal).FirstOrDefault();
        return near == null ? null : (near, near.Preferred!, SourceKind.Nearest);
    }

    static List<MonitorRec> MonitorsOf(Profile p) =>
        p.Monitors.Count > 0 ? p.Monitors : StoreData.MonitorsFromKey(p.Key);

    static int ModelMatches(Profile p, List<MonitorInfo> mons) =>
        MonitorsOf(p).GroupBy(m => m.Model, StringComparer.OrdinalIgnoreCase)
            .Sum(g => Math.Min(g.Count(), mons.Count(m => SameModel(m.Model, g.Key))));

    static bool SameModel(string a, string b) =>
        a.Length > 0 && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>Kayıtlı ekran düzeninin şimdiki ekranlara benzerlik puanı (yüksek = daha benzer).</summary>
    public static double Similarity(Profile p, List<MonitorInfo> mons)
    {
        var src = (p.Monitors.Count > 0 ? p.Monitors : StoreData.MonitorsFromKey(p.Key)).ToList();
        double score = 0;
        foreach (var m in mons.OrderByDescending(m => m.Primary))
        {
            MonitorRec? best = null;
            double bs = double.MinValue;
            foreach (var r in src)
            {
                double sc = 0;
                if (SameModel(r.Model, m.Model)) sc += 100;
                if (r.W == m.Bounds.Width && r.H == m.Bounds.Height) sc += 40;
                else
                {
                    double ar1 = r.W / (double)Math.Max(1, r.H), ar2 = m.Bounds.Width / (double)Math.Max(1, m.Bounds.Height);
                    sc += 25 * Math.Max(0, 1 - Math.Abs(ar1 - ar2) * 4);
                    double a1 = (double)r.W * r.H, a2 = (double)m.Bounds.Width * m.Bounds.Height;
                    if (a1 > 0 && a2 > 0) sc += 15 * Math.Min(a1, a2) / Math.Max(a1, a2);
                }
                if (r.Dpi == m.Dpi) sc += 10;
                if (r.Primary == m.Primary) sc += 10;
                if (r.Internal != null && m.Internal != null && r.Internal == m.Internal) sc += 20;
                if (sc > bs) { bs = sc; best = r; }
            }
            if (best != null) { score += bs; src.Remove(best); }
        }
        int srcCount = p.Monitors.Count > 0 ? p.Monitors.Count : StoreData.MonitorsFromKey(p.Key).Count;
        score += srcCount == mons.Count ? 30 : -15 * Math.Abs(srcCount - mons.Count);
        if (p.Latest?.Source == "old") score -= 60;
        return score;
    }

    public static Profile Shape(List<MonitorInfo> mons, string key, string display) =>
        new() { Key = key, Display = display, Monitors = mons.Select(MonitorRec.From).ToList() };

    public static Snapshot Capture(List<IconPos> icons, List<MonitorInfo> mons, Size spacing, string source)
    {
        var s = new Snapshot { SavedUtc = DateTime.UtcNow, Source = source, SpacingW = spacing.Width, SpacingH = spacing.Height,
            Monitors = mons.Select(MonitorRec.From).ToList() };
        foreach (var i in icons)
        {
            var m = DisplayInfo.For(mons, i.X, i.Y);
            var w = m.Work;
            s.Icons.Add(new IconEntry
            {
                Key = i.Key, X = i.X, Y = i.Y, Mon = m.Model, Primary = m.Primary,
                RX = w.Width > 0 ? Math.Clamp((i.X - w.Left) / (double)w.Width, 0, 1) : 0,
                RY = w.Height > 0 ? Math.Clamp((i.Y - w.Top) / (double)w.Height, 0, 1) : 0,
            });
        }
        return s;
    }

    public static bool SameIcons(Snapshot a, Snapshot b)
    {
        if (a.Icons.Count != b.Icons.Count) return false;
        var d = new Dictionary<string, IconEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in a.Icons) d[e.Key] = e;
        foreach (var e in b.Icons)
            if (!d.TryGetValue(e.Key, out var o) || Math.Abs(o.X - e.X) > 3 || Math.Abs(o.Y - e.Y) > 3) return false;
        return true;
    }

    /// <summary>Two display setups that differ only in where the monitors sit relative to each other.</summary>
    public static bool SameScreens(Profile p, List<MonitorInfo> mons)
    {
        if (p.Monitors.Count != mons.Count) return false;
        var a = p.Monitors.Select(m => $"{m.Model}:{m.W}x{m.H}~{m.Dpi}{(m.Primary ? "P" : "")}").OrderBy(x => x);
        var b = mons.Select(m => $"{m.Model}:{m.Bounds.Width}x{m.Bounds.Height}~{m.Dpi}{(m.Primary ? "P" : "")}").OrderBy(x => x);
        return a.SequenceEqual(b);
    }

    /// <summary>
    /// Builds target positions for the current screens from a saved snapshot.
    /// Same monitor (same size and scale): exact pixel positions, only shifted if the monitor moved.
    /// Different monitor: every icon keeps its distance in grid cells from the nearest edges
    /// (an icon 2 columns from the right edge stays 2 columns from the right edge), so groups stay
    /// together instead of being stretched across a bigger screen.
    /// </summary>
    public static List<IconPos> Build(Profile src, Snapshot snap, List<MonitorInfo> mons, Size targetSpacing, out bool exact)
    {
        exact = true;
        var result = new List<IconPos>();
        if (mons.Count == 0) return result;
        var primary = mons.FirstOrDefault(m => m.Primary) ?? mons[0];
        var srcMons = snap.Monitors is { Count: > 0 } saved ? saved : MonitorsOf(src);
        var assignments = AssignMonitors(srcMons, mons, primary);
        var targetUse = assignments.Values.GroupBy(m => m.Device).ToDictionary(g => g.Key, g => g.Count());
        var srcSpacing = SpacingOf(snap, srcMons);
        int tw = Math.Max(20, targetSpacing.Width), th = Math.Max(20, targetSpacing.Height);
        var used = new Dictionary<string, HashSet<(int, int)>>();
        var pending = new List<(IconEntry e, MonitorRec? sm, MonitorInfo tm)>();

        foreach (var e in snap.Icons)
        {
            var sm = SourceMonitor(srcMons, e);
            var tm = sm != null ? assignments[sm] : mons.FirstOrDefault(m => m.Model == e.Mon) ?? primary;
            if (sm != null && targetUse[tm.Device] == 1 && SameModel(sm.Model, tm.Model)
                && sm.W == tm.Bounds.Width && sm.H == tm.Bounds.Height && sm.Dpi == tm.Dpi
                && sm.Work.Size == tm.Work.Size && srcSpacing == targetSpacing)
            {
                int x = e.X - sm.Work.Left + tm.Work.Left, y = e.Y - sm.Work.Top + tm.Work.Top;
                var cell = ((x - tm.Work.Left + tw / 2) / tw, (y - tm.Work.Top + th / 2) / th);
                if (!used.TryGetValue(tm.Device, out var set)) used[tm.Device] = set = new();
                if (tm.Work.Contains(x, y) && set.Add(cell))
                    result.Add(new IconPos(e.Key, x, y));
                else pending.Add((e, sm, tm));
            }
            else pending.Add((e, sm, tm));
        }

        if (pending.Count > 0) exact = false;

        // Grid cell of every pending icon on its source monitor.
        var cells = new List<(IconEntry e, MonitorRec? sm, MonitorInfo tm, int sc, int sr, int sCols, int sRows)>();
        foreach (var (e, sm, tm) in pending)
        {
            if (sm == null) { cells.Add((e, null, tm, -1, -1, 0, 0)); continue; }
            var sWork = sm.Work;
            int sw = Math.Max(20, srcSpacing.Width), sh = Math.Max(20, srcSpacing.Height);
            int sCols = Math.Max(1, sWork.Width / sw), sRows = Math.Max(1, sWork.Height / sh);
            int sc = Math.Clamp((e.X - sWork.Left + sw / 2) / sw, 0, sCols);
            int sr = Math.Clamp((e.Y - sWork.Top + sh / 2) / sh, 0, sRows);
            cells.Add((e, sm, tm, sc, sr, sCols, sRows));
        }

        // Every source monitor is cut once vertically and once horizontally, along the line that splits
        // the fewest icon groups (an empty gap if there is one), as close to the middle as possible.
        // Everything left of the cut keeps its distance from the left edge, everything right of it its
        // distance from the right edge (same for top/bottom). Whole rows and columns therefore stay aligned,
        // groups are never torn apart, and a bigger screen only gets extra empty space along the cuts.
        foreach (var group in cells.GroupBy(c => (c.sm, c.tm))
            .OrderByDescending(g => g.Key.sm?.Model == g.Key.tm.Model)
            .ThenByDescending(g => g.Key.sm?.Primary == true))
        {
            var (sm, tm) = group.Key;
            var tWork = tm.Work;
            int cols = Math.Max(1, tWork.Width / tw), rows = Math.Max(1, tWork.Height / th);
            var first = group.First();
            var colMap = AxisMap(group.Select(c => (c.sc, c.sr)), Math.Max(first.sCols, group.Max(c => c.sc) + 1), cols);
            var rowMap = AxisMap(group.Select(c => (c.sr, c.sc)), Math.Max(first.sRows, group.Max(c => c.sr) + 1), rows);
            var points = group.OrderBy(c => c.sr).ThenBy(c => c.sc).ThenBy(c => c.e.Key, StringComparer.OrdinalIgnoreCase)
                .Select(c => (c.e.Key,
                    Col: sm != null ? colMap[c.sc] : (int)Math.Round(Math.Clamp(c.e.RX, 0, 1) * (cols - 1)),
                    Row: sm != null ? rowMap[c.sr] : (int)Math.Round(Math.Clamp(c.e.RY, 0, 1) * (rows - 1))))
                .ToList();
            if (!used.TryGetValue(tm.Device, out var set)) used[tm.Device] = set = new HashSet<(int, int)>();
            if (FindOffset(set, points, cols, rows) is { } whole)
                Place(points, whole);
            else
            {
                foreach (var block in ConnectedBlocks(points))
                    Place(block, FindOffset(set, block, cols, rows) ?? Point.Empty);
            }

            void Place(List<(string Key, int Col, int Row)> block, Point offset)
            {
                foreach (var p in block)
                {
                    var (col, row) = NearestFree(set, p.Col + offset.X, p.Row + offset.Y, cols, rows);
                    if (!set.Add((col, row))) continue; // the target screen has no free cell
                    result.Add(new IconPos(p.Key, tWork.Left + col * tw, tWork.Top + row * th));
                }
            }
        }
        return result;
    }

    static int[] AxisMap(IEnumerable<(int a, int b)> cells, int from, int to)
    {
        var axes = Enumerable.Range(0, from).ToList();
        if (from <= to)
        {
            int split = Split(cells, from);
            return axes.Select(i => i <= split ? i : i + to - from).ToArray();
        }

        var occupied = cells.Select(c => c.a).ToHashSet();
        // Remove empty rows or columns before compressing any part of the occupied shape.
        double center = (from - 1) / 2.0;
        var removed = axes.Where(i => !occupied.Contains(i)).OrderBy(i => Math.Abs(i - center))
            .Take(from - to).ToHashSet();
        int count = from - removed.Count, index = 0;
        return axes.Select(i => removed.Contains(i) ? 0 : (int)Math.Round(index++ * (to - 1.0) / Math.Max(1, count - 1))).ToArray();
    }

    static IEnumerable<List<(string Key, int Col, int Row)>> ConnectedBlocks(List<(string Key, int Col, int Row)> shape)
    {
        var cells = shape.ToLookup(p => (p.Col, p.Row));
        var remaining = cells.Select(g => g.Key).ToHashSet();
        foreach (var origin in cells.Select(g => g.Key))
        {
            if (!remaining.Remove(origin)) continue;
            var block = new List<(string Key, int Col, int Row)>();
            var queue = new Queue<(int Col, int Row)>();
            queue.Enqueue(origin);
            while (queue.TryDequeue(out var cell))
            {
                block.AddRange(cells[cell]);
                for (int dc = -1; dc <= 1; dc++)
                for (int dr = -1; dr <= 1; dr++)
                {
                    var adjacent = (cell.Col + dc, cell.Row + dr);
                    if (remaining.Remove(adjacent)) queue.Enqueue(adjacent);
                }
            }
            yield return block;
        }
    }

    static Point? FindOffset(HashSet<(int, int)> used, List<(string Key, int Col, int Row)> shape, int cols, int rows)
    {
        if (!shape.Any(p => used.Contains((p.Col, p.Row)))) return Point.Empty;
        int left = -shape.Min(p => p.Col), right = cols - 1 - shape.Max(p => p.Col);
        int top = -shape.Min(p => p.Row), bottom = rows - 1 - shape.Max(p => p.Row);
        Point best = Point.Empty;
        int distance = int.MaxValue;
        for (int dx = left; dx <= right; dx++)
        for (int dy = top; dy <= bottom; dy++)
        {
            int d = dx * dx + dy * dy;
            if (d < distance && shape.All(p => !used.Contains((p.Col + dx, p.Row + dy))))
            {
                best = new Point(dx, dy);
                distance = d;
            }
        }
        return distance == int.MaxValue ? null : best;
    }

    /// <summary>
    /// Best cut along one axis: cells at index &lt;= result stick to the start edge, the rest to the end edge.
    /// <paramref name="occ"/> holds (index on this axis, index on the other axis).
    /// </summary>
    internal static int Split(IEnumerable<(int a, int b)> occ, int n)
    {
        if (n <= 1) return n - 1;
        var set = new HashSet<(int, int)>(occ);
        int best = n - 1;
        double bestScore = double.MaxValue, mid = (n - 1) / 2.0;
        for (int k = 0; k <= n - 2; k++)
        {
            int bridges = set.Count(o => o.Item1 == k && (set.Contains((k + 1, o.Item2))
                || set.Contains((k + 1, o.Item2 - 1)) || set.Contains((k + 1, o.Item2 + 1))));
            double score = bridges * 1000 + Math.Abs(k + 0.5 - mid);
            if (score <= bestScore) { bestScore = score; best = k; }
        }
        return best;
    }

    /// <summary>
    /// Like <see cref="Build"/>, and icons that are on the desktop now but missing from that record
    /// (added later, e.g. on the other screen) are placed where the newest other record that knows them puts them.
    /// </summary>
    public static List<IconPos> BuildAll(IEnumerable<Profile> all, Profile src, Snapshot snap, List<MonitorInfo> mons,
        Size spacing, IReadOnlyList<IconPos> present, out bool exact)
    {
        var presentKeys = present.Select(i => i.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var result = Build(src, snap, mons, spacing, out exact).Where(i => presentKeys.Contains(i.Key)).ToList();
        if (mons.Count == 0) return result;
        var have = new HashSet<string>(result.Select(r => r.Key), StringComparer.OrdinalIgnoreCase);
        var missing = presentKeys.Where(k => !have.Contains(k)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (missing.Count == 0) return result;
        int tw = Math.Max(20, spacing.Width), th = Math.Max(20, spacing.Height);
        var hints = new Dictionary<string, IconPos>(StringComparer.OrdinalIgnoreCase);
        var profiles = all.Where(p => p.Preferred != null)
            .OrderByDescending(p => p.Key == src.Key).ThenByDescending(p => ModelMatches(p, mons))
            .ThenByDescending(p => p.Pinned != null).ThenByDescending(p => p.Preferred!.SavedUtc)
            .ThenBy(p => p.Key, StringComparer.Ordinal);
        foreach (var p in profiles)
        {
            foreach (var record in p.History.Where(h => h != snap && h.Source != "old")
                .OrderByDescending(h => h.Source == "pinned"))
            {
                if (!record.Icons.Any(i => missing.Contains(i.Key) && !hints.ContainsKey(i.Key))) continue;
                foreach (var t in Build(p, record, mons, spacing, out _).Where(t => missing.Contains(t.Key)))
                    hints.TryAdd(t.Key, t);
                if (hints.Count == missing.Count) break;
            }
            if (hints.Count == missing.Count) break;
        }
        var used = new Dictionary<string, HashSet<(int, int)>>();
        foreach (var icon in result)
        {
            var m = DisplayInfo.For(mons, icon.X, icon.Y);
            Mark(used, m, (icon.X - m.Work.Left + tw / 2) / tw, (icon.Y - m.Work.Top + th / 2) / th);
        }
        foreach (var icon in present.Where(i => missing.Contains(i.Key)).OrderByDescending(i => hints.ContainsKey(i.Key))
            .ThenBy(i => i.Y).ThenBy(i => i.X).ThenBy(i => i.Key, StringComparer.OrdinalIgnoreCase))
        {
            var position = hints.GetValueOrDefault(icon.Key) ?? icon;
            var m = DisplayInfo.For(mons, position.X, position.Y);
            var work = m.Work;
            if (!used.TryGetValue(m.Device, out var set)) used[m.Device] = set = new HashSet<(int, int)>();
            int cols = Math.Max(1, work.Width / tw), rows = Math.Max(1, work.Height / th);
            int c = Math.Clamp((position.X - work.Left + tw / 2) / tw, 0, cols - 1);
            int r = Math.Clamp((position.Y - work.Top + th / 2) / th, 0, rows - 1);
            if (work.Contains(position.X, position.Y) && set.Add((c, r)))
            {
                result.Add(position);
                continue;
            }
            (c, r) = NearestFree(set, c, r, cols, rows);
            if (set.Add((c, r))) result.Add(new IconPos(icon.Key, work.Left + c * tw, work.Top + r * th));
        }
        return result;
    }

    static void Mark(Dictionary<string, HashSet<(int, int)>> used, MonitorInfo m, int c, int r)
    {
        if (!used.TryGetValue(m.Device, out var set)) used[m.Device] = set = new HashSet<(int, int)>();
        set.Add((c, r));
    }

    static MonitorRec? SourceMonitor(List<MonitorRec> srcMons, IconEntry e)
    {
        foreach (var m in srcMons) if (m.Bounds.Contains(e.X, e.Y)) return m;
        return srcMons.FirstOrDefault(m => m.Model == e.Mon && m.Primary == e.Primary)
               ?? srcMons.FirstOrDefault(m => m.Model == e.Mon)
               ?? srcMons.FirstOrDefault(m => m.Primary == e.Primary);
    }

    static Dictionary<MonitorRec, MonitorInfo> AssignMonitors(List<MonitorRec> source, List<MonitorInfo> target, MonitorInfo primary)
    {
        var result = new Dictionary<MonitorRec, MonitorInfo>();
        var available = target.ToList();
        var ordered = source.OrderByDescending(m => m.Primary).ToList();
        foreach (var old in ordered)
        {
            var match = available.Where(m => SameModel(m.Model, old.Model))
                .OrderByDescending(m => m.Primary == old.Primary)
                .ThenBy(m => Math.Abs((long)m.Bounds.X - old.X) + Math.Abs((long)m.Bounds.Y - old.Y))
                .FirstOrDefault();
            if (match == null) continue;
            result[old] = match;
            available.Remove(match);
        }
        foreach (var old in ordered.Where(m => !result.ContainsKey(m)))
        {
            var next = available.FirstOrDefault(m => m.Primary == old.Primary) ?? available.FirstOrDefault() ?? primary;
            result[old] = next;
            available.Remove(next);
        }
        return result;
    }

    /// <summary>Grid spacing of a snapshot: stored value, otherwise measured from the icon positions.</summary>
    static Size SpacingOf(Snapshot s, List<MonitorRec> mons)
    {
        if (s.SpacingW > 10 && s.SpacingH > 10) return new Size(s.SpacingW, s.SpacingH);
        int dpi = mons.FirstOrDefault(m => m.Primary)?.Dpi ?? 96;
        int gx = MinGap(s.Icons.Select(i => i.X)), gy = MinGap(s.Icons.Select(i => i.Y));
        return new Size(gx > 0 ? gx : (int)Math.Round(76 * dpi / 96.0), gy > 0 ? gy : (int)Math.Round(98 * dpi / 96.0));
    }

    static int MinGap(IEnumerable<int> values)
    {
        var v = values.Distinct().OrderBy(x => x).ToList();
        int best = 0;
        for (int i = 1; i < v.Count; i++)
        {
            int g = v[i] - v[i - 1];
            if (g >= 30 && g <= 400 && (best == 0 || g < best)) best = g;
        }
        return best;
    }

    static (int, int) NearestFree(HashSet<(int, int)> used, int c, int r, int cols, int rows)
    {
        if (!used.Contains((c, r))) return (c, r);
        int maxR = Math.Max(cols, rows);
        for (int rad = 1; rad <= maxR; rad++)
        {
            (int, int)? best = null;
            int bestD = int.MaxValue;
            for (int dc = -rad; dc <= rad; dc++)
            for (int dr = -rad; dr <= rad; dr++)
            {
                if (Math.Max(Math.Abs(dc), Math.Abs(dr)) != rad) continue;
                int nc = c + dc, nr = r + dr;
                if (nc < 0 || nr < 0 || nc >= cols || nr >= rows || used.Contains((nc, nr))) continue;
                int d = dc * dc * 2 + dr * dr; // prefer staying in the same column
                if (d < bestD) { bestD = d; best = (nc, nr); }
            }
            if (best != null) return best.Value;
        }
        return (c, r);
    }

    /// <summary>Number of icons in <paramref name="current"/> that are not where <paramref name="target"/> wants them.</summary>
    public static int Mismatches(List<IconPos> target, List<IconPos> current, Size spacing)
    {
        var cur = new Dictionary<string, IconPos>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in current) cur[c.Key] = c;
        int tolX = Math.Max(8, spacing.Width / 3), tolY = Math.Max(8, spacing.Height / 3), bad = 0;
        foreach (var t in target)
            if (cur.TryGetValue(t.Key, out var c) && (Math.Abs(c.X - t.X) > tolX || Math.Abs(c.Y - t.Y) > tolY))
                bad++;
        return bad;
    }

    /// <summary>
    /// True when the change from <paramref name="a"/> to <paramref name="b"/> looks like Windows reshuffling
    /// the desktop (many icons moved by different amounts) rather than the user dragging a selection.
    /// </summary>
    public static bool LooksLikeReshuffle(Dictionary<string, Point> a, Dictionary<string, Point> b)
    {
        var deltas = new List<Point>();
        foreach (var kv in b)
            if (a.TryGetValue(kv.Key, out var p) && (Math.Abs(p.X - kv.Value.X) > 3 || Math.Abs(p.Y - kv.Value.Y) > 3))
                deltas.Add(new Point(kv.Value.X - p.X, kv.Value.Y - p.Y));
        if (deltas.Count < 3) return false;
        var d0 = deltas[0];
        int different = deltas.Count(d => Math.Abs(d.X - d0.X) > 3 || Math.Abs(d.Y - d0.Y) > 3);
        return different >= 2;
    }
}
