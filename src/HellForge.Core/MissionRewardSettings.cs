using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace HellForge.Core;

// What a finished mission pays (Settings > Mission Rewards), the player's to change. Two styles, each with its own values:
//   HellForge      a set amount per difficulty (HellForgeRewardTable), plus XP per completed objective.
//   Helldivers II  the live game's sum (HelldiversRewardTable): a price for each thing the mission report counts, times the
//                  difficulty's multiplier, and medals by difficulty and by the mission's place in its operation.
// Only the chosen style pays. mission-rewards.json holds only the changes, so a value left out follows the defaults.
public enum RewardStyle { HellForge, HelldiversII }

public sealed class MissionRewardSettings
{
    public const string FileName = "mission-rewards.json";
    public const int FirstDifficulty = 1, LastDifficulty = 11;
    // What a profile can hold; more of a reward does nothing.
    public const int MaxMedals = 250, MaxRequisition = 50_000, MaxExperience = 11_080_000;
    public const int MaxFileBytes = 64 * 1024;
    const string HelldiversName = "helldivers2", HellForgeName = "hellforge";

    public RewardStyle Style { get; set; } = RewardStyle.HellForge;
    public HellForgeRewardTable HellForge { get; set; } = new();
    public HelldiversRewardTable Helldivers { get; set; } = new();

    public static string PathFor(string hostRoot) => Path.Combine(hostRoot, FileName);

    public bool IsDefault => Style == RewardStyle.HellForge && HellForge.IsDefault && Helldivers.IsDefault;

    // The medals an operation pays when all its missions are won, for the planet card.
    public long OperationMedals(int difficulty, int missions)
    {
        var count = Math.Clamp(missions, 1, 16);
        return Style == RewardStyle.HellForge
            ? (long)HellForge.For(difficulty).Medals * count
            : Enumerable.Range(1, count).Sum(mission => (long)Helldivers.Medals(difficulty, mission));
    }

    // A bad value is reported and left at its default; the rest of the file still counts.
    public static MissionRewardSettings Load(string? path, Action<string>? problem = null)
    {
        if (path == null || !File.Exists(path)) return new();
        try
        {
            if (new FileInfo(path).Length > MaxFileBytes) { problem?.Invoke($"{FileName} is over {MaxFileBytes / 1024} KB; the defaults are used."); return new(); }
            return Parse(File.ReadAllText(path), problem);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { problem?.Invoke($"{FileName} not read ({error.Message}); the defaults are used."); return new(); }
    }

    public static MissionRewardSettings Parse(string json, Action<string>? problem = null)
    {
        try { return Read(JsonNode.Parse(json), problem); }
        // A repeated key is an ArgumentException, and it surfaces only when the object is read, so the reading is in the try too.
        catch (Exception error) when (error is JsonException or ArgumentException)
        {
            problem?.Invoke($"{FileName} is not valid JSON ({error.Message}); the defaults are used.");
            return new();
        }
    }

    static MissionRewardSettings Read(JsonNode? root, Action<string>? problem)
    {
        var settings = new MissionRewardSettings();
        if (root is not JsonObject top) { problem?.Invoke($"{FileName} is not an object of settings; the defaults are used."); return settings; }
        var read = new RewardReader(FileName, problem);
        if (top["style"] is { } style)
        {
            var name = style is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
            if (name == HelldiversName) settings.Style = RewardStyle.HelldiversII;
            else if (name != HellForgeName) read.Say($"\"style\" is not \"{HellForgeName}\" or \"{HelldiversName}\"; {HellForgeName} is used.");
        }
        settings.HellForge = HellForgeRewardTable.Read(top, read);
        if (top[HelldiversName] is not (null or JsonObject)) read.Say($"\"{HelldiversName}\" is not an object of settings; the defaults are used.");
        settings.Helldivers = HelldiversRewardTable.Read(top[HelldiversName] as JsonObject, read);
        return settings;
    }

    public string ToJson()
    {
        var top = new JsonObject();
        if (Style == RewardStyle.HelldiversII) top["style"] = HelldiversName;
        HellForge.Write(top);
        if (Helldivers.ToJson() is { } helldivers) top[HelldiversName] = helldivers;
        return top.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n";
    }

    // Through a temporary file, so a session that starts meanwhile never reads half of one.
    public void Save(string path)
    {
        if (IsDefault) { if (File.Exists(path)) File.Delete(path); return; }
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, ToJson());
        File.Move(temporary, path, overwrite: true);
    }
}

// Reads the file's numbers: one that is not a number from 0 is named and left out, one over its limit is capped.
sealed class RewardReader(string file, Action<string>? problem)
{
    public int? Whole(JsonObject row, string name, string where, int max)
    {
        if (row[name] is not { } node) return null;
        if (node is not JsonValue value || !value.TryGetValue<long>(out var number) || number < 0) { problem?.Invoke($"{file}: {where} {name} is not a whole number from 0; the default is used."); return null; }
        if (number > max) problem?.Invoke($"{file}: {where} {name} {number} is over {max}; {max} is used.");
        return (int)Math.Min(number, max);
    }

    public decimal? Number(JsonNode? node, string where, decimal max)
    {
        if (node is not JsonValue value || !value.TryGetValue<decimal>(out var number) || number < 0) { problem?.Invoke($"{file}: {where} is not a number from 0; the default is used."); return null; }
        if (number > max) problem?.Invoke($"{file}: {where} {number.ToString(CultureInfo.InvariantCulture)} is over {max}; {max} is used.");
        return Math.Min(number, max);
    }

    // The rows of an object keyed by difficulty, those that are not D1 to D11 named and skipped.
    public IEnumerable<(int Difficulty, JsonNode? Value)> Difficulties(JsonNode? node, string what)
    {
        if (node == null) yield break;
        if (node is not JsonObject rows) { problem?.Invoke($"{file}: \"{what}\" is not an object keyed by difficulty; the defaults are used."); yield break; }
        foreach (var (key, value) in rows)
        {
            if (int.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out var level) && level is >= MissionRewardSettings.FirstDifficulty and <= MissionRewardSettings.LastDifficulty) yield return (level, value);
            else problem?.Invoke($"{file}: {what}: \"{key}\" is not a difficulty from 1 to 11; skipped.");
        }
    }

    public void Say(string message) => problem?.Invoke($"{file}: {message}");
}
