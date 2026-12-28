// Çekirdek testleri: FCD1 (fcdelta.js vektörleri), tokenlar/şemalar, metinler, ilerleme biçimi (web ile aynı),
// çökme maskesi (web ile aynı), eşitleme birleştirme kuralı (silme yok), latest.json planı,
// ve KÖPRÜ: 1.0.11'in güncelleyicisi (Old/OldUpdater.cs, git'ten birebir) yeni release düzenini görüp yeni sürümü alabiliyor mu.
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DDS;
using DDS.Core;

int pass = 0, fail = 0;
void Ok(bool c, string name, string? info = null)
{
    if (c) { pass++; Console.WriteLine("  ✓ " + name); }
    else { fail++; Console.WriteLine("  ✗ " + name + (info != null ? "  → " + info : "")); }
}
async Task Group(string name, Func<Task> f)
{
    Console.WriteLine(name);
    try { await f(); } catch (Exception e) { fail++; Console.WriteLine("  ✗ beklenmeyen hata: " + e); }
}

string root = AppContext.BaseDirectory;
while (!Directory.Exists(Path.Combine(root, "tests", "fixtures"))) root = Path.GetDirectoryName(root) ?? throw new Exception("kök yok");
string fx = Path.Combine(root, "tests", "fixtures");
string tmp = Path.Combine(Path.GetTempPath(), "dds-tests-" + Environment.ProcessId);
Directory.CreateDirectory(tmp);
Environment.SetEnvironmentVariable("DDS_DATA_DIR", Path.Combine(tmp, "app-data"));
CoreState.FilePath = null; // testler diske yazmasın
byte[] Sha(byte[] b) => SHA256.HashData(b);

await Group("FCD1 (cekirdek/delta/node/fcdelta.js vektörleri)", async () =>
{
    foreach (var name in new[] { "empty-abc", "shift", "same", "to-empty" })
    {
        var old = Path.Combine(fx, "fcd1", name + ".old");
        var outF = Path.Combine(tmp, name + ".out");
        Fcd1.Apply(old, Path.Combine(fx, "fcd1", name + ".fcd1"), outF);
        Ok(File.ReadAllBytes(outF).AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(fx, "fcd1", name + ".new"))), name);
    }
    // FORMAT.md §6 test vektörü: başlık
    var hb = File.ReadAllBytes(Path.Combine(fx, "fcd1", "empty-abc.fcd1"));
    Ok(Encoding.ASCII.GetString(hb, 0, 4) == "FCD1" && hb[4] == 1 && BitConverter.ToUInt64(hb, 45) == 3, "başlık: magic, codec, dstLen=3");
    Ok(Convert.ToHexString(hb, 53, 32).ToLowerInvariant().StartsWith("ba7816bf"), "başlık: dstSha256 = SHA-256(\"abc\")");
    // yanlış kaynak reddedilir ve çıktı dosyası oluşmaz
    var bad = Path.Combine(tmp, "bad.out");
    bool threw = false;
    try { Fcd1.Apply(Path.Combine(fx, "fcd1", "to-empty.old"), Path.Combine(fx, "fcd1", "shift.fcd1"), bad); } catch (InvalidDataException) { threw = true; }
    Ok(threw && !File.Exists(bad), "yanlış kaynak → hata, çıktı yok");
    // bozuk gövde
    var corrupt = Path.Combine(tmp, "corrupt.fcd1");
    var cb = File.ReadAllBytes(Path.Combine(fx, "fcd1", "shift.fcd1"));
    cb[cb.Length / 2] ^= 0x5A;
    File.WriteAllBytes(corrupt, cb);
    threw = false;
    try { Fcd1.Apply(Path.Combine(fx, "fcd1", "shift.old"), corrupt, bad); } catch (Exception) { threw = true; }
    Ok(threw && !File.Exists(bad), "bozuk yama → hata, çıktı yok");
    // bilinmeyen codec
    var cod = (byte[])hb.Clone(); cod[4] = 2;
    File.WriteAllBytes(corrupt, cod);
    threw = false;
    try { Fcd1.Apply(Path.Combine(fx, "fcd1", "empty-abc.old"), corrupt, bad); } catch (InvalidDataException) { threw = true; }
    Ok(threw, "codec 0x02 reddedilir");
    await Task.CompletedTask;
});

await Group("Görünüm: şemalar ve tokenlar", async () =>
{
    Ok(CoreTokens.Order.Length == 8 && CoreTokens.Order[0] == "falcon" && CoreTokens.Order.Contains("klasik"), "8 şema, falcon ilk, klasik var");
    foreach (var id in CoreTokens.Order)
        foreach (var mode in new[] { "dark", "light" })
        {
            Look.Set(id, mode, 1);
            var miss = CoreTokens.Names.Where(n => !CoreTokens.Schemes[id][mode == "dark" ? 0 : 1].ContainsKey(n)).ToList();
            Ok(miss.Count == 0, $"{id}/{mode}: tüm tokenlar", string.Join(",", miss));
            var bg = Look.Tok("bg"); var panel = Look.Tok("panel-solid");
            Ok(Look.Contrast(Look.Tok("text"), panel) >= 4.5, $"{id}/{mode}: metin/panel kontrastı ≥ 4.5", Look.Contrast(Look.Tok("text"), panel).ToString("F2"));
            Ok(Look.Contrast(Look.Tok("muted"), panel) >= 3.0, $"{id}/{mode}: soluk metin/panel ≥ 3", Look.Contrast(Look.Tok("muted"), panel).ToString("F2"));
            Ok(bg.A == 255 && Look.Tok("topbar-bg").A == 255, $"{id}/{mode}: saydam tonlar opak karıştırılıyor");
        }
    Look.Set("klasik", "dark", 1);
    Ok(Look.Tok("bg") == Color.FromArgb(15, 23, 42) && Look.Tok("panel-solid") == Color.FromArgb(30, 41, 59) && Look.Tok("accent") == Color.FromArgb(59, 130, 246)
       && Look.Tok("topbar-bg") == Color.FromArgb(10, 16, 32), "klasik koyu = 1.0.x renkleri (bg, kart, vurgu, başlık)");
    Look.Set("falcon", "dark", 1);
    Ok(Look.Raw("accent") == "#22d3ee" && Look.Raw("bg") == "#070b14", "falcon koyu = Falcon Ofis değerleri");
    Ok(Look.Parse("#0000").A == 0 && Look.Parse("#22d3ee29").A == 0x29 && Look.Parse("#fff") == Color.FromArgb(255, 255, 255, 255), "hex ayrıştırma (#rgba, #rrggbbaa, #rgb)");
    Look.Set("yok-boyle", "garip", 9);
    Ok(Look.Scheme == "falcon" && Look.Mode == "dark" && Look.Scale == 1.4, "bilinmeyen şema/mod → varsayılan; yazı boyutu 0.85–1.4");
    Look.Set(null, "auto", 0.1);
    Look.SystemLight = () => true;
    Ok(Look.Effective == "light" && Look.Scale == 0.85, "otomatik mod sistem açık temasını izler");
    Look.SystemLight = () => false;
    Look.Set("falcon", "dark", 1);
    await Task.CompletedTask;
});

