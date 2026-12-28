namespace DDS;

public sealed class LayoutEditor : Form
{
    readonly StoreData store;
    readonly List<MonitorInfo> actual;
    readonly Size actualSpacing;
    readonly List<IconPos> current;
    readonly Action<Profile, Snapshot> apply;
    readonly List<(Profile Profile, Snapshot Snapshot)> sources;
    readonly ComboBox source, target;
    readonly CheckBox preferTarget;
    readonly FlowLayoutPanel custom;
    readonly NumericUpDown width, height, dpi;
    readonly LayoutPreview canvas;
    readonly Label status;
    readonly Button pin, applyButton;
    readonly List<List<MonitorInfo>> presets;
    List<MonitorInfo> monitors = new();
    List<IconPos> draft = new();
    Size spacing;

    public LayoutEditor(StoreData store, List<MonitorInfo> actual, Size actualSpacing, List<IconPos> current,
        Action<Profile, Snapshot> apply, (Profile p, Snapshot s)? initial = null, bool demo = false)
    {
        this.store = store;
        this.actual = actual;
        this.actualSpacing = actualSpacing;
        this.current = current;
        this.apply = apply;

        Text = Lang.T("layout_editor");
        Icon = Theme.AppIcon();
        Font = Theme.F(10);
        ForeColor = Theme.Text;
        BackColor = Theme.Bg;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = demo ? new Size(1440, 850) : new Size(1100, 700);
        MinimumSize = new Size(690, 440);
        RightToLeft = Lang.IsRtl ? RightToLeft.Yes : RightToLeft.No;
        HandleCreated += (_, _) => Theme.DarkTitle(this);

        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(12) };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var settings = Row();
        var currentProfile = DDS.LayoutEngine.Shape(actual, DisplayInfo.KeyOf(actual), Lang.T("pv_mode_here"));
        if (demo) currentProfile.Name = "OFFICE · CMT27B1";
        sources = new() { (currentProfile, DDS.LayoutEngine.Capture(current, actual, actualSpacing, "presave")) };
        if (initial is { } history) sources.Add(history);
        sources.AddRange(store.Displays.Values.Where(p => p.Preferred != null && p.Preferred != initial?.s)
            .OrderBy(p => p.Title).Select(p => (p, p.Preferred!)));
        source = Combo(245);
        source.DropDownWidth = 480;
        source.Items.AddRange(sources.Select(s => (object)s.Profile.Title).ToArray());
        target = Combo(310);
        presets = new() { actual };
        var models = new[] { LayoutSimulation.Home, LayoutSimulation.Office, LayoutSimulation.Laptop };
        foreach (var model in models) presets.Add(LayoutSimulation.Preset(model));
        foreach (var primary in models)
            foreach (var secondary in models.Where(m => m != primary))
                presets.Add(LayoutSimulation.Preset(primary, secondary));
        target.Items.Add(Lang.T("pv_mode_here"));
        foreach (var setup in presets.Skip(1))
            target.Items.Add(string.Join(" + ", setup.Select(m => m.Model)) +
                (setup.Count == 1 ? $" · {setup[0].Bounds.Width}×{setup[0].Bounds.Height} · {setup[0].Dpi} DPI" : ""));
        target.Items.Add(Lang.T("layout_custom"));
        preferTarget = new CheckBox { Text = Lang.T("layout_prefer_target"), AutoSize = true, Checked = !demo,
            Margin = new Padding(8, 8, 0, 0) };
        settings.Controls.AddRange(new Control[] { LabelFor("layout_source"), source, LabelFor("layout_target"), target, preferTarget });
        custom = Row();
        width = Number(640, 7680, 2560);
        height = Number(480, 4320, 1440);
        dpi = Number(72, 384, 96);
        custom.Controls.AddRange(new Control[] { LabelFor("layout_width"), width, LabelFor("layout_height"), height,
            new Label { Text = "DPI", AutoSize = true, Margin = new Padding(8, 8, 3, 0) }, dpi });
        canvas = new LayoutPreview(store, () => DisplayInfo.KeyOf(actual)) { Dock = DockStyle.Fill, GenericIcons = demo };
        var footer = Row();
        pin = Theme.ActionButton(Lang.T("layout_pin"), Btn.Primary);
        applyButton = Theme.ActionButton(Lang.T("layout_apply"), Btn.Ok);
        var close = Theme.ActionButton(Lang.T("pv_close"), Btn.Secondary);
        status = new Label { AutoSize = true, ForeColor = Theme.Sub, Margin = new Padding(8, 10, 0, 0) };
        canvas.IconDropped += (key, point) =>
        {
            if (!LayoutSimulation.Place(draft, key, point, monitors, spacing)) return;
            canvas.Invalidate();
            status.Text = Lang.T(target.SelectedIndex == 0 ? "layout_hint" : "layout_sim_hint");
        };
        footer.Controls.AddRange(new Control[] { pin, applyButton, close, status });
        close.Click += (_, _) => Close();
        CancelButton = close;
        pin.Click += (_, _) => Run(() =>
        {
            var (profile, snap) = CaptureDraft();
            store.Pin(profile, snap);
            Storage.SaveStore(store, throwOnError: true);
            status.Text = Lang.T("layout_pinned");
        });
        applyButton.Click += (_, _) => Run(() =>
        {
            if (target.SelectedIndex != 0) return;
            var (profile, snap) = CaptureDraft();
            apply(profile, snap);
            Close();
        });
        root.Controls.Add(settings, 0, 0);
        root.Controls.Add(custom, 0, 1);
        root.Controls.Add(canvas, 0, 2);
        root.Controls.Add(footer, 0, 3);
        Controls.Add(root);
        source.SelectedIndex = initial == null ? 0 : 1;
        target.SelectedIndex = demo ? 1 : 0;
        source.SelectedIndexChanged += (_, _) => RefreshDraft();
        target.SelectedIndexChanged += (_, _) => RefreshDraft();
        preferTarget.CheckedChanged += (_, _) => RefreshDraft();
        width.ValueChanged += (_, _) => RefreshDraft();
        height.ValueChanged += (_, _) => RefreshDraft();
        dpi.ValueChanged += (_, _) => RefreshDraft();
        if (demo) applyButton.Visible = false;
        RefreshDraft();
    }

    static FlowLayoutPanel Row() => new() { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true };
    static Label LabelFor(string key) => new() { Text = Lang.T(key), AutoSize = true, Margin = new Padding(8, 8, 3, 0) };
    static ComboBox Combo(int width) => new() { Width = width, DropDownStyle = ComboBoxStyle.DropDownList };
    static NumericUpDown Number(int min, int max, int value) => new() { Minimum = min, Maximum = max, Value = value, Width = 80 };

    void RefreshDraft()
    {
        int i = target.SelectedIndex;
        custom.Visible = i == presets.Count;
        monitors = i < presets.Count ? presets[i] : new()
        {
            LayoutSimulation.Create("SIM", (int)width.Value, (int)height.Value, (int)dpi.Value),
        };
        spacing = i == 0 ? actualSpacing : LayoutSimulation.Grid(monitors);
        var (p, snap) = sources[source.SelectedIndex];
        var icons = i == 0 ? current : snap.Icons.Select(item => new IconPos(item.Key, item.X, item.Y)).ToList();
        draft = LayoutSimulation.Preview(store, p, snap, monitors, spacing, icons, preferTarget.Checked);
        canvas.ShowDraft(monitors, draft, spacing);
        pin.Enabled = draft.Count > 0;
        applyButton.Enabled = i == 0 && draft.Count > 0;
        status.Text = Lang.T(i == 0 ? "layout_hint" : "layout_sim_hint");
    }

    (Profile profile, Snapshot snapshot) CaptureDraft() =>
        (DDS.LayoutEngine.Shape(monitors, DisplayInfo.KeyOf(monitors), DisplayInfo.Friendly(monitors, Lang.T("primary"))),
            DDS.LayoutEngine.Capture(draft, monitors, spacing, "manual"));

    void Run(Action operation)
    {
        try { operation(); }
        catch (Exception ex) { status.Text = Lang.F("log_err", ex.Message); }
    }
}
