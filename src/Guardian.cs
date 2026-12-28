using Microsoft.Win32;
using WinTimer = System.Windows.Forms.Timer;

namespace DDS;

/// <summary>
/// Watches the desktop. Saves the layout of every display setup separately (with history) and
/// restores it when the display, resolution or scaling changes, after sleep or when Explorer restarts.
///
/// Key rule: only arrangements that come from the user are ever saved. Right after a display change
/// the desktop is "untrusted" (Windows may have shuffled it, or it was adapted from another screen),
/// so nothing is saved until an exact restore has been verified or the user moves icons by hand.
/// All work runs on the UI thread (shell COM objects need an STA thread).
/// </summary>
public sealed class Guardian : IDisposable
{
    const int QuarantineSec = 90;

    readonly StoreData store;
    readonly Settings settings;
    readonly WinTimer tick = new() { Interval = 1500 };
    readonly WinTimer restoreTimer = new();
    readonly WinTimer autoSaveTimer = new() { Interval = 30 * 60 * 1000 };

    bool initialized;
    bool trusted;                     // the desktop as it is now is a real user arrangement
    List<IconPos>? lastTrusted;       // last reading taken while trusted
    string lastTrustedKey = "";
    List<MonitorInfo> lastTrustedMons = new();
    Size lastTrustedSpacing;
    DateTime quarantineUntil = DateTime.MinValue;

    string lastKey = "";
    IntPtr lastViewHwnd;
    Size lastViewSpacing;
    Dictionary<string, Point>? baseline;
    Dictionary<string, Point>? candidate;
    DateTime suppressUntil = DateTime.MinValue;
    int restoreStep = -1;
    int restoreErrors;
    List<IconPos>? target;
    Profile? requestedProfile;
    Snapshot? requestedSnapshot;
    bool undoRequested;
    bool targetExact, targetManual;
    string? forcedSnapId;

    public event Action<string, object[]>? Log;
    public event Action? Changed;
    /// <summary>Windows'un "Simgeleri otomatik düzenle" ayarı açıldı (oturum başına bir kez bildirilir).</summary>
    public event Action? AutoArrangeDetected;

    // 1.2.0: masaüstü görünüm ayarları ve uyarlanır tarama hızı
    public bool AutoArrangeOn { get; private set; }
    public bool SnapToGridOn { get; private set; }
    bool autoArrangeReported;
    int flagTicks;
    DateTime lastActivity = DateTime.Now;
    const int FastMs = 1500, IdleMs = 3000;
    /// <summary>Son geri yüklemede kullanılan kaydın türü ve adı (durum satırı için).</summary>
    public SourceKind? LastSourceKind { get; private set; }

    public int IconCount { get; private set; }
    public DateTime? LastSave { get; private set; }
    public DateTime? LastRestore { get; private set; }
    public List<MonitorInfo> Monitors { get; private set; } = new();
    public string CurrentKey => lastKey;
    public bool Busy => restoreStep >= 0;
    public bool Trusted => trusted;
    public bool CanUndo => store.UndoLayout?.Latest is { Icons.Count: > 0 } && !Busy;

    public Guardian(StoreData store, Settings settings)
    {
        this.store = store;
        this.settings = settings;
        tick.Tick += (_, _) => OnTick();
        restoreTimer.Tick += (_, _) => OnRestoreStep();
        autoSaveTimer.Tick += (_, _) => AutoSave();
        var latest = store.LatestUtc;
        if (latest > DateTime.MinValue) LastSave = latest.ToLocalTime();
    }

    public void Start()
    {
        Monitors = DisplayInfo.GetMonitors();
        lastKey = DisplayInfo.KeyOf(Monitors);
        SystemEvents.DisplaySettingsChanging += OnSystemDisplayChanging;
        SystemEvents.DisplaySettingsChanged += OnSystemDisplayChanged;
        SystemEvents.PowerModeChanged += OnPower;
        Emit("log_started", Friendly());
        if (Storage.Migrated > 0) Emit("log_migrated", Storage.Migrated);
        tick.Start();
        autoSaveTimer.Start();
        OnTick();
    }

    string Friendly() => DisplayInfo.Friendly(Monitors, Lang.T("primary"));
    string FriendlyOf(List<MonitorInfo> mons) => DisplayInfo.Friendly(mons, Lang.T("primary"));

    void Emit(string key, params object[] args) => Log?.Invoke(key, args);