await Group("Metinler ve ilerleme (web FC.progress ile aynı)", async () =>
{
    Ok(CoreStrings.T("fc.contact.title", "tr") == "Admin ile iletişim" && CoreStrings.T("fc.update.patchMode", "en") == "changed parts only"
       && CoreStrings.T("fc.update.patchMode", "ar") == "الأجزاء المتغيرة فقط", "fc.* metinleri tr/en/ar");
    Ok(CoreStrings.T("fc.scheme.klasik", "tr").StartsWith("Klasik"), "klasik şema etiketi");
    var arr = JsonNode.Parse(File.ReadAllText(Path.Combine(fx, "progress.json")))!.AsArray();
    int bad = 0;
    foreach (var c in arr)
    {
        var p = c!["p"]!;
        var pi = new ProgressInfo { Done = (double)p["done"]!, Total = (double)p["total"]!, Pct = (double)p["pct"]!, Remaining = (double)p["remaining"]!, Speed = (double)p["speed"]!, Finished = (bool)p["finished"]! };
        var got = pi.Format((bool)c["patch"]!, (string)c["lang"]!);
        if (got != (string)c["out"]!) { bad++; Console.WriteLine($"    {(string)c["lang"]!}: '{got}' ≠ '{(string)c["out"]!}'"); }
    }
    Ok(bad == 0, $"{arr.Count} ilerleme satırı web ile birebir");
    double t = 0;
    var tr = new ProgressTracker(10 * 1048576, () => t);
    t = 1000; tr.Update(1048576);
    t = 2000; var pp = tr.Update(2 * 1048576);
    Ok(Math.Abs(pp.Speed - 1048576) < 1 && pp.Pct == 20 && pp.Remaining == 8 * 1048576, "hız (kayan pencere), yüzde, kalan");
    await Task.CompletedTask;
});

await Group("Çökme raporu", async () =>
{
    var arr = JsonNode.Parse(File.ReadAllText(Path.Combine(fx, "crash.json")))!.AsArray();
    foreach (var c in arr)
    {
        var got = Crash.Sanitize((string)c!["in"]!);
        Ok(got == (string)c["out"]!, "maske = web: " + (string)c["out"]!, got);
    }
    Ok(Crash.Hash("abc") == "b885c8b" || Crash.Hash("abc") == Convert.ToString(unchecked((uint)((((5381u * 33) + 'a') * 33 + 'b') * 33 + 'c')), 16), "djb2");
    CoreState.Reset();
    var sent = new List<string>();
    Crash.Sender = s => { sent.Add(s); return Task.CompletedTask; };
    Crash.Version = () => "1.1.0";
    var day = new DateTime(2026, 11, 24, 10, 0, 0, DateTimeKind.Utc);
    Crash.Now = () => day;
    Exception Mk(string m) { try { throw new InvalidOperationException(m); } catch (Exception e) { return e; } }
    var e1 = Mk("aynı hata");
    Ok(Crash.Report(e1, "ui") && !Crash.Report(Mk("aynı hata"), "ui"), "aynı imza bir kez");
    for (int i = 0; i < 10; i++) Crash.Report(Mk("hata " + new string('x', i + 1)), "ui");
    Ok(sent.Count == 5 && Crash.SentToday() == 5, "günde en çok 5 rapor", sent.Count.ToString());
    day = day.AddDays(1);
    Ok(Crash.Report(Mk("ertesi gün"), "ui") && sent.Count == 6, "ertesi gün sayaç sıfırlanır");
    Ok(sent[0].StartsWith("[ui] InvalidOperationException: aynı hata") && sent[0].Contains("\n#"), "rapor biçimi: [kaynak] tür: ileti … #imza");
    Ok(!Crash.Report(new OperationCanceledException(), "ui"), "iptal hataları yok sayılır");
    Crash.Enabled = false;
    Ok(!Crash.Report(Mk("kapalıyken"), "ui"), "kapalıyken gönderilmez");
    Crash.Enabled = true;
    await Task.CompletedTask;
});

await Group("Admin gelen kutusu (SPEC alanları, kuyruk)", async () =>
{
    CoreState.Reset();
    var posts = new List<(string url, string body)>();
    bool online = false;
    Inbox.Version = () => "1.1.0";
    Inbox.PostOverride = (u, b, h) => { posts.Add((u, b)); return Task.FromResult(online ? (200, u.Contains("formsubmit") ? "{\"success\":\"true\"}" : "{}") : (0, "")); };
    var r = await Inbox.Send("hata", "deneme", "a@b.co");
    Ok(r == "queued" && Inbox.QueueCount == 1, "çevrimdışı → kuyruk");
    var doc = JsonNode.Parse(posts[0].body)!["fields"]!;
    var keys = doc.AsObject().Select(x => x.Key).OrderBy(x => x).ToArray();
    Ok(string.Join(",", keys) == "cihaz,dil,iletisim,mesaj,platform,surum,tur,uygulama,zaman", "alanlar", string.Join(",", keys));
    Ok((string?)doc["tur"]!["stringValue"] == "hata" && (string?)doc["uygulama"]!["stringValue"] == "desktop-duzen-sabitleyici" && posts[0].url.Contains("comm-calc-103111111") && posts[0].url.Contains("/mesajlar"), "tur, uygulama, adres");
    online = true;
    await Inbox.FlushAsync();
    Ok(Inbox.QueueCount == 0, "bağlantı gelince kuyruk boşalır");
    Inbox.PostOverride = null;
});

