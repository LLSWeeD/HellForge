using System.Text.Json;
using System.Text.Json.Nodes;
using HellForge.Core;
using HellForge.LocalBackend;

// What a finished mission pays in both styles (MissionPayout), on reports the game sent (their account ids replaced), and
// what the results screen is told: the prices at login and the difficulty's multiplier in the reply.
static class MissionPayoutTests
{
    const string Player = "76561190000000001";
    // A won D1 mission with 88% of its time left; a won D8 one with four side objectives, four outposts and no time left.
    const string D1 = """{"type":1,"difficultyType":1,"race":2,"objectives":[{"id":1276162350,"succeeded":true}],"operationId":2,"missionId":"MISSION","missionIndex":0,"missionSuccess":true,"badges":[{"id32":792703122,"amount":1},{"id32":1449100876,"amount":88},{"id32":889185878,"amount":1},{"id32":1624799956,"amount":1},{"id32":3973473708,"amount":1}],"participants":[{"extracted":true,"loadout":[931633769,931633769],"lootedItems":[],"platformAccountId":"76561190000000001","progressedPackages":[{"id32":1350237306,"factor":1}]}],"heavyLootedItems":[]}""";
    const string D8 = """{"type":1,"difficultyType":8,"race":2,"objectives":[{"id":3397563563,"succeeded":true},{"id":3397563563,"succeeded":true},{"id":3397563563,"succeeded":true},{"id":4173830979,"succeeded":true},{"id":3017625790,"succeeded":true},{"id":3017625790,"succeeded":true},{"id":2261774043,"succeeded":true}],"operationId":2,"missionId":"MISSION","missionIndex":0,"missionSuccess":true,"badges":[{"id32":1265652808,"amount":1},{"id32":4184186012,"amount":4},{"id32":2365423054,"amount":70},{"id32":1150782017,"amount":2},{"id32":3900407341,"amount":2},{"id32":889185878,"amount":1},{"id32":1748229498,"amount":4},{"id32":1624799956,"amount":1},{"id32":3973473708,"amount":1}],"participants":[{"extracted":true,"loadout":[400301984,400301984],"lootedItems":[{"mixId":3992382197,"amount":35},{"mixId":2985106497,"amount":30},{"mixId":3670075867,"amount":5}],"platformAccountId":"76561190000000001","progressedPackages":[{"id32":1535490275,"factor":1}]}],"heavyLootedItems":[]}""";

    static MissionPayout Pay(MissionRewardSettings settings, int difficulty, bool won, params (uint Id, decimal Amount)[] rows) =>
        MissionPayout.Of(settings, new MissionFacts(difficulty, won, 1, 0, rows.ToDictionary(r => r.Id, r => r.Amount)));

    public static async Task Run(string root, Action<bool, string> check)
    {
        Sums(check);
        Screen(check);
        await Served(root, check);
    }

