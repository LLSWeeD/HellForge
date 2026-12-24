using HellForge.Core;

// Settings > Mission Rewards (HellForge.Core MissionRewardSettings): the defaults are the rules from before the setting,
// only changes reach the file, and a bad file never stops a mission from paying.
static class MissionRewardTests
{
    public static void Register(Action<string, Action> test, Action<bool, string> check, string root)
    {
        test("Mission rewards: the defaults are HellForge style with the old rules", () =>
        {
            var settings = new MissionRewardSettings();
            check(settings.IsDefault && settings.Style == RewardStyle.HellForge, "New settings have changes, or another style.");
            var table = settings.HellForge;
            check(table.For(1) == new DifficultyReward(2, 150, 200), $"D1 pays {table.For(1)}.");
            check(table.For(11) == new DifficultyReward(15, 2250, 2200), $"D11 pays {table.For(11)}.");
            check(table.For(0) == new DifficultyReward(2, 100, 200), "A mission without a difficulty pays differently.");
            check(table.Earned(1, true, 1) == 200 && table.Earned(1, false, 0) == 75 && table.Earned(8, true, 7) == 1350 && table.Earned(1, true, 99) == 1150,
                "A mission's XP is not the base, half when lost, and 50 per objective for 20 at most.");
            check(settings.OperationMedals(8, 3) == 24, "The planet card's medals changed.");
        });
        test("Mission rewards: Accelerated sets every difficulty and survives saving", () =>
        {
            var fast = HellForgeRewardTable.Accelerated();
            check(fast.For(1) == new DifficultyReward(2, 200, 800) && fast.For(4) == new DifficultyReward(8, 800, 3200) && fast.For(11) == new DifficultyReward(40, 5000, 20000),
                "An accelerated difficulty pays something else.");
            var again = MissionRewardSettings.Parse(new MissionRewardSettings { HellForge = fast }.ToJson());
            for (var d = 1; d <= 11; d++) check(again.HellForge.For(d) == fast.For(d), $"Accelerated D{d} did not survive saving.");
        });
        test("Mission rewards: the objective XP and the lost mission's share are the player's", () =>
        {
            var settings = new MissionRewardSettings();
            (settings.HellForge.ObjectiveExperience, settings.HellForge.LostPercent) = (75, 25);
            check(settings.HellForge.Earned(8, true, 2) == 1150 && settings.HellForge.Earned(8, false, 2) == 400, "The two values do not count.");
            var back = MissionRewardSettings.Parse(settings.ToJson());
            check(back.HellForge.ObjectiveExperience == 75 && back.HellForge.LostPercent == 25 && !back.IsDefault, "The two values did not survive saving.");
            settings.HellForge.LostPercent = 900;
            check(settings.HellForge.LostPercent == 100, "A lost mission can pay more than a won one.");
        });
        test("Mission rewards: Helldivers II style starts at the live game's values", () =>
        {
            var table = new HelldiversRewardTable();
            check(table.Price(RewardKind.MainObjective) == new RewardPrice(100, 500) && table.Price(RewardKind.TimeLeft) == new RewardPrice(1, 4) &&
                table.Price(RewardKind.MegaOutpost) == new RewardPrice(40, 200), "A price is not the live game's.");
            check(table.Multiplier(3) == 1.25m && table.Multiplier(10) == 4 && table.Multiplier(11) == 6, "A multiplier is something else.");
            check(table.Medals(10, 1) == 9 && table.Medals(10, 3) == 15 && table.Medals(10, 9) == 15 && table.Medals(1, 2) == 1 && table.Medals(11, 3) == 20, "The medals by mission are something else.");
            check(new MissionRewardSettings { Style = RewardStyle.HelldiversII }.OperationMedals(10, 3) == 36, "The planet card does not add up the missions' medals.");
        });
        test("Mission rewards: Helldivers II style's Accelerated sets multipliers, medals and four XP prices, and survives saving", () =>
        {
            var fast = HelldiversRewardTable.Accelerated();
            check(fast.Price(RewardKind.SmallOutpost) == new RewardPrice(10, 50) && fast.Price(RewardKind.MediumOutpost) == new RewardPrice(20, 100) &&
                fast.Price(RewardKind.LargeOutpost) == new RewardPrice(30, 150) && fast.Price(RewardKind.MegaOutpost) == new RewardPrice(40, 200) &&
                fast.Price(RewardKind.DiverExtracted) == new RewardPrice(10, 50) && fast.Price(RewardKind.MainObjective) == new RewardPrice(100, 500), "An accelerated price is something else.");
            var settings = new MissionRewardSettings { Style = RewardStyle.HelldiversII, Helldivers = fast };
            check(fast.Multiplier(1) == 1 && fast.Multiplier(2) == 1.5m && fast.Multiplier(7) == 4 && fast.Multiplier(11) == 10, "An accelerated multiplier is something else.");
            check(settings.OperationMedals(1, 1) == 2 && settings.OperationMedals(6, 3) == 46 && settings.OperationMedals(10, 3) == 105 && settings.OperationMedals(11, 3) == 150, "The accelerated medals are something else.");
            var again = MissionRewardSettings.Parse(settings.ToJson()).Helldivers;
            foreach (var kind in Enum.GetValues<RewardKind>()) check(again.Price(kind) == fast.Price(kind), $"The accelerated {kind} did not survive saving.");
            for (var d = 1; d <= 11; d++)
                check(again.Multiplier(d) == fast.Multiplier(d) && Enumerable.Range(1, 3).All(m => again.Medals(d, m) == fast.Medals(d, m)), $"Accelerated D{d} did not survive saving.");
        });
        test("Mission rewards: only changes are saved, both styles keep theirs, and the file is gone when none are left", () =>
        {
            var path = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "mission-rewards")).FullName, MissionRewardSettings.FileName);
            var settings = new MissionRewardSettings { Style = RewardStyle.HelldiversII };
            settings.HellForge.Set(10, new(Medals: 12, Experience: 1800, Requisition: 2000));
            settings.Helldivers.SetPrice(RewardKind.TimeLeft, 2, 4);
            settings.Helldivers.SetMultiplier(11, 4.5m);
            settings.Helldivers.SetMedals(10, 3, 16);
            settings.Save(path);
            var back = MissionRewardSettings.Load(path, problem => check(false, problem));
            check(back.Style == RewardStyle.HelldiversII, "The style was not saved.");
            check(back.HellForge.For(10) == new DifficultyReward(12, 1800, 2000) && back.HellForge.For(9) == HellForgeRewardTable.Default(9), "The other style's values were not kept.");
            check(back.Helldivers.Price(RewardKind.TimeLeft) == new RewardPrice(2, 4) && back.Helldivers.Multiplier(11) == 4.5m && back.Helldivers.Medals(10, 3) == 16 && back.Helldivers.Medals(10, 2) == 12,
                "A Helldivers II value did not survive saving.");
            check(!File.ReadAllText(path).Contains("\"requisition\""), "A value equal to its default was saved.");
            settings.Style = RewardStyle.HellForge;
            settings.HellForge.Set(10, new());
            settings.Helldivers.SetPrice(RewardKind.TimeLeft, null, null);
            settings.Helldivers.SetMultiplier(11, null);
            settings.Helldivers.SetMedals(10, 3, null);
            settings.Save(path);
            check(settings.IsDefault && !File.Exists(path), "The file stayed with every value at its default.");
        });
        test("Mission rewards: a bad file keeps the defaults for what it cannot read", () =>
        {
            var problems = new List<string>();
            var settings = MissionRewardSettings.Parse("""{"style":"other","difficulties":{"3":{"medals":99999,"experience":-5,"requisition":900},"12":{"medals":1},"x":{}}}""", problems.Add);
            check(settings.Style == RewardStyle.HellForge && settings.HellForge.For(3) == new DifficultyReward(MissionRewardSettings.MaxMedals, 300, 900), $"D3 pays {settings.HellForge.For(3)}.");
            check(problems.Count == 5, $"{problems.Count} problems were named: {string.Join(" | ", problems)}");
            problems.Clear();
            settings = MissionRewardSettings.Parse("""{"style":"helldivers2","helldivers2":{"prices":{"nope":{},"sideObjective":{"experience":60}},"multipliers":{"5":"two","6":2.5},"medals":{"9":[1,"x",3],"8":7}}}""", problems.Add);
            check(settings.Helldivers.Price(RewardKind.SideObjective) == new RewardPrice(60, 200) && settings.Helldivers.Multiplier(5) == 1.75m && settings.Helldivers.Multiplier(6) == 2.5m &&
                settings.Helldivers.Medals(9, 1) == 1 && settings.Helldivers.Medals(9, 2) == 11 && settings.Helldivers.Medals(9, 3) == 3, "What could be read does not count.");
            check(problems.Count == 4, $"{problems.Count} problems were named: {string.Join(" | ", problems)}");
            foreach (var text in new[] { "not json", "[]", "null", "", """{"style":"helldivers2","style":"helldivers2"}""", """{"difficulties":{"1":{"medals":5},"1":{"medals":6}}}""", """{"helldivers2":7}""" }) check(MissionRewardSettings.Parse(text, problems.Add).IsDefault, "A file that is not settings changed the rewards: " + text);
            check(MissionRewardSettings.Load(Path.Combine(root, "mission-rewards", "missing.json")).IsDefault, "A missing file changed the rewards.");
        });
    }
}