await Group("Eşitleme birleştirme kuralı (silme yok)", async () =>
{
    Snapshot S(string id, int x, string src = "user", int day = 1) => new() { Id = id, SavedUtc = new DateTime(2026, 11, day, 0, 0, 0, DateTimeKind.Utc), Source = src, Icons = { new IconEntry { Key = "a", X = x, Y = 0 } } };
    StoreData Mk(params Snapshot[] s) { var d = new StoreData(); d.Displays["K"] = new Profile { Key = "K", Display = "Ekran", History = s.ToList() }; return d; }
    var local = Mk(S("1", 10), S("2", 20));
    var remote = Mk(S("2", 20), S("3", 30));
    var m = SyncMerge.Merge(local, remote);
    Ok(m.Displays["K"].History.Select(h => h.Id).OrderBy(x => x).SequenceEqual(new[] { "1", "2", "3" }), "birleşim: hiçbir kayıt kaybolmaz");
    // uzakta silinen (arşive taşınan) kayıt yerelde de arşive gider — silinmez
    remote.ArchiveSnapshot("2");
    m = SyncMerge.Merge(local, remote);
    Ok(!m.Displays["K"].History.Any(h => h.Id == "2") && m.Archive.Any(a => a.Snap.Id == "2" && a.Reason == "deleted"), "uzak silme → arşiv");
    // eski (1.0.x) istemci kaydı gerçekten sildi: birleşim geri getirir
    var oldClient = Mk(S("3", 30));
    m = SyncMerge.Merge(Mk(S("1", 10), S("3", 30)), oldClient);
    Ok(m.Displays["K"].History.Any(h => h.Id == "1"), "1.0.x'in sildiği kayıt yerelden geri gelir");
    // çakışma: aynı kimlik, farklı simgeler → yerel kalır, öbürü arşive "conflict"
    m = SyncMerge.Merge(Mk(S("9", 10, "manual")), Mk(S("9", 99, "auto")));
    Ok(m.Displays["K"].History.Single(h => h.Id == "9").Icons[0].X == 10 && m.Archive.Any(a => a.Reason == "conflict" && a.Snap.Icons[0].X == 99), "çakışma → güçlü/yerel kalır, eski hal arşive");
    m = SyncMerge.Merge(Mk(S("8", 10, "auto")), Mk(S("8", 10, "manual")));
    Ok(m.Displays["K"].History.Single().Source == "manual" && m.Archive.Count == 0, "yalnız kaynak farkı: güçlü kaynak alınır, arşiv kirlenmez");
    // geçmiş sınırı: taşan arşive
    var many = Mk(Enumerable.Range(1, 30).Select(i => S("h" + i, i, "user", i % 28 + 1)).ToArray());
    m = SyncMerge.Merge(many, new StoreData());
    Ok(m.Displays["K"].History.Count == StoreData.MaxHistory && m.Archive.Count(a => a.Reason == "old") == 5, "sınırı aşan 5 kayıt arşive");
    // arşivden geri alma: yeni kimlik, arşiv kaydı kalır (Restored)
    var st = Mk(S("r", 5));
    st.ArchiveSnapshot("r");
    var back = st.RestoreFromArchive("r");
    Ok(back != null && back.Id != "r" && st.Displays["K"].History.Count == 1 && st.Archive.Single().Restored, "arşivden geri al");
    var json = Storage.Serialize(st);
    var again = Storage.Deserialize(json)!;
    Ok(again.Archive.Count == 1 && again.Archive[0].Restored, "arşiv JSON'da korunur");
    await Task.CompletedTask;
});

await Group("latest.json planı", async () =>
{
    string Man(string ver, string min = "1.0.0") => JsonSerializer.Serialize(new
    {
        schema = 1, app = "desktop-duzen-sabitleyici", version = ver, minVersion = min, notes = new { tr = "notlar", en = "notes", ar = "ملاحظات" },
        assets = new Dictionary<string, object>
        {
            ["win-exe"] = new { file = "DesktopDuzenSabitleyici.exe", size = 100, sha256 = "aa", patches = new Dictionary<string, object> { ["1.0.11"] = new { file = "DesktopDuzenSabitleyici-win-exe.patch-from-1.0.11.bin", size = 5, sha256 = "bb" } } },
            ["win-setup"] = new { file = "DesktopDuzenSabitleyici-Setup-" + ver + ".exe", size = 200, sha256 = "cc", patches = new { } },
        },
    });
    var p = Updater.Plan(Man("1.1.0"), new Version(1, 0, 11))!;
    Ok(p.Version == new Version(1, 1, 0) && p.Url.EndsWith("/v1.1.0/DesktopDuzenSabitleyici.exe") && p.PatchUrl!.EndsWith("patch-from-1.0.11.bin") && p.Sha256 == "aa" && !p.NeedsSetup, "win-exe + kurulu sürümün yaması");
    Ok(Updater.Plan(Man("1.1.0"), new Version(1, 0, 9))!.PatchUrl == null, "yama yoksa tam dosya");
    Ok(Updater.Plan(Man("1.1.0"), new Version(1, 1, 0)) == null && Updater.Plan(Man("1.1.0"), new Version(1, 2, 0)) == null, "aynı/yeni sürümde güncelleme yok");
    var s = Updater.Plan(Man("1.3.0", "1.2.0"), new Version(1, 1, 0))!;
    Ok(s.NeedsSetup && s.Url.EndsWith("Setup-1.3.0.exe") && s.PatchUrl == null, "minVersion altı → win-setup");
    Ok(p.Notes!["tr"] == "notlar", "sürüm notları");
    await Task.CompletedTask;
});