    static void Sums(Action<bool, string> check)
    {
        const uint Main = 889185878, Side = 1748229498, Time = 1449100876, Diver = 3973473708, Eradicate = 123456789;
        var live = new MissionRewardSettings { Style = RewardStyle.HelldiversII };
        // a full clear of D10: 540 XP and 2,560 requisition before the multiplier
        var full = Pay(live, 10, true, (3041491160, 1), (Main, 1), (Side, 4), (Time, 40), (Diver, 4), (2984854125, 2), (106414693, 3), (3412826211, 2), (1265668144, 1));
        check(full is { Experience: 2160, Requisition: 10240, Medals: 15, Multiplier: 4 } && full.Unpriced.Count == 0, $"A D10 full clear pays {full}.");
        // the same mission under Accelerated: 560 XP, as outposts are worth more and extraction less, and the same requisition
        var fast = new MissionRewardSettings { Style = RewardStyle.HelldiversII, Helldivers = HelldiversRewardTable.Accelerated() };
        var faster = Pay(fast, 10, true, (3041491160, 1), (Main, 1), (Side, 4), (Time, 40), (Diver, 4), (2984854125, 2), (106414693, 3), (3412826211, 2), (1265668144, 1));
        check(faster is { Experience: 4480, Requisition: 20480, Medals: 40, Multiplier: 8 }, $"An accelerated D10 full clear pays {faster}.");
        var second = Pay(live, 11, true, (2814129186, 1), (Main, 1));
        check(second is { Experience: 600, Requisition: 3000, Medals: 17 }, $"The second D11 mission pays {second}.");
        // lost: what was done still pays, a main objective half done half of it, and no medals
        var lost = Pay(live, 5, false, (Main, 0.5m), (Side, 1), (2701252726, 1));
        check(lost is { Experience: 193, Requisition: 963, Medals: 0 }, $"A lost D5 mission pays {lost}.");
        // an objective with a row of its own in place of the main one pays by its amount, the difficulty
        var eradicate = Pay(live, 6, true, (4142807363, 1), (Eradicate, 6), (Time, 50));
        check(eradicate is { Experience: 340, Requisition: 1600, Medals: 5 } && eradicate.Unpriced.Count == 0, $"A D6 Eradicate mission pays {eradicate}.");
        var beside = Pay(live, 6, true, (Main, 1), (Eradicate, 6));
        check(beside is { Experience: 200, Requisition: 1000 } && beside.Unpriced.SequenceEqual([Eradicate]), "A row with no known price was paid, or not named.");
        // no medal row: the mission's place in the report counts
        check(MissionPayout.Of(live, new MissionFacts(9, true, 1, 2, new Dictionary<uint, decimal> { [Main] = 1 })).Medals == 14, "The third mission without a medal row does not pay the third one's medals.");
        // absurd or odd rows cannot pay more than a mission can hold
        var absurd = Pay(live, 11, true, (Time, 900), (Main, 50), (Diver, 1000));
        check(absurd.Requisition == MissionRewardSettings.MaxRequisition && absurd.Experience == (100 + 100 + 20 * 1000) * 6, $"Absurd rows pay {absurd}.");
        using var odd = JsonDocument.Parse("""{"badges":[1,{"id32":"x","amount":1},{"id32":889185878,"amount":-3},{"id32":889185878,"amount":1},{"id32":889185878,"amount":9},{"id32":5,"amount":"2"}]}""");
        check(MissionFacts.ReadRows(odd.RootElement) is { Count: 1 } read && read[Main] == 1, "A report's odd rows were read.");
        // no rows at all: HellForge style pays, so no mission is unpaid
        check(Pay(live, 4, true) is { Experience: 450, Requisition: 800, Medals: 4, Multiplier: 1 }, "A report without rows pays nothing.");
        var changed = new MissionRewardSettings { Style = RewardStyle.HelldiversII };
        changed.Helldivers.SetPrice(RewardKind.MainObjective, 10, 20);
        changed.Helldivers.SetMultiplier(1, 2.5m);
        check(Pay(changed, 1, true, (Main, 1)) is { Experience: 25, Requisition: 50, Multiplier: 2.5m }, "The player's own price and multiplier do not count.");
    }

    static void Screen(Action<bool, string> check)
    {
        var live = new MissionRewardSettings { Style = RewardStyle.HelldiversII };
        // HellForge style: the medals of every difficulty, the same for each mission of an operation, and no other price
        var set = new MissionRewardSettings { HellForge = HellForgeRewardTable.Accelerated() };
        var medals = MissionPayout.PriceList(set)["badges"]!.AsArray().ToDictionary(b => (uint)b!["id32"]!, b => ((uint)b!["itemRewards"]![0]!["mixId"]!, (int)b["itemRewards"]![0]!["amount"]!));
        check(medals.Count == 27 && medals.Values.All(m => m.Item1 == MissionService.MedalsMixId) && medals[201763195].Item2 == 4 &&
            new uint[] { 1685923544, 2814129186, 2995790519 }.All(id => medals[id].Item2 == 40), "HellForge style does not show its medals, or shows more than them.");
        live.Helldivers.SetPrice(RewardKind.SideObjective, 60, 210);
        var badges = MissionPayout.PriceList(live)["badges"]!.AsArray();
        var side = badges.Single(b => (uint)b!["id32"]! == 1748229498)!;
        check((int)side["influence"]! == 60 && (uint)side["itemRewards"]![0]!["mixId"]! == MissionService.RequisitionMixId && (int)side["itemRewards"]![0]!["amount"]! == 210, "The side objective's price is not the player's.");
        check(badges.Count is > 40 and <= 256 && badges.Select(b => (uint)b!["id32"]!).Distinct().Count() == badges.Count, $"{badges.Count} prices are served, or one twice.");
        check(Pay(live, 10, true, (889185878, 1)).Multipliers(10).ToJsonString() == """[{"id32":1551907567,"factor":4,"influenceFactor":4}]""", "The D10 multiplier is not named to the client.");
        check(Pay(live, 2, true, (889185878, 1)).Multipliers(2).Count == 0, "A multiplier of 1 is shown.");
        // Accelerated's prices and multipliers reach the results screen too: every enemy's outposts, and extraction
        var fast = new MissionRewardSettings { Style = RewardStyle.HelldiversII, Helldivers = HelldiversRewardTable.Accelerated() };
        var shown = MissionPayout.PriceList(fast)["badges"]!.AsArray().ToDictionary(b => (uint)b!["id32"]!, b => ((int)b!["influence"]!, (int)b["itemRewards"]![0]!["amount"]!));
        check(new[] { 0x44978A41u, 0x5F1D8417u, 0xB1E9426Du }.All(id => shown[id] == (10, 50)) && new[] { 0x59446738u, 0xA101D876u, 0x0657C265u }.All(id => shown[id] == (20, 100)) &&
            new[] { 0xE87B7E2Du, 0xFF585A7Eu, 0xCB6B9863u }.All(id => shown[id] == (30, 150)) && shown[0xECD665AC] == (10, 50), "An accelerated price is not shown.");
        check(Pay(fast, 2, true, (889185878, 1)).Multipliers(2).ToJsonString() == """[{"id32":2459419623,"factor":1.5,"influenceFactor":1.5}]""", "The accelerated D2 multiplier is not named to the client.");
    }

