using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using HellForge.Core;

namespace HellForge.LocalBackend;

// What a finished mission was, as the client's report tells it (Mission/end, built at game.dll 0x62ec20): never an amount
// to pay, so whoever holds the facts can work out a payout from their own settings.
//   Rows is the report's "badges" list: a row per thing the squad did, {id32, amount}, one that would be zero left out.
//   The ids are the high half of the names' MurmurHash64A, such as mission_badge_extracted_players.
public sealed record MissionFacts(int Difficulty, bool Success, int Objectives, int MissionIndex, IReadOnlyDictionary<uint, decimal> Rows)
{
    public const int MaxRows = 64;
    const decimal MaxAmount = 1000;

    // The report's rows, each id once. An amount can be a fraction: an objective left partly done.
    public static Dictionary<uint, decimal> ReadRows(JsonElement body)
    {
        var rows = new Dictionary<uint, decimal>();
        if (body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("badges", out var list) || list.ValueKind != JsonValueKind.Array) return rows;
        foreach (var row in list.EnumerateArray().Take(MaxRows))
            if (row.ValueKind == JsonValueKind.Object && row.TryGetProperty("id32", out var id) && id.ValueKind == JsonValueKind.Number && id.TryGetUInt32(out var key) &&
                row.TryGetProperty("amount", out var node) && node.ValueKind == JsonValueKind.Number && node.TryGetDecimal(out var amount) && amount > 0)
                rows.TryAdd(key, Math.Min(amount, MaxAmount));
        return rows;
    }
}

// A mission's pay under the player's settings (Settings > Mission Rewards). Multiplier is what the results screen shows, 1
// for HellForge style. Unpriced holds the rows that no price is known for, which pay nothing and are logged.
public sealed record MissionPayout(long Experience, long Requisition, long Medals, decimal Multiplier, IReadOnlyList<uint> Unpriced)
{
    // The rows a price is known for; an outpost has a row per enemy (Terminids, Automatons, Illuminate).
    static readonly Dictionary<uint, RewardKind> Priced = new()
    {
        [0x34FFE656] = RewardKind.MainObjective, [0x6833DD7A] = RewardKind.SideObjective,
        [0x565F864C] = RewardKind.TimeLeft, [0xECD665AC] = RewardKind.DiverExtracted,
        [0x44978A41] = RewardKind.SmallOutpost, [0x5F1D8417] = RewardKind.SmallOutpost, [0xB1E9426D] = RewardKind.SmallOutpost,
        [0x59446738] = RewardKind.MediumOutpost, [0xA101D876] = RewardKind.MediumOutpost, [0x0657C265] = RewardKind.MediumOutpost,
        [0xE87B7E2D] = RewardKind.LargeOutpost, [0xFF585A7E] = RewardKind.LargeOutpost, [0xCB6B9863] = RewardKind.LargeOutpost,
        [0x179FDF93] = RewardKind.MegaOutpost, [0x0B1166BC] = RewardKind.MegaOutpost, [0x4B709030] = RewardKind.MegaOutpost
    };

    // Rows the client reports that pay nothing: anyone extracted, samples, deaths, and others its code writes or names.
    static readonly HashSet<uint> Free = [0x60D87AD4, 0x8CFD7DCE, 0xF9659C9C, 0x2AC59305, 0x13F37241, 0x8229B00E, 0xADDD8C40, 0xDAF812F1, 0xE4DC4C2D];

    // The row of a won mission by difficulty and place in its operation: mission_badge_operation_default_cr<D>_mission<N>.
    static readonly uint[][] MedalRows =
    [
        [792703122], [201763195], [3661601579, 64984334], [137631288, 1382575844], [1495751876, 280848384, 2320144617],
        [4142807363, 1028127799, 1923384995], [1376484766, 283480591, 1945945030], [1265652808, 658544424, 2283307406],
        [1039359204, 3053361929, 3532218295], [2328168609, 1544112617, 3041491160], [1685923544, 2814129186, 2995790519]
    ];

    // The effects the client shows as the difficulty's multiplier (its list at game.dll 0x21d4680), D1 first.
    static readonly uint[] MultiplierEffects =
        [1029670384, 2459419623, 2389643433, 4122185694, 33707031, 1237009911, 1155577500, 851354768, 1714937842, 1551907567, 2736093795];

    public static MissionPayout Of(MissionRewardSettings settings, MissionFacts facts) =>
        // a report without rows cannot be priced by them, so it pays HellForge's set amounts
        settings.Style == RewardStyle.HelldiversII && facts.Rows.Count > 0 ? Helldivers(settings.Helldivers, facts) : HellForgeStyle(settings.HellForge, facts);

    static MissionPayout HellForgeStyle(HellForgeRewardTable table, MissionFacts facts)
    {
        var reward = table.For(facts.Difficulty);
        return new(table.Earned(facts.Difficulty, facts.Success, facts.Objectives), facts.Success ? reward.Requisition : 0, facts.Success ? reward.Medals : 0, 1, []);
    }