await Group("KÖPRÜ: 1.0.11 güncelleyicisi + yeni istemci, yerel sahte GitHub ile uçtan uca", async () =>
{
    // eski exe = A, yeni exe = B (gerçek boyutta değil ama kayan veri içeriyor)
    var A = File.ReadAllBytes(Path.Combine(fx, "fcd1", "shift.old"));
    var B = File.ReadAllBytes(Path.Combine(fx, "fcd1", "shift.new"));
    var fcd = File.ReadAllBytes(Path.Combine(fx, "fcd1", "shift.fcd1"));
    var legacy = DDS.Delta.Create(A, B); // CI legacy-patches işi bunu üretir (tools/DeltaMaker)
    string H(byte[] b) => Convert.ToHexString(Sha(b)).ToLowerInvariant();
    var files = new Dictionary<string, byte[]>
    {
        ["DesktopDuzenSabitleyici.exe"] = B,
        ["DesktopDuzenSabitleyici-Setup-1.1.0.exe"] = Encoding.ASCII.GetBytes("MZ setup"),
        ["DesktopDuzenSabitleyici-win-exe.patch-from-1.0.11.bin"] = fcd,
        ["DesktopDuzenSabitleyici-patch-from-1.0.11.bin"] = legacy,
    };
    var manifest = JsonSerializer.Serialize(new
    {
        schema = 1, app = "desktop-duzen-sabitleyici", version = "1.1.0", minVersion = "1.0.0", notes = new { tr = "n", en = "n", ar = "n" },
        assets = new Dictionary<string, object>
        {
            ["win-exe"] = new { file = "DesktopDuzenSabitleyici.exe", size = B.Length, sha256 = H(B), patches = new Dictionary<string, object> { ["1.0.11"] = new { file = "DesktopDuzenSabitleyici-win-exe.patch-from-1.0.11.bin", size = fcd.Length, sha256 = H(fcd) } } },
            ["win-setup"] = new { file = "DesktopDuzenSabitleyici-Setup-1.1.0.exe", size = 8, sha256 = H(files["DesktopDuzenSabitleyici-Setup-1.1.0.exe"]), patches = new { } },
        },
    });
    files["latest.json"] = Encoding.UTF8.GetBytes(manifest);
    int port = 18000 + Environment.ProcessId % 2000;
    string Base = $"http://127.0.0.1:{port}";
    var hits = new List<string>();
    using var http = new HttpListener();
    http.Prefixes.Add(Base + "/");
    http.Start();
    var cts = new CancellationTokenSource();
    _ = Task.Run(async () =>
    {
        while (!cts.IsCancelled())
        {
            HttpListenerContext ctx;
            try { ctx = await http.GetContextAsync(); } catch { break; }
            var path = ctx.Request.Url!.AbsolutePath;
            lock (hits) hits.Add(path);
            byte[] body; int st = 200;
            if (path == "/api/latest")
            {
                var assets = files.Select(f => new { name = f.Key, size = f.Value.Length, browser_download_url = $"{Base}/dl/v1.1.0/{f.Key}" });
                body = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { tag_name = "v1.1.0", assets }));
            }
            else if (path == "/latest/latest.json") body = files["latest.json"];
            else if (path == "/unavailable") { st = 503; body = Array.Empty<byte>(); }
            else if (path.StartsWith("/dl/v1.1.0/") && files.TryGetValue(Uri.UnescapeDataString(path["/dl/v1.1.0/".Length..]), out var b)) body = b;
            else { st = 404; body = Encoding.UTF8.GetBytes("not found"); }
            ctx.Response.StatusCode = st;
            ctx.Response.ContentLength64 = body.Length;
            await ctx.Response.OutputStream.WriteAsync(body);
            ctx.Response.Close();
        }
    });

    // --- eski istemci (1.0.11, git'teki kod birebir) ---
    OldDDS.OldApi.Url = Base + "/api/latest";
    var oi = await OldDDS.Updater.CheckAsync();
    Ok(oi != null && oi.Version == new Version(1, 1, 0), "1.0.11 yeni sürümü görür (v1.1.0 > 1.0.11)");
    Ok(oi?.Url.EndsWith("/DesktopDuzenSabitleyici.exe") == true, "1.0.11 tam exe'yi eski adıyla bulur");
    Ok(oi?.PatchUrl?.EndsWith("/DesktopDuzenSabitleyici-patch-from-1.0.11.bin") == true, "1.0.11 eski biçim (DDSD1) yamasını bulur");
    var oldExe = Path.Combine(tmp, "old-installed.exe");
    File.WriteAllBytes(oldExe, A);
    var viaLegacy = Path.Combine(tmp, "via-legacy.exe");
    OldDDS.Delta.Apply(oldExe, WriteTmp("legacy.bin", legacy), viaLegacy);
    Ok(File.ReadAllBytes(viaLegacy).AsSpan().SequenceEqual(B), "1.0.11'in yama uygulayıcısı (DDSD1) yeni exe'yi birebir üretir");
    // eski DownloadAsync: ProcessPath (test sunucusu) yamanın kaynağı değil → kendiliğinden tam dosyaya geçer
    var of = await OldDDS.Updater.DownloadAsync(oi!, (_, _, _) => { }, CancellationToken.None);
    Ok(File.ReadAllBytes(of).AsSpan().SequenceEqual(B), "1.0.11 yama tutmazsa tam exe'yi indirir (aynı bayt)");

    // --- yeni istemci ---
    Updater.ManifestUrl = Base + "/latest/latest.json";
    Updater.ApiLatestUrl = Base + "/api/latest";
    Updater.DownloadBase = Base + "/dl";
    var checkedUpdate = await Updater.CheckAsync();
    Ok(checkedUpdate?.Url == Base + "/dl/v1.1.0/DesktopDuzenSabitleyici.exe", "güncelleme denetimi manifestten indirme adresini alır");
    using (var canceled = new CancellationTokenSource())
    {
        canceled.Cancel();
        bool checkCanceled = false;
        try { await Updater.CheckAsync(canceled.Token); }
        catch (OperationCanceledException) { checkCanceled = true; }
        Ok(checkCanceled, "güncelleme denetimi iptal edilebilir");
    }
    Updater.ManifestUrl = Base + "/unavailable";
    bool serverError = false;
    try { await Updater.CheckAsync(); }
    catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.ServiceUnavailable) { serverError = true; }
    Ok(serverError, "sunucu hatası sürümün güncel olduğu anlamına gelmez");
    Updater.ManifestUrl = Base + "/missing-manifest";
    var fallback = await Updater.CheckAsync();
    Ok(fallback?.Url == checkedUpdate?.Url && fallback?.Sha256 == null, "manifest 404 ise eski GitHub API yolu kullanılır");
    var ni = Updater.Plan(manifest, new Version(1, 0, 11), "1.0.11")!;
    bool? mode = null;
    long lastDone = 0;
    var nf = await Updater.DownloadAsync(ni, (d, t) => lastDone = d, CancellationToken.None, pm => mode ??= pm, installedFile: oldExe,
        cacheDirectory: Path.Combine(tmp, "online-patch"));
    Ok(mode == true && File.ReadAllBytes(nf).AsSpan().SequenceEqual(B) && lastDone == fcd.Length, "FCD1 yaması ile güncelleme (yalnızca değişen kısımlar)");
    var wrong = WriteTmp("wrong-installed.exe", Encoding.ASCII.GetBytes("baska exe"));
    var modes = new List<bool>();
    var nf2 = await Updater.DownloadAsync(ni, (_, _) => { }, CancellationToken.None, pm => modes.Add(pm), installedFile: wrong,
        cacheDirectory: Path.Combine(tmp, "online-fallback"));
    Ok(modes.SequenceEqual(new[] { true, false }) && File.ReadAllBytes(nf2).AsSpan().SequenceEqual(B), "yama tutmazsa tam dosyaya geçer, SHA-256 doğrulanır");
    var badInfo = ni with { PatchUrl = null, Sha256 = new string('0', 64) };
    bool threw = false;
    try { await Updater.DownloadAsync(badInfo, (_, _) => { }, CancellationToken.None, cacheDirectory: Path.Combine(tmp, "bad")); }
    catch (InvalidDataException) { threw = true; }
    Ok(threw, "SHA-256 uyuşmazsa güncelleme yapılmaz");
    var local = Path.Combine(tmp, "updates");
    Directory.CreateDirectory(local);
    foreach (var (name, bytes) in files) File.WriteAllBytes(Path.Combine(local, name), bytes);
    var localPlan = Updater.LocalPlan(local, new Version(1, 0, 11), oldExe)!;
    modes.Clear();
    var localFile = await Updater.DownloadAsync(localPlan, (_, _) => { }, CancellationToken.None, pm => modes.Add(pm),
        oldExe, Path.Combine(tmp, "local-patch"));
    Ok(modes.SequenceEqual(new[] { true }) && File.ReadAllBytes(localFile).SequenceEqual(B), "yerel doğrulanmış FCD1 güncellemesi");
    modes.Clear();
    await Updater.DownloadAsync(localPlan, (_, _) => { }, CancellationToken.None, pm => modes.Add(pm),
        oldExe, Path.Combine(tmp, "local-patch"));
    Ok(modes.Count == 0, "doğrulanmış paket yeniden indirilmez");
    modes.Clear();
    await Updater.DownloadAsync(localPlan, (_, _) => { }, CancellationToken.None, pm => modes.Add(pm),
        wrong, Path.Combine(tmp, "local-fallback"));
    Ok(modes.SequenceEqual(new[] { true, false }), "yerel kaynak uyuşmazsa yerel tam pakete dönülür");
    Ok(Updater.LocalPlan(local, new Version(1, 1, 0), oldExe) == null, "kurulumdan sonra yerel bildirim kalkar");
    cts.Cancel();
    http.Stop();
});

