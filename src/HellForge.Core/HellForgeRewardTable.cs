using System.Globalization;
using System.Text.Json.Nodes;

namespace HellForge.Core;

// HellForge style rewards: what a won mission pays per difficulty, D1 to D11. The XP is the base of a won mission: a lost
// one pays LostPercent of it, and each completed objective adds ObjectiveExperience either way.
public sealed record DifficultyReward(int Medals, int Experience, int Requisition);

// What the player changed for one difficulty; null keeps the default.
public sealed record DifficultyOverride(int? Medals = null, int? Experience = null, int? Requisition = null)
{
    public bool IsEmpty => Medals == null && Experience == null && Requisition == null;
}

public sealed class HellForgeRewardTable
{
    const int First = MissionRewardSettings.FirstDifficulty, Last = MissionRewardSettings.LastDifficulty;
    public const int DefaultObjectiveExperience = 50, DefaultLostPercent = 50, MaxObjectiveExperience = 100_000, MaxLostPercent = 100;
    const int MaxObjectives = 20;

    // Index 1 to 11 is D1 to D11; a mission with no difficulty (0) pays D1's medals and requisition and 100 XP.
    static readonly int[] DefaultMedals = [0, 2, 2, 3, 4, 5, 6, 7, 8, 9, 10, 15];
    static readonly int[] DefaultExperience = [100, 150, 200, 300, 400, 500, 650, 800, 1000, 1200, 1500, 2250];

    // Accelerated: from D2 on two to three times the standard medals and XP, and at least four times the requisition.
    static readonly DifficultyReward[] AcceleratedRewards =
    [
        new(2, 200, 800), new(4, 400, 1600), new(6, 600, 2400), new(8, 800, 3200), new(10, 1000, 4000), new(13, 1500, 6000),
        new(16, 2000, 8000), new(20, 2500, 10000), new(25, 3000, 12000), new(30, 4000, 16000), new(40, 5000, 20000)
    ];

    readonly DifficultyOverride[] overrides = [.. Enumerable.Range(0, Last + 1).Select(_ => new DifficultyOverride())];
    int objectiveExperience = DefaultObjectiveExperience, lostPercent = DefaultLostPercent;

    public int ObjectiveExperience { get => objectiveExperience; set => objectiveExperience = Math.Clamp(value, 0, MaxObjectiveExperience); }
    public int LostPercent { get => lostPercent; set => lostPercent = Math.Clamp(value, 0, MaxLostPercent); }

    public static DifficultyReward Default(int difficulty)
    {
        var d = Math.Clamp(difficulty, 0, Last);
        var level = Math.Max(d, First);
        return new(DefaultMedals[level], DefaultExperience[d], 200 * level);
    }

    public DifficultyReward For(int difficulty)
    {
        var d = Math.Clamp(difficulty, 0, Last);
        var normal = Default(d);
        var over = overrides[d];
        return new(over.Medals ?? normal.Medals, over.Experience ?? normal.Experience, over.Requisition ?? normal.Requisition);
    }

    // A mission's XP, for the player and for the weapon that earns.
    public long Earned(int difficulty, bool success, int objectives)
    {
        long won = For(difficulty).Experience;
        return (success ? won : won * LostPercent / 100) + (long)ObjectiveExperience * Math.Clamp(objectives, 0, MaxObjectives);
    }

    // A value equal to the default is dropped, so the file holds only changes.
    public void Set(int difficulty, DifficultyOverride value)
    {
        if (difficulty is < First or > Last) throw new ArgumentOutOfRangeException(nameof(difficulty));
        var normal = Default(difficulty);
        static int? Changed(int? value, int normal, int max) => value is { } v && Math.Clamp(v, 0, max) != normal ? Math.Clamp(v, 0, max) : null;
        overrides[difficulty] = new(Changed(value.Medals, normal.Medals, MissionRewardSettings.MaxMedals),
            Changed(value.Experience, normal.Experience, MissionRewardSettings.MaxExperience),
            Changed(value.Requisition, normal.Requisition, MissionRewardSettings.MaxRequisition));
    }

    public static HellForgeRewardTable Accelerated()
    {
        var table = new HellForgeRewardTable();
        for (var d = First; d <= Last; d++)
        {
            var reward = AcceleratedRewards[d - 1];
            table.Set(d, new(reward.Medals, reward.Experience, reward.Requisition));
        }
        return table;
    }

    public bool IsDefault => overrides.All(o => o.IsEmpty) && ObjectiveExperience == DefaultObjectiveExperience && LostPercent == DefaultLostPercent;

    internal static HellForgeRewardTable Read(JsonObject top, RewardReader read)
    {
        var table = new HellForgeRewardTable();
        foreach (var (level, node) in read.Difficulties(top["difficulties"], "difficulties"))
        {
            if (node is not JsonObject row) { read.Say($"D{level} has no values; skipped."); continue; }
            table.Set(level, new(read.Whole(row, "medals", "D" + level, MissionRewardSettings.MaxMedals),
                read.Whole(row, "experience", "D" + level, MissionRewardSettings.MaxExperience),
                read.Whole(row, "requisition", "D" + level, MissionRewardSettings.MaxRequisition)));
        }
        table.ObjectiveExperience = read.Whole(top, "objectiveExperience", "the", MaxObjectiveExperience) ?? DefaultObjectiveExperience;
        table.LostPercent = read.Whole(top, "lostMissionPercent", "the", MaxLostPercent) ?? DefaultLostPercent;
        return table;
    }

    internal void Write(JsonObject top)
    {
        var rows = new JsonObject();
        for (var d = First; d <= Last; d++)
        {
            var o = overrides[d];
            if (o.IsEmpty) continue;
            var row = new JsonObject();
            if (o.Medals is { } m) row["medals"] = m;
            if (o.Experience is { } x) row["experience"] = x;
            if (o.Requisition is { } r) row["requisition"] = r;
            rows[d.ToString(CultureInfo.InvariantCulture)] = row;
        }
        if (rows.Count > 0) top["difficulties"] = rows;
        if (ObjectiveExperience != DefaultObjectiveExperience) top["objectiveExperience"] = ObjectiveExperience;
        if (LostPercent != DefaultLostPercent) top["lostMissionPercent"] = LostPercent;
    }
}
