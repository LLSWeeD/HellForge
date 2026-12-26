using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using HellForge.LocalBackend;
using HellForge.LocalBackend.Multiplayer;

// Synthetic Local rules checks through the real handlers and the B profile-bound relay.
// Everything here is a single-process InMemoryNetwork simulation, not live two-PC, game UI or Host/Strict.
internal static class HesLocalTests
{
    internal const ulong HostId = 0x110000100000101UL;
    internal const ulong GuestId = HostId + 1;
    static readonly JsonObject[] Fixtures = Enumerable.Range(1, 3).Select(LoadFixture).ToArray();

    static JsonObject LoadFixture(int number)
    {
        using var stream = typeof(HesLocalTests).Assembly.GetManifestResourceStream("D5." + number + ".json")
            ?? throw new InvalidDataException("missing D5 fixture " + number);
        return JsonNode.Parse(stream)!.AsObject();
    }

    internal static int Run(string mode, string root)
    {
        Directory.CreateDirectory(root);
        var previousCatalogue = LocalBackend.CatalogueDirectory;
        var catalogue = Path.Combine(root, "catalogue");
        Directory.CreateDirectory(catalogue);
        File.WriteAllText(Path.Combine(catalogue, "item-catalog.json"), "{\"items\":[]}");
        File.WriteAllText(Path.Combine(catalogue, "progression-data.json"),
            "{\"itemPackages\":[],\"progressionPackages\":[{\"id32\":1350237306,\"type\":2,\"levels\":[" +
            "{\"level\":1,\"requirementType\":3,\"requirement\":10,\"rewards\":[],\"unlockableItems\":[]}," +
            "{\"level\":2,\"requirementType\":1,\"requirement\":400,\"rewards\":[],\"unlockableItems\":[]}," +
            "{\"level\":3,\"requirementType\":1,\"requirement\":1000,\"rewards\":[],\"unlockableItems\":[]}]}]," +
            "\"levelSpec\":[],\"seasonPass\":[],\"storeFront\":[]}");
        LocalBackend.CatalogueDirectory = catalogue;
        var rows = new List<MatrixRow>();
        var log = new List<string>();
        var failures = new List<string>();
        var checks = 0;
        try
        {
            var defaultPath = Path.Combine(root, "rules-default.json");
            var changedPath = Path.Combine(root, "rules-changed.json");
            var stepsPath = Path.Combine(root, "rules-steps.json");
            var penaltyPath = Path.Combine(root, "rules-penalty.json");
            var invalidPath = Path.Combine(root, "rules-invalid.json");
            File.WriteAllText(defaultPath, "{\"version\":1}");
            File.WriteAllText(changedPath, "{\"version\":1,\"rows\":{\"889185878\":{\"xp\":120,\"r\":600}}}");
            File.WriteAllText(stepsPath, "{\"version\":1,\"steps\":{\"280848384\":10}}");
            File.WriteAllText(penaltyPath, "{\"version\":1,\"civilianPenalty\":50}");
            File.WriteAllText(invalidPath, "{\"version\":1");

            void Record(string id, string scenario, string expected, string actual, bool ok, string kind = "simulation")
            {
                checks++;
                var status = ok ? "PASS" : "FAIL";
                rows.Add(new MatrixRow(id, scenario, expected, actual, status, kind, "hes-local.log"));
                var line = $"{status} {id}: {actual}";
                log.Add(line);
                Console.WriteLine(line);
                if (!ok) failures.Add(id);
            }

            // OFF: no overlay = B Hmo5, no hidden section, repeat 0.
            {
                var dir = Path.Combine(root, "off");
                var hostDir = NewProfile(dir, "host");
                using var host = new Machine(new InMemoryNetwork(), HostId, hostDir, null, root);
                var m = host.StartHost();
                var reply1 = host.End(2, m);
                var p1 = ReplyPayout(reply1);
                var reply2 = host.End(2, m);
                var p2 = ReplyPayout(reply2);
                var hidden = host.Store.Current()["progression"]!["hesRulesV1"] != null;
                var ok = p1 == (455, 2223, 6) && p2 == (0, 0, 0) && !hidden &&
                    host.Store.TryGetResponse("/Progression", out var served) && !served.TryGetProperty("hesRulesV1", out _);
                Record("OFF_VS_B", "off mode equals B (no overlay)", "455/2223/6; repeat 0; no hidden section",
                    $"{Format(p1)}; repeat {Format(p2)}; hidden={hidden}", ok);
            }

            // D5 control: exactly the three known embedded fixtures give B 1306/6369/18.
            {
                var dir = Path.Combine(root, "d5-control");
                var hostDir = NewProfile(dir, "host");
                using var host = new Machine(new InMemoryNetwork(), HostId, hostDir, null, root);
                var payouts = new List<(long Xp, long R, long M)>();
                foreach (var fixture in Enumerable.Range(1, 3))
                {
                    var m = host.StartHost();
                    payouts.Add(ReplyPayout(host.End(fixture, m)));
                }
                (long Xp, long R, long M) total = (payouts.Sum(x => x.Xp), payouts.Sum(x => x.R), payouts.Sum(x => x.M));
                var ok = Fixtures.Length == 3 && payouts[0] == (350, 1838, 4) && payouts[1] == (455, 2223, 6) &&
                    payouts[2] == (501, 2308, 8) && total == (1306, 6369, 18);
                Record("D5_CONTROL", "B D5 control on three known fixtures only",
                    "350/1838/4; 455/2223/6; 501/2308/8; total=1306/6369/18",
                    $"{string.Join("; ", payouts.Select(Format))}; total={total.Xp}/{total.R}/{total.M}", ok);
            }

            // EMPTY overlay: valid v1 default document equals Hmo5.
            {
                var dir = Path.Combine(root, "empty");
                var hostDir = NewProfile(dir, "host");
                using var host = new Machine(new InMemoryNetwork(), HostId, hostDir, defaultPath, root);
                var payouts = new List<(long Xp, long R, long M)>();
                foreach (var fixture in Enumerable.Range(1, 3))
                {
                    var m = host.StartHost();
                    payouts.Add(ReplyPayout(host.End(fixture, m)));
                }
                (long Xp, long R, long M) total = (payouts.Sum(x => x.Xp), payouts.Sum(x => x.R), payouts.Sum(x => x.M));
                var main = MainRow(host.Hes!.EffectiveRules);
                var ok = payouts[0] == (350, 1838, 4) && payouts[1] == (455, 2223, 6) && payouts[2] == (501, 2308, 8) &&
                    total == (1306, 6369, 18) && main == (100, 500) &&
                    host.Hes.SnapshotId == HesRulesDocument.Parse("{\"version\":1}").Id;
                Record("EMPTY_OVERLAY", "empty valid overlay equals B",
                    "D5 1306/6369/18; main 100/500; snapshot=Hmo5",
                    $"D5 {total.Xp}/{total.R}/{total.M}; main {main.X}/{main.R}; snapshot={host.Hes.SnapshotId[..10]}", ok);
            }

            // CHANGED rows.
            {
                var dir = Path.Combine(root, "changed");
                var hostDir = NewProfile(dir, "host");
                using var host = new Machine(new InMemoryNetwork(), HostId, hostDir, changedPath, root);
                var payouts = new List<(long Xp, long R, long M)>();
                foreach (var fixture in Enumerable.Range(1, 3))
                {
                    var m = host.StartHost();
                    payouts.Add(ReplyPayout(host.End(fixture, m)));
                }
                (long Xp, long R, long M) total = (payouts.Sum(x => x.Xp), payouts.Sum(x => x.R), payouts.Sum(x => x.M));
                var main = MainRow(host.Hes!.EffectiveRules);
                var ok = payouts[0] == (350, 1838, 4) && payouts[1] == (490, 2398, 6) && payouts[2] == (536, 2483, 8) &&
                    total == (1376, 6719, 18) && main == (120, 600);
                Record("CHANGED_ROWS", "changed row 889185878 120/600",
                    "350/1838/4; 490/2398/6; 536/2483/8; total=1376/6719/18; main 120/600",
                    $"{string.Join("; ", payouts.Select(Format))}; total={total.Xp}/{total.R}/{total.M}; main {main.X}/{main.R}", ok);
            }

            // STEPS: step medals affect forecast and payout, not row XP/R.
            {
                var dir = Path.Combine(root, "steps");
                var hostDir = NewProfile(dir, "host");
                using var host = new Machine(new InMemoryNetwork(), HostId, hostDir, stepsPath, root);
                var forecast = Forecast(host.Missions, 5, 3);
                var m = host.StartHost();
                var payout = ReplyPayout(host.End(2, m));
                var ok = forecast == 22 && payout == (455, 2223, 10);
                Record("STEPS", "steps.280848384=10", "forecast D5x3=22; fixture2=455/2223/10",
                    $"forecast={forecast}; fixture2={Format(payout)}", ok);
            }

            // PENALTY: civilian penalty before multiplier.
            {
                var dir = Path.Combine(root, "penalty");
                var hostDir = NewProfile(dir, "host");
                using var host = new Machine(new InMemoryNetwork(), HostId, hostDir, penaltyPath, root);
                var m = host.StartHost();
                var payout = ReplyPayout(host.End(3, m));
                var ok = payout == (501, 2002, 8);
                Record("PENALTY", "civilianPenalty=50 on D5 fixture3 (7 civilians)", "501/2002/8", Format(payout), ok);
            }

            // INVALID JSON: whole document refused; End 0 and no paid receipt/balance mutation.
            {
                var dir = Path.Combine(root, "invalid");
                var p = NewProfile(dir, "host");
                using var store = ProfileStore.Open(p);
                var runtime = HesRulesRuntime.Open(store, invalidPath, out var error) ?? throw new Exception("invalid runtime missing");
                var before = store.Current()["progression"]!.ToJsonString();
                var service = new MissionService(store) { Rules = runtime.EffectiveRules, Hes = runtime };
                var start = service.Handle("/Operation/Mission/Start", JsonSerializer.SerializeToElement(new { })).Reply;
                var missionId = start["missionId"]!.GetValue<string>();
                var reply = service.Handle("/Operation/Mission/end", JsonSerializer.SerializeToElement(EndBody(Fixtures[1], HostId, GuestId, missionId))).Reply.AsObject();
                var payout = ReplyPayout(reply);
                var ok = error == "invalid_json" && runtime.FileError == "invalid_json" && runtime.Corrupt &&
                    payout == (0, 0, 0) && reply["rewards"]!.AsArray().Count == 0 &&
                    store.Current()["progression"]!.ToJsonString() == before &&
                    store.Current()["progression"]!["paidMissions"] == null;
                Record("INVALID_JSON", "malformed JSON is refused whole", "invalid_json; End 0/0/0; no paidMissions; profile unchanged",
                    $"{error}; End {Format(payout)}; paid={store.Current()["progression"]!["paidMissions"] != null}", ok);
            }

            // PARTIAL WIN / defeat: half base XP plus objectives, no requisition/medals, no multiplier.
            {
                var dir = Path.Combine(root, "partial");
                var hostDir = NewProfile(dir, "host");
                using var host = new Machine(new InMemoryNetwork(), HostId, hostDir, changedPath, root);
                var m = host.StartHost();
                var reply = host.End(3, m, success: false, succeededObjectives: 2);
                var payout = ReplyPayout(reply);
                var ok = payout == (350, 0, 0) && reply["rewards"]!.AsArray().Count == 0 &&
                    reply["multipliers"]!.AsArray().Count == 0;
                Record("PARTIAL_WIN", "D5 defeat/partial win with 2 succeeded objectives",
                    "350/0/0; no rewards; no multiplier",
                    $"{Format(payout)}; rewards={reply["rewards"]!.AsArray().Count}; multipliers={reply["multipliers"]!.AsArray().Count}", ok);
            }

            // DIFF_SIDES / GUEST_NO_START + raw facts on the wire.
            {
                var dir = Path.Combine(root, "diff");
                var profiles = Path.Combine(dir, "profiles");
                var hostDir = NewProfile(dir, "host"); var p1 = NewProfile(profiles, "P1");
                var net = new InMemoryNetwork();
                using var host = new Machine(net, HostId, hostDir, null, root);
                using var guest = new Machine(net, GuestId, p1, changedPath, root);
                Connect(host, guest);
                var m = host.StartHost();
                var hostReply = host.End(2, m);
                var hostPaid = ReplyPayout(hostReply);
                var guestOk = Eventually(() => Balance(guest.Store) == (490, 2398, 6) && QueueCount(host.Store) == 0);
                var guestPaid = Balance(guest.Store);
                var guestStartCalls = guest.StartCalls;
                var frame = Captured(host, m) ?? throw new Exception("no diff frame");
                var raw = frame.Type == MissionRewardShare.EconomyType && frame.Text(10).Contains("889185878", StringComparison.Ordinal) &&
                    frame.Text(10).StartsWith('[') && !frame.Text(10).Contains("\"experience\"", StringComparison.Ordinal);
                var bound = SnapshotFor(guest.Store, m) == guest.Hes!.SnapshotId;
                var hidden = guest.Store.TryGetResponse("/Progression", out var served) && !served.TryGetProperty("hesRulesV1", out _);
                Record("DIFF_SIDES", "different local rules on the two sides", "host 455/2223/6; guest 490/2398/6; queue 0; ACK observed",
                    $"host {Format(hostPaid)}; guest {Format(guestPaid)}; queue {QueueCount(host.Store)}", hostPaid == (455, 2223, 6) && guestOk);
                Record("GUEST_NO_START", "guest without Start binds at first credit", "guest StartCalls=0; guest 490/2398/6; bound; hidden",
                    $"starts={guestStartCalls}; guest {Format(guestPaid)}; bound={bound}; hidden={hidden}", guestStartCalls == 0 && guestOk && bound && hidden);
                Record("WIRE_RAW_FACTS", "hmo2 carries raw rows, not computed sums", "EconomyType; raw rows contain 889185878; no experience field",
                    $"type={frame.Type}; fields={frame.Count}; raw={raw}", raw);

                // REPEAT_RESTART: same profiles and captured frame after both sides restart.
                var frameBytes = frame.Encode();
                var hostBalanceBefore = Balance(host.Store);
                host.Dispose();
                guest.Dispose();
                var net2 = new InMemoryNetwork();
                using var host2 = new Machine(net2, HostId, hostDir, null, root);
                using var guest2 = new Machine(net2, GuestId, p1, changedPath, root);
                Connect(host2, guest2);
                host2.Link.Send(GuestId, frameBytes, true);
                Thread.Sleep(250);
                var repeatOk = Balance(guest2.Store) == (490, 2398, 6) && Balance(host2.Store) == hostBalanceBefore && QueueCount(host2.Store) == 0;
                Record("REPEAT_RESTART", "repeat captured delivery after restart", "guest balance unchanged 490/2398/6; host 455/2223/6; queue 0",
                    $"guest {Format(Balance(guest2.Store))}; host {Format(Balance(host2.Store))}; queue {QueueCount(host2.Store)}", repeatOk);
            }

            // PROFILE_CHANGE: A5 first delivery lost, P1 -> P2 -> P1.
            {
                var dir = Path.Combine(root, "profile-change");
                var profiles = Path.Combine(dir, "profiles");
                var hostDir = NewProfile(dir, "host"); var p1 = NewProfile(profiles, "P1"); var p2 = NewProfile(profiles, "P2");
                string m;
                {
                    var net = new InMemoryNetwork();
                    using var host = new Machine(net, HostId, hostDir, null, root);
                    using var guest = new Machine(net, GuestId, p1, changedPath, root);
                    Connect(host, guest);
                    m = host.StartHost();
                    guest.DropIncoming = IsDelivery;
                    host.End(2, m);
                    Check(Eventually(() => QueueCount(host.Store) == 1) && Balance(guest.Store) == (0, 0, 0));
                }
                string p2Before;
                {
                    var net = new InMemoryNetwork();
                    using var host = new Machine(net, HostId, hostDir, null, root);
                    using var guest = new Machine(net, GuestId, p2, defaultPath, root);
                    Connect(host, guest);
                    p2Before = guest.Store.Current()["progression"]!.ToJsonString();
                    host.Settlements.Retry(DateTime.UtcNow.AddSeconds(20));
                    Thread.Sleep(300);
                    Record("P1_TO_P2", "A5: P2 sees P1's pending delivery", "P2 0/0/0; queue 1; profile unchanged; no binding",
                        $"P2 {Format(Balance(guest.Store))}; queue {QueueCount(host.Store)}; unchanged={guest.Store.Current()["progression"]!.ToJsonString() == p2Before}; bound={SnapshotFor(guest.Store, m) != null}",
                        Balance(guest.Store) == (0, 0, 0) && QueueCount(host.Store) == 1 && guest.Store.Current()["progression"]!.ToJsonString() == p2Before);
                }
                {
                    var net = new InMemoryNetwork();
                    using var host = new Machine(net, HostId, hostDir, null, root);
                    using var guest = new Machine(net, GuestId, p1, changedPath, root);
                    Connect(host, guest);
                    host.Settlements.Retry(DateTime.UtcNow.AddSeconds(40));
                    var ok = Eventually(() => Balance(guest.Store) == (490, 2398, 6) && QueueCount(host.Store) == 0);
                    Record("P2_TO_P1", "A5: P1 returns", "P1 490/2398/6 once; queue 0; bound same snapshot",
                        $"P1 {Format(Balance(guest.Store))}; queue {QueueCount(host.Store)}; bound={SnapshotFor(guest.Store, m) == guest.Hes?.SnapshotId}", ok && SnapshotFor(guest.Store, m) == guest.Hes?.SnapshotId);
                }
            }

            // ACK_LOST_A4: P1 paid, ACK lost; P2 blocked; P1 return duplicate 0 + ACK clears queue.
            {
                var dir = Path.Combine(root, "ack-lost");
                var profiles = Path.Combine(dir, "profiles");
                var hostDir = NewProfile(dir, "host"); var p1 = NewProfile(profiles, "P1"); var p2 = NewProfile(profiles, "P2");
                string m;
                {
                    var net = new InMemoryNetwork();
                    using var host = new Machine(net, HostId, hostDir, null, root);
                    using var guest = new Machine(net, GuestId, p1, changedPath, root);
                    Connect(host, guest);
                    m = host.StartHost();
                    host.DropIncoming = IsAck;
                    host.End(2, m);
                    Check(Eventually(() => Balance(guest.Store) == (490, 2398, 6) && QueueCount(host.Store) == 1));
                }
                {
                    var net = new InMemoryNetwork();
                    using var host = new Machine(net, HostId, hostDir, null, root);
                    using var guest = new Machine(net, GuestId, p2, defaultPath, root);
                    Connect(host, guest);
                    host.Settlements.Retry(DateTime.UtcNow.AddSeconds(20));
                    Thread.Sleep(300);
                    Record("A4_P2", "A4: P1 paid, ACK lost, P2 connects", "P2 0/0/0; queue 1", $"P2 {Format(Balance(guest.Store))}; queue {QueueCount(host.Store)}",
                        Balance(guest.Store) == (0, 0, 0) && QueueCount(host.Store) == 1);
                }
                {
                    var net = new InMemoryNetwork();
                    using var host = new Machine(net, HostId, hostDir, null, root);
                    using var guest = new Machine(net, GuestId, p1, changedPath, root);
                    Connect(host, guest);
                    host.Settlements.Retry(DateTime.UtcNow.AddSeconds(40));
                    var ok = Eventually(() => QueueCount(host.Store) == 0);
                    Thread.Sleep(150);
                    Record("A4_P1_RETURN", "A4: P1 return duplicate + ACK", "P1 490/2398/6 unchanged; queue 0",
                        $"P1 {Format(Balance(guest.Store))}; queue {QueueCount(host.Store)}", ok && Balance(guest.Store) == (490, 2398, 6));
                }
            }

            // WRITE_REFUSAL: snapshot persistence blocked by a directory at profile.json.tmp.
            {
                var dir = Path.Combine(root, "write-refusal");
                var profiles = Path.Combine(dir, "profiles");
                var hostDir = NewProfile(dir, "host"); var pWrite = NewProfile(profiles, "PWrite");
                using (var prepared = ProfileStore.Open(pWrite)) { }
                var blockedTemp = Path.Combine(pWrite, ProfileStore.FileName + ".tmp");
                Directory.CreateDirectory(blockedTemp);
                var profileFile = Path.Combine(pWrite, ProfileStore.FileName);
                var profileHash = Hash(profileFile);
                var net = new InMemoryNetwork();
                using var host = new Machine(net, HostId, hostDir, null, root);
                using var guest = new Machine(net, GuestId, pWrite, changedPath, root);
                Connect(host, guest);
                var m = host.StartHost();
                host.End(2, m);
                Thread.Sleep(300);
                var runtimeError = guest.RuntimeError;
                var invalidState = guest.Hes != null && guest.Hes.StateInvalid && guest.Hes.Error == "persist_failed";
                var unchanged = Hash(profileFile) == profileHash && guest.Store.Current()["progression"]!["hesRulesV1"] == null;
                var refusedGuest = Balance(guest.Store) == (0, 0, 0) && QueueCount(host.Store) == 1;
                // Local End on the same invalid runtime also refuses without marking paid.
                var localBody = EndBody(Fixtures[1], HostId, GuestId, m);
                var localEnd = guest.Missions.Handle("/Operation/Mission/end", JsonSerializer.SerializeToElement(localBody)).Reply.AsObject();
                var localPayout = ReplyPayout(localEnd);
                var localRefused = localPayout == (0, 0, 0) && guest.Store.Current()["progression"]!["paidMissions"] == null;
                Record("WRITE_REFUSAL", "snapshot persistence write refused", "persist_failed; guest 0; queue 1; profile unchanged; local End 0 no paid",
                    $"error={runtimeError}; invalid={invalidState}; guest={Format(Balance(guest.Store))}; queue={QueueCount(host.Store)}; unchanged={unchanged}; local={Format(localPayout)}",
                    runtimeError == "persist_failed" && invalidState && unchanged && refusedGuest && localRefused);
            }

            // DELAYED_XP: debt stores XP from the bound rules; recovery does not re-evaluate current rules.
            {
                var dir = Path.Combine(root, "delayed");
                var profiles = Path.Combine(dir, "profiles");
                var hostDir = NewProfile(dir, "host"); var p1 = NewProfile(profiles, "P1");
                var net = new InMemoryNetwork();
                string m;
                using (var host = new Machine(net, HostId, hostDir, null, root))
                using (var guest = new Machine(net, GuestId, p1, changedPath, root))
                {
                    Connect(host, guest);
                    m = host.StartHost();
                    host.End(2, m, guestPackages: new uint[] { 777777 });
                    Check(Eventually(() => Balance(guest.Store) == (490, 2398, 6) && QueueCount(host.Store) == 0));
                }
                using (var reopened = ProfileStore.Open(p1))
                {
                    _ = HesRulesRuntime.Open(reopened, defaultPath, out _);
                    var definition = WeaponMastery.Definition(1350237306) ?? throw new Exception("weapon definition missing");
                    var track = new MasteryTrack(777777, definition, id => id);
                    DeferredMastery.Recover(reopened, _ => new List<MasteryTrack> { track });
                    var entry = reopened.Current()["progression"]!["packageProgress"]!.AsArray().OfType<JsonObject>()
                        .Single(x => x["id32"]!.GetValue<long>() == 777777);
                    var ok = entry["level"]!.GetValue<int>() == 2 && entry["progress"]!.GetValue<long>() == 90 && Balance(reopened) == (490, 2398, 6);
                    Record("DELAYED_XP", "deferred weapon recovery uses saved bound XP", "debt 490; recovered level 2 progress 90; balance 490/2398/6",
                        $"level={entry["level"]}; progress={entry["progress"]}; balance={Format(Balance(reopened))}", ok);
                }
            }

            // Explicitly separate unconfirmed from simulation.
            rows.Add(new MatrixRow("UNCONFIRMED", "live two-PC / game UI / Host/Strict / real profiles", "not tested", "not tested", "UNCONFIRMED", "unconfirmed", "hes-local.log"));
            log.Add("UNCONFIRMED U1: live two-PC/game UI/Host/Strict/real profiles not tested here");
            Console.WriteLine("UNCONFIRMED U1: live two-PC/game UI/Host/Strict/real profiles not tested here");

            File.WriteAllLines(Path.Combine(root, "hes-local.log"), log);
            WriteMatrix(Path.Combine(root, "matrix.csv"), rows);
            if (failures.Count > 0)
            {
                Console.WriteLine($"FAIL HES local tests: {failures.Count} failed ({string.Join(",", failures)})");
                return 1;
            }
            Console.WriteLine($"PASS HES local tests ({checks} checks, simulation; unconfirmed: live two-PC/UI/Host/Strict)");
            return 0;
        }
        catch (Exception error)
        {
            rows.Add(new MatrixRow("ERROR", "unexpected exception", "no exception", error.Message, "FAIL", "simulation", "hes-local.log"));
            log.Add("FAIL ERROR: " + error);
            File.WriteAllLines(Path.Combine(root, "hes-local.log"), log);
            WriteMatrix(Path.Combine(root, "matrix.csv"), rows);
            Console.Error.WriteLine(error);
            return 1;
        }
        finally
        {
            LocalBackend.CatalogueDirectory = previousCatalogue;
        }
    }