// 1.1.1: Ayarlar'daki Asistan Agent düğmesi agent başlatılmadan da çevrili (Arapça Türkçe kalmasın)
{
    var keep = DDS.Lang.Current;
    DDS.Lang.Current = "ar"; var ar = DDS.Lang.T("agent_title");
    DDS.Lang.Current = "en"; var en = DDS.Lang.T("agent_title");
    DDS.Lang.Current = keep;
    Ok(ar == "الوكيل المساعد" && en == "Assistant Agent", "Asistan Agent düğme metni tr/en/ar");
}

string WriteTmp(string name, byte[] b) { var p = Path.Combine(tmp, name); File.WriteAllBytes(p, b); return p; }

await Group("1.2.0: ekran profilleri, en benzer kayıt, adlar", async () =>
{
    MonitorInfo Mon(string model, int w, int h, int x, int dpi, bool prim, bool? inn) =>
        new("\\\\.\\DISPLAY" + model.Length, model, new Rectangle(x, 0, w, h), new Rectangle(x, 0, w, h - 48), prim, dpi, inn);
    Profile Prof(string key, string src, params MonitorInfo[] ms)
    {
        var p = new Profile { Key = key, Display = key, Monitors = ms.Select(MonitorRec.From).ToList() };
        var sn = new Snapshot { SavedUtc = DateTime.UtcNow, Source = src };
        sn.Icons.Add(new IconEntry { Key = "a", X = ms[0].Bounds.X + 10, Y = 10 });
        p.History.Add(sn);
        return p;
    }
    var laptop = Mon("BOE0A1C", 1920, 1080, 0, 120, true, true);
    var dell = Mon("DELA0B1", 3840, 2160, 0, 144, true, false);
    var lg = Mon("GSM5B7F", 2560, 1440, 1920, 96, false, false);

    var pLaptop = Prof(DisplayInfo.KeyOf(new() { laptop }), "user", laptop);
    var pDell = Prof(DisplayInfo.KeyOf(new() { dell }), "user", dell);
    var pBoth = Prof(DisplayInfo.KeyOf(new() { laptop, lg }), "user", laptop, lg);
    var all = new[] { pLaptop, pDell, pBoth };

    var c = LayoutEngine.Choose(all, pDell.Key, new() { dell });
    Ok(c?.p == pDell && c?.kind == SourceKind.Exact, "aynı ekran → kendi kaydı (tam)");

    // DELL aynı monitör ama ölçek %125'e indi: hiç görülmemiş düzen → en çok benzeyen DELL kaydı olmalı (en yeni değil)
    pLaptop.History[0].SavedUtc = DateTime.UtcNow.AddMinutes(5);
    var dell125 = Mon("DELA0B1", 3840, 2160, 0, 120, true, false);
    c = LayoutEngine.Choose(all, DisplayInfo.KeyOf(new() { dell125 }), new() { dell125 });
    Ok(c?.p == pDell && c?.kind == SourceKind.SameScreens, "DPI değiştiğinde fiziksel monitörün kaydı seçilir", c?.p.Key);

    // Dizüstü + bilinmeyen harici monitör (aynı oranda) → Dizüstü + LG kaydı
    var other = Mon("AUS27AF", 2560, 1440, 1920, 96, false, false);
    c = LayoutEngine.Choose(all, DisplayInfo.KeyOf(new() { laptop, other }), new() { laptop, other });
    Ok(c?.p == pBoth, "dizüstü + yeni monitör → dizüstü + harici kaydı", c?.p.Key);

    // eski sürüm kaydı son tercih
    var pOld = Prof(DisplayInfo.KeyOf(new() { dell }) + "x", "old", dell);
    Ok(LayoutEngine.Similarity(pOld, new() { dell125 }) < LayoutEngine.Similarity(pDell, new() { dell125 }), "eski sürüm kaydı daha düşük puan");

    Lang.Current = "tr";
    Ok(pLaptop.Title.StartsWith("Sadece dizüstü ekranı"), "otomatik ad: Sadece dizüstü ekranı", pLaptop.Title);
    Ok(pBoth.Title.StartsWith("Dizüstü + harici monitör"), "otomatik ad: Dizüstü + harici monitör", pBoth.Title);
    Ok(pDell.Title.StartsWith("Sadece harici monitör") && pDell.Title.Contains("3840×2160 %150"), "otomatik ad: Sadece harici monitör + çözünürlük", pDell.Title);
    Lang.Current = "ar";
    Ok(pBoth.Title.StartsWith("الحاسوب المحمول"), "otomatik ad Arapça");
    Lang.Current = "tr";
    var legacy = new Profile { Key = "X:1920x1080@0,0~96P", Display = "Eski ekran" };
    Ok(legacy.Title == "Eski ekran", "dahili/harici bilgisi olmayan eski kayıt eski adıyla kalır");
    pDell.Name = "Ofis masası";
    Ok(pDell.Title == "Ofis masası", "kullanıcı adı otomatik adı geçer");

    // eşitleme: en son verilen ad kazanır, ad yoksa korunur
    StoreData St(Profile p) { var st = new StoreData(); st.Displays[p.Key] = p; return st; }
    Profile Clone(Profile p) => JsonSerializer.Deserialize<Profile>(JsonSerializer.Serialize(p))!;
    var a = Clone(pDell); a.Name = "Eski ad"; a.NameUtc = DateTime.UtcNow.AddHours(-1);
    var b = Clone(pDell); b.Name = "Yeni ad"; b.NameUtc = DateTime.UtcNow;
    Ok(SyncMerge.Merge(St(a), St(b)).Displays[pDell.Key].Name == "Yeni ad", "eşitleme: yeni ad kazanır (uzak)");
    Ok(SyncMerge.Merge(St(Clone(b)), St(Clone(a))).Displays[pDell.Key].Name == "Yeni ad", "eşitleme: yeni ad kazanır (yerel)");
    var json = JsonSerializer.Serialize(St(Clone(b)));
    Ok(JsonSerializer.Deserialize<StoreData>(json)!.Displays[pDell.Key].Monitors[0].Internal == false, "dahili/harici bilgisi kaydedilir");

    // dahili bilgisi okunamayan yeni kayıt eski bilgiyi silmez
    var st2 = St(Clone(pBoth));
    var shape = LayoutEngine.Shape(new() { laptop with { Internal = null }, lg with { Internal = null } }, pBoth.Key, "x");
    var snap2 = new Snapshot { SavedUtc = DateTime.UtcNow, Icons = { new IconEntry { Key = "b", X = 50, Y = 50 } } };
    st2.Add(shape, snap2);
    Ok(st2.Displays[pBoth.Key].Monitors.Count(m => m.Internal == true) == 1, "okunamayan dahili bilgisi öncekiyle korunur");
    await Task.CompletedTask;
});