    static MissionPayout Helldivers(HelldiversRewardTable table, MissionFacts facts)
    {
        decimal experience = 0, requisition = 0;
        var unknown = new List<uint>();
        var mission = facts.MissionIndex + 1;
        void Add(RewardKind kind, decimal amount)
        {
            var price = table.Price(kind);
            experience += price.Experience * amount;
            requisition += price.Requisition * amount;
        }
        foreach (var (id, amount) in facts.Rows)
            if (Priced.TryGetValue(id, out var kind)) Add(kind, kind switch
            {
                RewardKind.MainObjective => Math.Min(amount, 1),
                RewardKind.TimeLeft => Math.Min(amount, 100),
                _ => amount
            });
            else if (MissionOf(id) is { } place) mission = place;
            else if (!Free.Contains(id)) unknown.Add(id);
        // An objective that pays by difficulty (Eradicate) has a row of its own, its amount the difficulty times how much of it
        // was done, and the mission then has no main objective row. Its id is in the game's data and is not known here.
        if (unknown.Count == 1 && !facts.Rows.ContainsKey(0x34FFE656) && facts.Rows[unknown[0]] <= Math.Max(facts.Difficulty, 1))
        {
            Add(RewardKind.ScaledObjective, facts.Rows[unknown[0]]);
            unknown.Clear();
        }
        var factor = table.Multiplier(facts.Difficulty);
        // half away from zero, as the client rounds what it shows (game.dll 0x20bbb78)
        static long Whole(decimal value, long max) => (long)Math.Min(Math.Round(value, MidpointRounding.AwayFromZero), max);
        return new(Whole(experience * factor, MissionRewardSettings.MaxExperience), Whole(requisition * factor, MissionRewardSettings.MaxRequisition),
            facts.Success ? table.Medals(facts.Difficulty, mission) : 0, factor, unknown);
    }

    // Which mission of its operation a medal row is for, or null for another row.
    static int? MissionOf(uint id)
    {
        foreach (var row in MedalRows)
            if (Array.IndexOf(row, id) is >= 0 and var place) return place + 1;
        return null;
    }

    // The Mission/end reply's "multipliers" (parser 0x1058dd0): what the results screen multiplies its rows by.
    public JsonArray Multipliers(int difficulty)
    {
        if (MultiplierEffect(difficulty) is not (> 0 and var effect)) return [];
        return new JsonArray((JsonNode)new JsonObject { ["id32"] = effect, ["factor"] = Multiplier, ["influenceFactor"] = Multiplier });
    }

    // The effect the results screen shows the multiplier as, or 0 when nothing is multiplied.
    public uint MultiplierEffect(int difficulty) => Multiplier == 1 ? 0 : MultiplierEffects[Math.Clamp(difficulty, 1, MultiplierEffects.Length) - 1];

    // GET /Mission/RewardEntries (request 0x01e7941b, parser 0x1057ea0): the medals the war table shows for each mission, and
    // the prices the results screen shows beside its rows. The client reads it once, at login; "influence" is the row's XP
    // (0x1039cb0). HellForge style has only medals here, as its set amounts are not a sum of rows: the client then falls back
    // to prices of its own.
    public static JsonObject PriceList(MissionRewardSettings settings)
    {
        var live = settings.Style == RewardStyle.HelldiversII;
        static JsonNode Entry(uint id, int experience, uint item, int amount) => new JsonObject
        {
            ["id32"] = id, ["amount"] = 0, ["influence"] = experience,
            ["itemRewards"] = new JsonArray((JsonNode)new JsonObject { ["mixId"] = item, ["amount"] = amount })
        };
        var entries = new JsonArray();
        foreach (var (id, kind) in live ? Priced : [])
        {
            var price = settings.Helldivers.Price(kind);
            entries.Add(Entry(id, price.Experience, MissionService.RequisitionMixId, price.Requisition));
        }
        for (var d = 1; d <= MedalRows.Length; d++)
            for (var mission = 1; mission <= MedalRows[d - 1].Length; mission++)
                entries.Add(Entry(MedalRows[d - 1][mission - 1], 0, MissionService.MedalsMixId, live ? settings.Helldivers.Medals(d, mission) : settings.HellForge.For(d).Medals));
        return new JsonObject { ["badges"] = entries, ["multipliers"] = new JsonArray() };
    }

    // The mission's line in mission-rewards.log.
    public string Describe(MissionRewardSettings settings, MissionFacts facts)
    {
        var line = $"D{facts.Difficulty} {(facts.Success ? "won" : "lost")}: {Experience} XP, {Requisition} requisition, {Medals} medals ({(settings.Style == RewardStyle.HelldiversII ? "Helldivers II" : "HellForge")} style" +
            (Multiplier == 1 ? ")." : $", x{Multiplier.ToString("0.##", CultureInfo.InvariantCulture)}).");
        if (settings.Style == RewardStyle.HelldiversII && facts.Rows.Count == 0) line += " The report has no rows, so HellForge style paid.";
        if (Unpriced.Count > 0) line += " Rows with no known price: " + string.Join(", ", Unpriced.Select(id => $"{id} ({facts.Rows[id].ToString("0.##", CultureInfo.InvariantCulture)})")) + ".";
        return line;
    }
}