    static void WriteMatrix(string path, List<MatrixRow> rows)
    {
        static string Csv(string value) => "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal).Replace("\r", " ", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal) + "\"";
        using var writer = new StreamWriter(path, false, new UTF8Encoding(false));
        writer.WriteLine("id,scenario,expected,actual,status,kind,log");
        foreach (var row in rows)
            writer.WriteLine(string.Join(",", new[] { row.Id, row.Scenario, row.Expected, row.Actual, row.Status, row.Kind, row.Log }.Select(Csv)));
    }

    static (long Xp, long R, long M) ReplyPayout(JsonNode reply)
    {
        var xp = reply["experience"]!.GetValue<long>();
        long r = 0, m = 0;
        foreach (var item in reply["rewards"]!.AsArray())
        {
            var id = item!["mixId"]!.GetValue<uint>();
            var amount = item["amount"]!.GetValue<long>();
            if (id == MissionService.RequisitionMixId) r = amount;
            else if (id == MissionService.MedalsMixId) m = amount;
        }
        return (xp, r, m);
    }

    static JsonObject EndBody(JsonObject fixture, ulong host, ulong guest, string missionId, bool success = true, int succeededObjectives = 0)
    {
        var body = fixture.DeepClone().AsObject();
        body["missionId"] = missionId;
        body["missionSuccess"] = success;
        var objectives = new JsonArray();
        for (var i = 0; i < succeededObjectives; i++)
            objectives.Add((JsonNode)new JsonObject { ["succeeded"] = true });
        if (!success && succeededObjectives > 0)
            objectives.Add((JsonNode)new JsonObject { ["succeeded"] = false });
        body["objectives"] = objectives;
        body["participants"] = new JsonArray(
            new JsonObject { ["platformAccountId"] = host.ToString(CultureInfo.InvariantCulture) },
            new JsonObject { ["platformAccountId"] = guest.ToString(CultureInfo.InvariantCulture) });
        return body;
    }