await Group("Ekran geçişi: gruplar, ekran profilleri ve boş hücreler", async () =>
{
    MonitorInfo Screen(string id, string model, int x, int width, int height, int dpi, bool primary) =>
        new(id, model, new Rectangle(x, 0, width, height), new Rectangle(x, 0, width, height - 40), primary, dpi);
    var laptop = Screen("internal", "panel", 0, 2560, 1600, 168, true);
    var external = Screen("external", "monitor", 0, 2560, 1440, 96, true);
    var narrow = Screen("narrow", "projector", 0, 1280, 720, 96, true);
    var laptopSpacing = new Size(133, 182);
    var spacing = new Size(75, 98);
    var icons = new List<IconPos> { new("left", 0, 0), new("right", 18 * 133, 0) };
    for (int row = 0; row < 3; row++)
    for (int col = 0; col < 4; col++)
        icons.Add(new IconPos($"group-{row}-{col}", (15 + col) * 133, (5 + row) * 182));
    var from = LayoutEngine.Shape(new() { laptop }, DisplayInfo.KeyOf(new() { laptop }), "laptop");
    var snapshot = LayoutEngine.Capture(icons, new() { laptop }, laptopSpacing, "manual");
    from.History.Add(snapshot);

    void CheckCompactBlock(List<IconPos> positions, MonitorInfo screen, string name)
    {
        var p = positions.ToDictionary(i => i.Key);
        bool compact = positions.Count == icons.Count && positions.All(i => screen.Work.Contains(i.X, i.Y))
            && positions.Select(i => (i.X, i.Y)).Distinct().Count() == positions.Count
            && p["left"].X == screen.Work.Left;
        if (compact)
        {
            var first = p["group-0-0"];
            compact = Enumerable.Range(0, 3).All(r => Enumerable.Range(0, 4).All(c =>
                p[$"group-{r}-{c}"].X == first.X + c * spacing.Width &&
                p[$"group-{r}-{c}"].Y == first.Y + r * spacing.Height));
        }
        Ok(compact, name);
    }

    var wide = LayoutEngine.Build(from, snapshot, new() { external }, spacing, out bool exact);
    Ok(!exact && wide.Single(i => i.Key == "right").X == 33 * 75, "sağ kenardaki simge sağ kenara bağlı");
    CheckCompactBlock(wide, external, "2560×1600 %175 → 2560×1440 %100: sağ alt blok aynı şekilde kalır");
    CheckCompactBlock(LayoutEngine.Build(from, snapshot, new() { narrow }, spacing, out _), narrow,
        "daha az hücreli projektör: boşluklar daralır, sağ alt blok korunur");

    var externalProfile = LayoutEngine.Shape(new() { external }, DisplayInfo.KeyOf(new() { external }), "external");
    var savedOnExternal = LayoutEngine.Capture(wide, new() { external }, spacing, "manual");
    externalProfile.History.Add(savedOnExternal);
    var chosenBack = LayoutEngine.Choose(new[] { from, externalProfile }, from.Key, new() { laptop }, externalProfile.Key);
    Ok(chosenBack?.kind == SourceKind.Exact && chosenBack?.s == snapshot, "laptopa dönüşte orijinal kayıt seçilir");
    var restored = LayoutEngine.Build(from, snapshot, new() { laptop }, laptopSpacing, out exact);
    Ok(exact && restored.SequenceEqual(icons), "laptopa dönüşte her simge aynı koordinata gider");
    var newScreen = LayoutEngine.Choose(new[] { from, externalProfile }, DisplayInfo.KeyOf(new() { narrow }), new() { narrow }, from.Key);
    Ok(newScreen?.s == snapshot, "kayıtsız ekran için son güvenilir düzen kullanılır");

    var allPresent = icons.Append(new IconPos("new-file", 0, 0)).ToList();
    var withNew = LayoutEngine.BuildAll(new[] { from }, from, snapshot, new() { external }, spacing, allPresent, out _);
    Ok(withNew.Count == icons.Count + 1 && withNew.Single(i => i.Key == "left").X == 0
        && withNew.Select(i => (i.X, i.Y)).Distinct().Count() == withNew.Count, "yeni simge kayıtlı simgeyle çakışmaz");

    var sameLeft = Screen("left", "identical", -1920, 1920, 1080, 96, false);
    var sameRight = Screen("right", "identical", 0, 1920, 1080, 96, true);
    var two = new List<MonitorInfo> { sameLeft, sameRight };
    var twoProfile = LayoutEngine.Shape(two, DisplayInfo.KeyOf(two), "two");
    var twoSnapshot = LayoutEngine.Capture(new() { new("left-icon", -1845, 98), new("right-icon", 75, 98) }, two, spacing, "manual");
    var swapped = LayoutEngine.Build(twoProfile, twoSnapshot, two, spacing, out exact);
    Ok(exact && swapped.Single(i => i.Key == "left-icon").X == -1845
        && swapped.Single(i => i.Key == "right-icon").X == 75, "aynı model iki ekran ayrı kalır");
    var merged = LayoutEngine.Build(twoProfile, twoSnapshot, new() { sameRight }, spacing, out exact);
    Ok(!exact && merged.Count == 2 && merged.Select(i => (i.X, i.Y)).Distinct().Count() == 2
        && merged.All(i => sameRight.Work.Contains(i.X, i.Y)), "iki ekran bire düşünce simgeler üst üste binmez");
    var edgeIcons = new List<IconPos>
    {
        new("existing-a", 0, 0), new("existing-b", 1800, 882),
        new("moving-a", -1920, 0), new("moving-b", -1845, 0),
        new("moving-c", -1920, 98), new("moving-d", -1845, 98), new("moving-far", -120, 882)
    };
    var crowded = LayoutEngine.Capture(edgeIcons, two, spacing, "manual");
    var compactMerge = LayoutEngine.Build(twoProfile, crowded, new() { sameRight }, spacing, out _)
        .ToDictionary(i => i.Key);
    var blockStart = compactMerge["moving-a"];
    Ok(compactMerge.Count == edgeIcons.Count
        && compactMerge["moving-b"].X == blockStart.X + 75 && compactMerge["moving-b"].Y == blockStart.Y
        && compactMerge["moving-c"].X == blockStart.X && compactMerge["moving-c"].Y == blockStart.Y + 98
        && compactMerge["moving-d"].X == blockStart.X + 75 && compactMerge["moving-d"].Y == blockStart.Y + 98,
        "iki kenarda da çakışma varsa taşınan blok tek parça hâlinde kaydırılır");
    await Task.CompletedTask;
});