    bool InQuarantine => DateTime.Now < quarantineUntil;
    void Quarantine(int sec = QuarantineSec)
    {
        var until = DateTime.Now.AddSeconds(sec);
        if (until > quarantineUntil) quarantineUntil = until;
    }

    void OnSystemDisplayChanging(object? s, EventArgs e)
    {
        Touch();
        Quarantine();
        PreserveBeforeChange();
        trusted = false;
        if (initialized && settings.Protect) ScheduleRestore(2500);
    }

    void OnSystemDisplayChanged(object? s, EventArgs e)
    {
        DisplayKind.Invalidate();
        Touch();
        // Even if the setup ends up the same (a short flicker of resolution), Windows may shuffle the icons.
        Quarantine();
        RestoreAfterDisplaySignal();
    }

    void OnPower(object? s, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume)
        {
            DisplayKind.Invalidate();
            Touch();
            Quarantine();
            Emit("log_resume");
            RestoreAfterDisplaySignal();
        }
        else if (e.Mode == PowerModes.Suspend) SaveBeforeShutdown("sleep", "log_sleep");
    }

    void RestoreAfterDisplaySignal()
    {
        if (CheckDisplay() || !initialized || !settings.Protect) return;
        PreserveBeforeChange();
        trusted = false;
        ScheduleRestore(2500);
    }

    bool CheckDisplay()
    {
        var mons = DisplayInfo.GetMonitors();
        var key = DisplayInfo.KeyOf(mons);
        if (mons.Count == 0 || (key == lastKey && mons.Select(m => m.Work).SequenceEqual(Monitors.Select(m => m.Work))))
            return false;
        PreserveBeforeChange();
        Monitors = mons;
        lastKey = key;
        trusted = false;
        Touch();
        Quarantine();
        Emit("log_changed", Friendly());
        Changed?.Invoke();
        if (initialized && settings.Protect) ScheduleRestore(2500);
        else if (Busy) { restoreTimer.Stop(); restoreStep = -1; }
        return true;
    }

    /// <summary>Bir şey oldu: birkaç dakika hızlı taramaya geç.</summary>
    void Touch()
    {
        lastActivity = DateTime.Now;
        if (tick.Interval != FastMs) tick.Interval = FastMs;
    }

    /// <summary>
    /// Düşük kaynak kullanımı: masaüstünde 3 dakikadır hiçbir şey değişmediyse tarama 3 saniyeye iner;
    /// ekran değişimi, uyanma, Explorer yeniden başlaması ya da simge hareketi anında hızlı taramaya döner.
    /// </summary>
    void AdaptTick()
    {
        bool fast = Busy || InQuarantine || (DateTime.Now - lastActivity).TotalMinutes < 3;
        int want = fast ? FastMs : IdleMs;
        if (tick.Interval != want) tick.Interval = want;
    }

    /// <summary>Windows'un "otomatik düzenle / kılavuza hizala" ayarlarını yaklaşık dakikada bir okur.</summary>
    void CheckFlags(bool force = false)
    {
        if (!force && ++flagTicks < 30) return;
        flagTicks = 0;
        try
        {
            var (auto, snap) = DesktopIcons.ReadFlags();
            if (auto == AutoArrangeOn && snap == SnapToGridOn) return;
            AutoArrangeOn = auto;
            SnapToGridOn = snap;
            if (auto && !autoArrangeReported)
            {
                autoArrangeReported = true;
                Emit("log_autoarr_on");
                AutoArrangeDetected?.Invoke();
            }
            Changed?.Invoke();
        }
        catch { }
    }

    /// <summary>Kullanıcı "Kapat" dedi: otomatik düzenle / kılavuza hizala kapatılır.</summary>
    public void TurnOffArrangeFlags()
    {
        try
        {
            DesktopIcons.TurnOff(AutoArrangeOn, SnapToGridOn);
            Emit("log_autoarr_off");
        }
        catch (Exception ex) { Emit("log_err", ex.Message); }
        CheckFlags(force: true);
        Changed?.Invoke();
    }

    /// <summary>
    /// Explorer yeniden başladı (çökme, güncelleme, oturum): MainForm "TaskbarCreated" yayınını alınca çağırır.
    /// Masaüstü penceresinin değişmesini beklemeden düzeni geri getirir.
    /// </summary>
    public void ExplorerRestarted()
    {
        Touch();
        Quarantine();
        if (!initialized || !settings.Protect) return;
        PreserveBeforeChange();
        Emit("log_explorer");
        ScheduleRestore(3000);
    }

    void OnTick()
    {
        AdaptTick();
        CheckDisplay();
        if (Busy || DateTime.Now < suppressUntil) return;

        List<IconPos> cur;
        try { cur = DesktopIcons.Read(); }
        catch { return; }
        if (cur.Count == 0) return; // desktop not ready yet (sign-in) or empty

        if (!initialized) { Initialize(cur); CheckFlags(force: true); return; }
        CheckFlags();
        if (!settings.Protect) { baseline = null; return; }

        // Explorer restarted (crash, update, sign-in) -> it may have shuffled the icons.
        if (lastViewHwnd != IntPtr.Zero && DesktopIcons.LastViewHwnd != lastViewHwnd)
        {
            PreserveBeforeChange();
            lastViewHwnd = DesktopIcons.LastViewHwnd;
            Quarantine();
            Emit("log_explorer");
            ScheduleRestore(2500);
            return;
        }
        lastViewHwnd = DesktopIcons.LastViewHwnd;
        if (lastViewSpacing != DesktopIcons.LastSpacing)
        {
            PreserveBeforeChange();
            Quarantine();
            ScheduleRestore(600);
            return;
        }

        if (IconCount != cur.Count) { IconCount = cur.Count; Changed?.Invoke(); }
        var map = ToMap(cur);

        if (baseline == null) { baseline = map; if (trusted) RememberObserved(cur); return; }

        var (moved, membership) = Compare(baseline, map);
        if (!moved && !membership) { candidate = null; if (trusted) RememberObserved(cur); return; }
        Touch();

        if (!moved)
        {
            var previous = baseline;
            if (cur.Any(i => !previous.ContainsKey(i.Key)) && ChooseLayout()?.s.Source == "pinned")
            {
                // Learn positions for newcomers while using the existing live icons as anchors.
                var anchors = LayoutEngine.Capture(cur.Where(i => previous.ContainsKey(i.Key)).ToList(),
                    Monitors, DesktopIcons.LastSpacing, "presave");
                var additions = LayoutEngine.BuildAll(store.Displays.Values,
                    LayoutEngine.Shape(Monitors, lastKey, Friendly()), anchors, Monitors, DesktopIcons.LastSpacing,
                    cur, out _).Where(i => !previous.ContainsKey(i.Key)).ToList();
                if (LayoutEngine.Mismatches(additions, cur, DesktopIcons.LastSpacing) > 0)
                {
                    try { DesktopIcons.Write(additions, settings.DisableAutoArrange); }
                    catch (Exception ex) { Emit("log_err", ex.Message); }
                    baseline = map;
                    return;
                }
            }
            // Icons were only added or removed: remember the new set (only if this desktop is a real arrangement).
            baseline = map;
            if (trusted) Save(cur, "user");
            if (trusted) RememberObserved(cur);
            return;
        }

        if (InQuarantine)
        {
            candidate = null;
            if (ChooseSource() != null)
            {
                Emit("log_reshuffle");
                ScheduleRestore(300);
            }
            return;
        }

        // Something moved. Wait for one more identical reading so we never save in the middle of a drag.
        if (candidate == null || Compare(candidate, map) != (false, false)) { candidate = map; return; }

        bool reshuffle = LayoutEngine.LooksLikeReshuffle(baseline, map);
        candidate = null;
        if (reshuffle && ChooseSource() != null)
        {
            // Windows rearranged the desktop on its own (screen change, sleep, Explorer): put it back.
            Emit("log_reshuffle");
            ScheduleRestore(300);
            return;
        }

        // A real change made by the user: from now on this screen's layout is the user's own.
        baseline = map;
        trusted = true;
        Save(cur, "user");
        RememberObserved(cur);
        Emit("log_saved", cur.Count);
    }

    /// <summary>First successful look at the desktop after the app started.</summary>
    void Initialize(List<IconPos> cur)
    {
        initialized = true;
        IconCount = cur.Count;
        lastViewHwnd = DesktopIcons.LastViewHwnd;
        lastViewSpacing = DesktopIcons.LastSpacing;
        baseline = ToMap(cur);

        if (store.Displays.Count == 0)
        {
            trusted = true;
            Save(cur, "user");
            RememberObserved(cur);
            Emit("log_saved", cur.Count);
            Changed?.Invoke();
            return;
        }

        // Just converted from the old version: old records may already be broken, never apply them on our own.
        if (!settings.Protect)
        {
            Changed?.Invoke();
            return;
        }

        var src = ChooseSource();
        if (src != null)
        {
            var t = LayoutEngine.BuildAll(store.Displays.Values, src.Value.p, src.Value.s, Monitors,
                DesktopIcons.LastSpacing, cur, out bool exact);
            if (!exact || src.Value.p.Key != lastKey || LayoutEngine.Mismatches(t, cur, DesktopIcons.LastSpacing) > 0)
            {
                // The desktop does not look like the saved layout of this screen (changed while the PC was off).
                Quarantine();
                ScheduleRestore(1000);
                return;
            }
        }
        trusted = src != null;
        if (trusted) RememberObserved(cur);
        Changed?.Invoke();
    }

    void RememberObserved(List<IconPos> cur)
    {
        lastTrusted = cur;
        lastTrustedKey = lastKey;
        lastTrustedMons = Monitors;
        lastTrustedSpacing = DesktopIcons.LastSpacing;
    }

    /// <summary>
    /// The screen is about to change (or has just changed): store the last good layout of the
    /// old screen first, so Windows' reshuffle can never overwrite it.
    /// </summary>
    void PreserveBeforeChange()
    {
        if (!settings.Protect || Busy || lastTrusted is not { Count: > 0 } || lastTrustedKey != lastKey) return;
        var shape = LayoutEngine.Shape(lastTrustedMons, lastTrustedKey, FriendlyOf(lastTrustedMons));
        var snap = LayoutEngine.Capture(lastTrusted, lastTrustedMons, lastTrustedSpacing, "presave");
        if (trusted) store.Add(shape, snap);
        store.RememberUndo(shape, snap);
        lastTrusted = null;
        Emit("log_presave", snap.Icons.Count);
        store.LastKey = lastTrustedKey;
        Storage.SaveStore(store);
        LastSave = DateTime.Now;
    }

    /// <summary>Every 30 minutes: save the current layout (only a real user arrangement, never a half-restored one).</summary>
    void AutoSave()
    {
        if (!settings.Protect || !settings.AutoSave || !trusted || Busy || DateTime.Now < suppressUntil) return;
        try
        {
            if (DisplayInfo.CurrentKey() != lastKey) return;
            var cur = DesktopIcons.Read();
            if (cur.Count == 0) return;
            if (baseline == null || Compare(baseline, ToMap(cur)).moved) return;
            if (Save(cur, "auto")) Emit("log_autosave", cur.Count);
            RememberObserved(cur);
        }
        catch { }
    }

    /// <summary>Windows is shutting down, restarting, signing out or going to sleep: save right now.</summary>
    public void SaveBeforeShutdown(string source, string reasonKey)
    {
        if (Busy || !trusted || !settings.Protect) return;
        // Reading the desktop can be refused while Windows is asking apps to close
        // (no outgoing COM calls inside that message), so fall back to the reading from 1.5 s ago.
        List<IconPos>? cur = null;
        try
        {
            if (!InQuarantine && DisplayInfo.CurrentKey() == lastKey)
            {
                var observed = DesktopIcons.Read();
                if (baseline != null && !Compare(baseline, ToMap(observed)).moved) cur = observed;
            }
        }
        catch { cur = null; }
        try
        {
            if (cur is { Count: > 0 }) { Save(cur, source); Emit(reasonKey, cur.Count); return; }
            if (lastTrusted != null && lastTrustedKey == lastKey)
            {
                Save(lastTrusted, source, lastTrustedSpacing);
                Emit(reasonKey, lastTrusted.Count);
            }
        }
        catch { }
    }

    bool Save(List<IconPos> cur, string source, Size? spacing = null)
    {
        var shape = LayoutEngine.Shape(Monitors, lastKey, Friendly());
        var snap = LayoutEngine.Capture(cur, Monitors, spacing ?? DesktopIcons.LastSpacing, source);
        bool added = store.Add(shape, snap);
        store.LastKey = lastKey;
        Storage.SaveStore(store);
        LastSave = DateTime.Now;
        Changed?.Invoke();
        return added;
    }

    /// <summary>Manual save (button, tray menu, Ctrl+Alt+S). Always trusted: the user says this is how it should look.</summary>
    public void SaveNow(string source = "manual")
    {
        try
        {
            CheckDisplay();
            if (Busy) return;
            var cur = DesktopIcons.Read();
            IconCount = cur.Count;
            baseline = ToMap(cur);
            candidate = null;
            trusted = true;
            Save(cur, source);
            RememberObserved(cur);
            Emit("log_saved", cur.Count);
        }
        catch (Exception ex) { Emit("log_err", ex.Message); }
    }

    /// <summary>Protection was switched back on: forget the old reference and catch up with any screen change.</summary>
    public void Resume()
    {
        baseline = null;
        candidate = null;
        if (store.LastKey != "" && store.LastKey != lastKey) { Quarantine(); ScheduleRestore(500); }
    }

    public void RestoreNow()
    {
        if (ChooseSource() == null) { Emit("log_noLayout"); return; }
        ScheduleRestore(150);
    }

    /// <summary>Restores one specific entry from the history list, chosen by the user.</summary>
    public void RestoreSnapshot(string snapId)
    {
        if (store.Find(snapId) == null) { Emit("log_noLayout"); return; }
        ScheduleRestore(150, snapId);
    }

    public void ApplyPreview(Profile profile, Snapshot snapshot)
    {
        if (Busy || CheckDisplay() || lastKey != profile.Key
            || !profile.Monitors.Select(m => m.Work).SequenceEqual(Monitors.Select(m => m.Work)))
            throw new InvalidOperationException(Lang.T("layout_changed"));
        ScheduleRestore(150);
        requestedProfile = profile;
        requestedSnapshot = snapshot;
    }

    public void Undo()
    {
        if (!CanUndo || store.UndoLayout is not { Latest: { } snap } backup) return;
        CheckDisplay();
        if (Busy) return;
        ScheduleRestore(150);
        requestedProfile = backup;
        requestedSnapshot = snap;
        undoRequested = true;
    }

    public void ScheduleRestore(int delayMs, string? snapId = null)
    {
        restoreTimer.Stop();
        trusted = false;
        restoreStep = 0;
        restoreErrors = 0;
        target = null;
        forcedSnapId = snapId;
        requestedProfile = null;
        requestedSnapshot = null;
        undoRequested = false;
        restoreTimer.Interval = Math.Max(50, delayMs);
        restoreTimer.Start();
    }

    /// <summary>
    /// The best saved layout for the current screens:
    /// 1) this exact display setup, 2) the same monitors in another arrangement, 3) the newest layout of any other setup.
    /// </summary>
    (Profile p, Snapshot s)? ChooseSource()
    {
        var c = ChooseLayout();
        return c == null ? null : (c.Value.p, c.Value.s);
    }

    (Profile p, Snapshot s, SourceKind kind)? ChooseLayout() =>
        LayoutEngine.Choose(store.Displays.Values, lastKey, Monitors,
            lastTrustedKey.Length > 0 ? lastTrustedKey : store.LastKey);

    /// <summary>Durum satırı için: bu ekranda hangi kayıt kullanılır (tam eşleşme / aynı ekranlar / en benzer).</summary>
    public (Profile p, SourceKind kind)? DescribeSource()
    {
        var c = Monitors.Count > 0 ? ChooseLayout() : LayoutEngine.Choose(store.Displays.Values, lastKey, DisplayInfo.GetMonitors());
        return c == null ? null : (c.Value.p, c.Value.kind);
    }

    List<IconPos>? ComputeTarget(out bool exact, List<IconPos> present)
    {
        exact = false;
        var choice = forcedSnapId == null && requestedSnapshot == null ? ChooseLayout() : null;
        (Profile p, Snapshot s)? src = requestedProfile != null && requestedSnapshot != null ? (requestedProfile, requestedSnapshot)
            : forcedSnapId != null ? store.Find(forcedSnapId)
            : choice is { } selected ? (selected.p, selected.s) : null;
        if (src == null || src.Value.s.Icons.Count == 0) return null;
        if (choice is { } ch)
        {
            LastSourceKind = ch.kind;
            if (ch.kind == SourceKind.Nearest) Emit("log_nearest", ch.p.Title);
        }
        return LayoutEngine.BuildAll(store.Displays.Values, src.Value.p, src.Value.s, Monitors,
            DesktopIcons.LastSpacing, present, out exact);
    }

    void OnRestoreStep()
    {
        restoreTimer.Stop();
        Touch();
        try
        {
            if (CheckDisplay()) return;
            var cur = DesktopIcons.Read();
            if (cur.Count == 0) throw new InvalidOperationException("Explorer desktop view is not ready");
            if (restoreStep > 0 && DesktopIcons.LastSpacing != lastViewSpacing) restoreStep = 0;
            if (restoreStep == 0)
            {
                lastViewSpacing = DesktopIcons.LastSpacing;
                targetManual = forcedSnapId != null || requestedSnapshot != null;
                target = ComputeTarget(out targetExact, cur);
                if (target == null) { Finish(); return; }
                if (targetManual && !undoRequested)
                {
                    var shape = LayoutEngine.Shape(Monitors, lastKey, Friendly());
                    store.RememberUndo(shape, LayoutEngine.Capture(cur, Monitors, lastViewSpacing, "presave"));
                    Storage.SaveStore(store, throwOnError: true);
                }
                DesktopIcons.Write(target, settings.DisableAutoArrange);
                restoreStep = 1;
                restoreTimer.Interval = 2500;
                restoreTimer.Start();
                return;
            }

            // Windows sometimes keeps rearranging for a few seconds after a screen change; re-check and re-apply.
            if (target != null && LayoutEngine.Mismatches(target, cur, DesktopIcons.LastSpacing) > 0 && restoreStep < 4)
            {
                DesktopIcons.Write(target, settings.DisableAutoArrange);
                restoreStep++;
                restoreTimer.Interval = restoreStep == 2 ? 3000 : 5000;
                restoreTimer.Start();
                return;
            }
            Finish();
        }
        catch (Exception ex)
        {
            Emit("log_err", ex.Message);
            if (++restoreErrors < 5) { restoreTimer.Interval = 3000; restoreTimer.Start(); }
            else Finish();
        }
    }

    void Finish()
    {
        var t = target;
        bool wasExact = targetExact, wasManual = targetManual;
        restoreStep = -1;
        target = null;
        forcedSnapId = null;
        candidate = null;
        suppressUntil = DateTime.Now.AddSeconds(1.5);
        try
        {
            var cur = DesktopIcons.Read();
            IconCount = cur.Count;
            lastViewHwnd = DesktopIcons.LastViewHwnd;
            lastViewSpacing = DesktopIcons.LastSpacing;
            baseline = ToMap(cur);
            bool verified = t is { Count: > 0 } && cur.Count == t.Count
                && t.All(i => baseline.ContainsKey(i.Key)) && LayoutEngine.Mismatches(t, cur, DesktopIcons.LastSpacing) == 0;
            trusted = false;
            if (verified)
            {
                LastRestore = DateTime.Now;
                if (wasManual) quarantineUntil = DateTime.MinValue;
                Emit("log_restored", t!.Count, Lang.T(wasExact ? "how_exact" : "how_prop"));
            }
            if (wasManual && verified && !undoRequested)
            {
                // The user picked this record: it becomes the current layout of this screen.
                trusted = true;
                Save(cur, "manual");
            }
            else if (verified && wasExact && !undoRequested)
                trusted = true; // the saved layout of this exact screen is back in place
            else if (verified)
            {
                Emit("log_adapted");
            }
            if (verified && !undoRequested) RememberObserved(cur);
            if (verified && undoRequested)
            {
                store.UndoLayout = null;
                lastTrusted = null;
                Emit("layout_undone");
            }
        }
        catch { baseline = null; }
        store.LastKey = lastKey;
        Storage.SaveStore(store);
        Changed?.Invoke();
    }

    static Dictionary<string, Point> ToMap(List<IconPos> l)
    {
        var d = new Dictionary<string, Point>(StringComparer.OrdinalIgnoreCase);
        foreach (var i in l) d[i.Key] = new Point(i.X, i.Y);
        return d;
    }

    static (bool moved, bool membership) Compare(Dictionary<string, Point> a, Dictionary<string, Point> b)
    {
        bool moved = false, membership = a.Count != b.Count;
        foreach (var kv in b)
        {
            if (!a.TryGetValue(kv.Key, out var p)) { membership = true; continue; }
            if (Math.Abs(p.X - kv.Value.X) > 3 || Math.Abs(p.Y - kv.Value.Y) > 3) moved = true;
        }
        return (moved, membership);
    }

    public void Dispose()
    {
        SystemEvents.DisplaySettingsChanging -= OnSystemDisplayChanging;
        SystemEvents.DisplaySettingsChanged -= OnSystemDisplayChanged;
        SystemEvents.PowerModeChanged -= OnPower;
        tick.Dispose();
        restoreTimer.Dispose();
        autoSaveTimer.Dispose();
    }
}