    static int Forecast(MissionService service, int difficulty, int missions)
    {
        var operations = new JsonArray();
        var missionList = new JsonArray(Enumerable.Range(0, missions).Select(i => (JsonNode)new JsonObject { ["index"] = i }).ToArray());
        operations.Add((JsonNode)new JsonObject { ["id"] = 1, ["difficulty"] = difficulty, ["missions"] = missionList });
        var reply = service.Handle("/Operation/Create", JsonSerializer.SerializeToElement(new JsonObject { ["operations"] = operations })).Reply.AsObject();
        return (int)reply["operations"]![0]!["rewards"]![0]!["amount"]!.GetValue<long>();
    }

    static (int X, int R) MainRow(EconomyRules rules)
    {
        using var document = JsonDocument.Parse(MissionService.EconomyEntries(rules));
        var badges = document.RootElement.GetProperty("badges");
        if (badges.GetArrayLength() != 45) throw new InvalidDataException("RewardEntries must have 45 rows");
        var row = badges.EnumerateArray().Single(x => x.GetProperty("id32").GetUInt32() == 889185878u);
        return (row.GetProperty("influence").GetInt32(), row.GetProperty("itemRewards")[0].GetProperty("amount").GetInt32());
    }

    static string Format((long Xp, long R, long M) value) => $"{value.Xp}/{value.R}/{value.M}";
    static bool Eventually(Func<bool> test)
    {
        for (var deadline = DateTime.UtcNow.AddSeconds(10); DateTime.UtcNow < deadline; Thread.Sleep(25))
            if (test()) return true;
        return test();
    }
    static void Check(bool condition)
    {
        if (!condition) throw new InvalidDataException("scenario precondition failed");
    }
    static int QueueCount(ProfileStore store) => store.Current()["progression"]!["coopRewardOutboxV1"]?.AsObject().Count ?? 0;
    static string? SnapshotFor(ProfileStore store, string mission) =>
        store.Current()["progression"]!["hesRulesV1"]?["missions"]?[mission]?["snapshotId"]?.GetValue<string>();
    static (long Xp, long R, long M) Balance(ProfileStore store)
    {
        var current = store.Current();
        var progression = current["progression"]!;
        var items = current["inventory"]!["items"]!.AsArray();
        long Held(uint key) => items.OfType<JsonObject>().Where(x => x["mixId"]!.ToString() == key.ToString(CultureInfo.InvariantCulture))
            .Sum(x => long.Parse(x["amount"]!.ToString(), CultureInfo.InvariantCulture));
        return (long.Parse(progression["experience"]!.ToString(), CultureInfo.InvariantCulture), Held(MissionService.RequisitionMixId), Held(MissionService.MedalsMixId));
    }
    static string Hash(string path) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)));
    static string NewProfile(string root, string name)
    {
        var directory = Path.Combine(root, name);
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, ProfileStore.FileName), """
            {"schemaVersion":1,"progression":{"experience":0,"onboardingState":0,"onboardingFlags":0},
             "inventory":{"items":[]},"customization":{}}
            """);
        return directory;
    }
    static bool IsDelivery(Frame frame) => frame.Type is MissionRewardShare.EconomyType or MissionRewardShare.FrameType or MissionRewardShare.WeaponFrameType;
    static bool IsAck(Frame frame) => frame.Type == MissionRewardShare.AckType;
    static Frame? Captured(Machine host, string mission)
    {
        lock (host.Link.Sent)
            foreach (var bytes in host.Link.Sent)
            {
                var frame = Frame.Decode(bytes);
                if (frame.Type is MissionRewardShare.EconomyType or MissionRewardShare.FrameType or MissionRewardShare.WeaponFrameType && frame.Text(2) == mission)
                    return frame;
            }
        return null;
    }
    static void Connect(Machine host, Machine guest)
    {
        host.Lobby.FromLocal(CreateLobby("create-" + Guid.NewGuid().ToString("N"), host.Id));
        Frame? result = null;
        for (var deadline = DateTime.UtcNow.AddSeconds(5); DateTime.UtcNow < deadline && result == null;)
            if (host.Inbox.TryTake(out var frame, TimeSpan.FromMilliseconds(100)) && frame.Type == "lobby.result") result = frame;
        if (result == null) throw new InvalidDataException("no lobby result");
        guest.Lobby.FromLocal(JoinLobby("join-" + Guid.NewGuid().ToString("N"), guest.Id, result.Text(4)));
        Check(Eventually(() => host.Lobby.InHostedLobby(guest.Id) && guest.Lobby.HostsJoinedLobby(host.Id)));
        Check(Eventually(() => host.Settlements.PeerConfirmed(guest.Id) && guest.Settlements.PeerConfirmed(host.Id)));
    }
    static Frame CreateLobby(string op, ulong creator) => new Frame("lobby.create").Add(op).Add(LobbyService.EntityId(creator)).Add("title_player_account")
        .Add(4).Add(0).Add(0).Add(0)
        .Add(new Dictionary<string, string> { ["1"] = "f8c9037f96047f7a", ["5"] = "1" })
        .Add(new Dictionary<string, string> { ["string_key1"] = "f8c9037f96047f7a" })
        .Add(new Dictionary<string, string> { ["crossplay_mode"] = "0" });
    static Frame JoinLobby(string op, ulong member, string connection) => new Frame("lobby.join").Add(op).Add(LobbyService.EntityId(member))
        .Add("title_player_account").Add(connection).Add(new Dictionary<string, string> { ["platform_lobby"] = "2:1::" });

    sealed record MatrixRow(string Id, string Scenario, string Expected, string Actual, string Status, string Kind, string Log);

    sealed class Wire(IPeerTransport inner) : IPeerTransport
    {
        readonly IPeerTransport inner = inner;
        public List<byte[]> Sent { get; } = new();
        public ulong LocalId => inner.LocalId;
        public event Action<ulong, byte[]>? Received { add => inner.Received += value; remove => inner.Received -= value; }
        public void Start() => inner.Start();
        public void Send(ulong peer, byte[] frame, bool reliable)
        {
            lock (Sent) Sent.Add(frame.ToArray());
            inner.Send(peer, frame, reliable);
        }
        public bool IsFriend(ulong peer) => inner.IsFriend(peer);
        public void Dispose() => inner.Dispose();
    }

    sealed class Machine : IDisposable
    {
        public readonly ulong Id;
        public readonly ProfileStore Store;
        public readonly HesRulesRuntime? Hes;
        public readonly string? RuntimeError;
        public readonly Wire Link;
        public readonly BlockingCollection<Frame> Inbox = new();
        public readonly LobbyService Lobby;
        public readonly MissionRewardRelay Relay = new();
        public readonly MissionRewardShare Settlements;
        public readonly MissionService Missions;
        public readonly ConcurrentQueue<string> Log = new();
        public Func<Frame, bool>? DropIncoming { get; set; }
        public int StartCalls { get; private set; }
        public string HostProfileDir { get; }

        public Machine(InMemoryNetwork network, ulong id, string directory, string? rulesPath, string _)
        {
            Id = id;
            HostProfileDir = directory;
            Store = ProfileStore.Open(directory);
            Hes = HesRulesRuntime.Open(Store, rulesPath, out var error);
            RuntimeError = error;
            Link = new Wire(network.Join(id));
            Lobby = new LobbyService(Link, Inbox.Add, _ => { }, "mods");
            Settlements = new MissionRewardShare(Link, Lobby, Relay, Log.Enqueue);
            Missions = new MissionService(Store, null, Relay)
            {
                LocalAccount = id,
                Rules = Hes?.EffectiveRules ?? EconomyRules.Hmo5,
                Hes = Hes,
            };
            Link.Received += (peer, bytes) =>
            {
                var frame = Frame.Decode(bytes);
                if (DropIncoming?.Invoke(frame) == true) return;
                if (frame.Type is MissionRewardShare.FrameType or MissionRewardShare.EconomyType or MissionRewardShare.WeaponFrameType
                    or MissionRewardShare.AckType or MissionRewardShare.DisplayType or MissionRewardShare.ReadType
                    or MissionRewardShare.ProfileHelloType or MissionRewardShare.ProfileAckType
                    or MissionRewardShare.LegacyFrameType or MissionRewardShare.LegacyEconomyType
                    or MissionRewardShare.LegacyWeaponFrameType or MissionRewardShare.LegacyAckType)
                    Settlements.FromPeer(peer, frame);
                else Lobby.FromPeer(peer, frame);
            };
        }

        public string StartHost()
        {
            StartCalls++;
            var reply = Missions.Handle("/Operation/Mission/Start", JsonSerializer.SerializeToElement(new { })).Reply;
            return reply["missionId"]!.GetValue<string>();
        }

        public JsonObject End(int fixture, string missionId, bool success = true, int succeededObjectives = 0, uint[]? guestPackages = null)
        {
            var body = Fixtures[fixture - 1].DeepClone().AsObject();
            body["missionId"] = missionId;
            body["missionSuccess"] = success;
            var objectives = new JsonArray();
            for (var i = 0; i < succeededObjectives; i++)
                objectives.Add((JsonNode)new JsonObject { ["succeeded"] = true });
            if (!success && succeededObjectives > 0) objectives.Add((JsonNode)new JsonObject { ["succeeded"] = false });
            body["objectives"] = objectives;
            var hostPlayer = new JsonObject { ["platformAccountId"] = HostId.ToString(CultureInfo.InvariantCulture) };
            var guestPlayer = new JsonObject { ["platformAccountId"] = GuestId.ToString(CultureInfo.InvariantCulture) };
            if (guestPackages is { Length: > 0 })
                guestPlayer["progressedPackages"] = new JsonArray(guestPackages.Select(p => (JsonNode)new JsonObject { ["id32"] = p }).ToArray());
            body["participants"] = new JsonArray(hostPlayer, guestPlayer);
            return Missions.Handle("/Operation/Mission/end", JsonSerializer.SerializeToElement(body)).Reply.AsObject();
        }

        public void Dispose()
        {
            Store.Dispose();
            Link.Dispose();
        }
    }
}