await Group("HOME XMI27B2, OFFICE CMT27B1, LAPTOP EDO4245", async () =>
{
    var models = new[] { LayoutSimulation.Home, LayoutSimulation.Office, LayoutSimulation.Laptop };
    var setups = models.Select(m => LayoutSimulation.Preset(m)).ToList();
    setups.AddRange(models.SelectMany(a => models.Where(b => b != a).Select(b => LayoutSimulation.Preset(a, b))));
    var home = setups[0];
    var office = setups[1];
    var laptop = setups[2];
    Ok(home[0].Bounds.Size == new Size(2560, 1440) && home[0].Dpi == 96
        && office[0].Bounds.Size == new Size(1920, 1080) && office[0].Dpi == 96
        && laptop[0].Bounds.Size == new Size(2560, 1600) && laptop[0].Dpi == 168, "doğrulanmış üç fiziksel model");

    foreach (var from in setups)
    foreach (var to in setups)
    {
        var src = LayoutEngine.Shape(from, DisplayInfo.KeyOf(from), "test");
        var grid = LayoutSimulation.Grid(from);
        var icons = from.SelectMany((m, n) => new[] { new IconPos($"Group {n}: A", m.Work.Left + grid.Width, 0),
            new IconPos($"Group {n}: B", m.Work.Left + grid.Width, grid.Height),
            new IconPos($"Group {n}: C", m.Work.Left + 2 * grid.Width, grid.Height) }).ToList();
        var snapshot = LayoutEngine.Capture(icons, from, grid, "manual");
        var spacing = LayoutSimulation.Grid(to);
        var expected = LayoutSimulation.Preview(new StoreData(), src, snapshot, to, spacing, icons);
        var again = LayoutSimulation.Preview(new StoreData(), src, snapshot, to, spacing, icons.AsEnumerable().Reverse().ToList());
        Ok(expected.Count == icons.Count && expected.Select(i => (i.X, i.Y)).Distinct().Count() == icons.Count
            && expected.All(i => to.Any(m => m.Work.Contains(i.X, i.Y))) && expected.SequenceEqual(again),
            $"{string.Join("+", from.Select(m => m.Model))} → {string.Join("+", to.Select(m => m.Model))}");
    }

    var store = new StoreData();
    string homeKey = DisplayInfo.KeyOf(home);
    var homeProfile = LayoutEngine.Shape(home, homeKey, "Home");
    var spacingHome = LayoutSimulation.Grid(home);
    var iconsHome = new List<IconPos> { new("Reports", 80, 100), new("Projects", 80, 200), new("Notes", 160, 200) };
    store.Add(homeProfile, LayoutEngine.Capture(iconsHome, home, spacingHome, "manual"));
    store.Displays[homeKey].Name = "HOME XIAOMI XMI27B2";
    var draft = LayoutSimulation.Preview(store, homeProfile, store.Displays[homeKey].Latest!, home, spacingHome, iconsHome);
    Ok(LayoutSimulation.Place(draft, "Notes", new Point(800, 700), home, spacingHome)
        && iconsHome.Single(i => i.Key == "Notes").X == 160, "QHD üzerinde düzenleme çalışma kopyasında kalır");
    Ok(LayoutSimulation.Place(draft, "Projects", new Point(800, 700), home, spacingHome)
        && draft.Single(i => i.Key == "Notes") == new IconPos("Notes", 80, 200), "dolu hücreye sürükleme simgeleri değiştirir");
    store.Pin(homeProfile, LayoutEngine.Capture(draft, home, spacingHome, "manual"));
    var pinId = store.Displays[homeKey].Pinned!.Id;
    store.Add(homeProfile, LayoutEngine.Capture(draft, home, spacingHome, "manual"));
    Ok(store.Displays[homeKey].Pinned?.Id == pinId, "aynı koordinatlar tekrar kaydedilince sabitleme korunur");
    for (int i = 0; i <= StoreData.MaxHistory; i++)
        store.Add(homeProfile, LayoutEngine.Capture(new() { new IconPos("Reports", 200 + i * 10, 300) }, home, spacingHome, "user"));
    var officeProfile = LayoutEngine.Shape(office, DisplayInfo.KeyOf(office), "Office");
    store.Add(officeProfile, LayoutEngine.Capture(new() { new IconPos("Reports", 0, 0) }, office, spacingHome, "manual"));
    var differentHome = new List<MonitorInfo> { LayoutSimulation.Create(LayoutSimulation.Home, 1920, 1080, 120) };
    var alias = LayoutEngine.Shape(differentHome, DisplayInfo.KeyOf(differentHome), "Legacy alias");
    store.Add(alias, LayoutEngine.Capture(new() { new IconPos("Reports", 900, 600) }, differentHome, spacingHome, "old"));
    var choice = LayoutEngine.Choose(store.Displays.Values, alias.Key, differentHome, officeProfile.Key);
    Ok(choice?.s.Id == pinId && choice?.p.Name == "HOME XIAOMI XMI27B2",
        "çözünürlük ve DPI değişse de önce onaylı fiziksel model, yeni ofis kaydı veya eski takma ad seçilmez");

    store.RememberUndo(LayoutEngine.Shape(home, homeKey, "Home"),
        LayoutEngine.Capture(iconsHome, home, spacingHome, "presave"));
    Storage.SaveStore(store, throwOnError: true);
    store = Storage.LoadStore();
    var pinned = store.Displays[homeKey].Pinned!;
    var resumed = LayoutSimulation.Preview(store, store.Displays[officeProfile.Key], store.Displays[officeProfile.Key].Latest!,
        home, spacingHome, iconsHome);
    Ok(pinned.Id == pinId && resumed.SequenceEqual(draft)
        && store.Displays[homeKey].Name == "HOME XIAOMI XMI27B2", "QHD sabitleme, geçmiş sınırı, ad ve yeniden açılış");
    var changed = new List<IconPos> { iconsHome[0], iconsHome[1], new("New file", 80, 100) };
    var restored = LayoutEngine.BuildAll(store.Displays.Values, store.Displays[homeKey], pinned, home, spacingHome, changed, out _);
    Ok(restored.Count == 3 && restored.All(i => i.Key != "Notes") && restored.Select(i => (i.X, i.Y)).Distinct().Count() == 3
        && restored.Where(i => i.Key != "New file").All(draft.Contains), "eklenen ve kaldırılan simgeler sabit konumları bozmaz");
    store.Pin(homeProfile, LayoutEngine.Capture(restored, home, spacingHome, "manual"));
    Ok(store.Displays[homeKey].Pinned!.Icons.Any(i => i.Key == "Notes"), "yeniden onayda geçici olarak olmayan simge hatırlanır");
    var backup = store.UndoLayout!;
    var undone = LayoutEngine.BuildAll(store.Displays.Values, backup, backup.Latest!, home, spacingHome, iconsHome, out _);
    Ok(undone.SequenceEqual(iconsHome) && store.Displays[homeKey].Pinned!.Id != backup.Latest!.Id,
        "otomatik geçiş yedeği kalıcı, geri alma onaylı düzenden bağımsız");
    var foreign = new StoreData { UndoLayout = officeProfile };
    Ok(SyncMerge.Merge(store, foreign).UndoLayout?.Key == homeKey, "eşitleme yerel geri alma yedeğini değiştirmez");
    await Task.CompletedTask;
});

var prompt = new UpdatePromptSession();
var version = new Version(1, 2, 6);
var update = new UpdateInfo(version, "", 0);
var older = new Version(1, 2, 5);
Ok(!prompt.TryShow(update, older, false) && prompt.TryShow(update, older, true)
    && !prompt.TryShow(update, older, true), "pencere hazır olunca oturumda bir kez sorulur");
Ok(new UpdatePromptSession().TryShow(update, older, true)
    && !new UpdatePromptSession().TryShow(update, version, true), "ertelemeyle yeniden açılışta görünür, kurulunca kalkar");

try { Directory.Delete(tmp, true); } catch { }
Console.WriteLine($"\n{pass} geçti, {fail} başarısız");
return fail == 0 ? 0 : 1;

static class CtsExt { public static bool IsCancelled(this CancellationTokenSource c) => c.IsCancellationRequested; }