    // The two reports through the backend, as the game sends them.
    static async Task Served(string root, Action<bool, string> check)
    {
        async Task<(JsonElement Prices, JsonElement D1, JsonElement D8, JsonElement Again, JsonNode Profile, string Log)> Play(string name, string? settings)
        {
            var folder = Directory.CreateDirectory(Path.Combine(root, "payout-" + name)).FullName;
            var file = Path.Combine(folder, MissionRewardSettings.FileName);
            if (settings != null) File.WriteAllText(file, settings);
            var log = new List<string>();
            using var store = HellForge.LocalBackend.ProfileStore.Open(Path.Combine(folder, "profile"));
            await using var app = LocalBackend.Create(new BackendSettings(0, Path.Combine(folder, "evidence"), LoginMode.LocalSession)
            { StartupFixtures = true, Profile = store, LocalAccount = ulong.Parse(Player), MissionRewards = new MissionRewardSource(file, log.Add) });
            await app.StartAsync();
            try
            {
                using var client = new HttpClient(new HttpClientHandler { UseProxy = false }) { BaseAddress = new Uri(app.Urls.Single()) };
                async Task<JsonElement> Answer(HttpResponseMessage response)
                {
                    using (response)
                    {
                        response.EnsureSuccessStatusCode();
                        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
                    }
                }
                async Task<JsonElement> End(string report, string id) =>
                    await Answer(await client.PostAsync("/Operation/Mission/end", new StringContent(report.Replace("MISSION", id), System.Text.Encoding.UTF8, "application/json")));
                var prices = await Answer(await client.GetAsync("/Mission/RewardEntries"));
                var second = Guid.NewGuid().ToString();
                return (prices, await End(D1, Guid.NewGuid().ToString()), await End(D8, second), await End(D8, second), JsonNode.Parse(File.ReadAllText(store.FilePath!))!, string.Join("\n", log));
            }
            finally { await app.StopAsync(); }
        }
        static long Item(JsonElement reply, uint mix) => reply.GetProperty("rewards").EnumerateArray().Where(r => r.GetProperty("mixId").GetUInt32() == mix).Sum(r => r.GetProperty("amount").GetInt64());
        static (long, long, long) Paid(JsonElement reply) => (reply.GetProperty("experience").GetInt64(), Item(reply, MissionService.RequisitionMixId), Item(reply, MissionService.MedalsMixId));

        var usual = await Play("default", null);
        check(Paid(usual.D1) == (200, 200, 2) && Paid(usual.D8) == (1350, 1600, 8), $"Without a file the two missions pay {Paid(usual.D1)} and {Paid(usual.D8)}.");
        check(usual.Prices.GetProperty("badges").GetArrayLength() == 27 && usual.D8.GetProperty("multipliers").GetArrayLength() == 0, "Without a file the client is told more than the medals, or a multiplier.");
        var live = await Play("live", """{"style":"helldivers2"}""");
        check(Paid(live.D1) == (208, 902, 1) && Paid(live.D8) == (1110, 5250, 7), $"In Helldivers II style the two missions pay {Paid(live.D1)} and {Paid(live.D8)}.");
        check(live.Prices.GetProperty("badges").GetArrayLength() > 40 && live.D1.GetProperty("multipliers").GetArrayLength() == 0 && live.D8.GetProperty("multipliers")[0].GetProperty("factor").GetDecimal() == 3,
            "The results screen is not told the prices and the D8 multiplier.");
        check(Paid(live.Again) == (0, 0, 0) && live.Again.GetProperty("multipliers").GetArrayLength() == 0, "A repeated report was paid again.");
        check(live.D8.GetProperty("lootedItemRewards").GetArrayLength() == 3, "The samples are not paid as collected.");
        // the weapon earns the mission's XP
        var weapon = live.D8.GetProperty("progressionPackageUpdates");
        check(weapon.GetArrayLength() == 1 && weapon[0].GetProperty("id32").GetUInt32() == 1535490275, "The D8 mission's weapon earned nothing.");
        check(live.Log.Contains("D8 won: 1110 XP, 5250 requisition, 7 medals (Helldivers II style, x3)."), "The mission is not in the log: " + live.Log);
        var own = await Play("own", """{"difficulties":{"8":{"medals":25,"experience":2500,"requisition":5000}},"objectiveExperience":10}""");
        check(Paid(own.D8) == (2570, 5000, 25), $"With the player's own D8 the mission pays {Paid(own.D8)}.");
    }
}
