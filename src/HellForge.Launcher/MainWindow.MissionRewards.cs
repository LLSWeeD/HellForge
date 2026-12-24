using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using HellForge.Core;

namespace HellForge.Launcher;

// MainWindow's Settings > MISSION REWARDS: two pages to flip between, HellForge Style Rewards and Helldivers II Style
// Rewards, each with its own values (MissionRewardSettings). The page shown is the one missions pay from. The boxes show
// the defaults until a value is changed; every change is saved at once, and mission-rewards.json keeps only changes.
public partial class MainWindow
{
    static readonly (RewardKind Kind, string Label)[] RewardPrices =
    [
        (RewardKind.MainObjective, "Main objective completed"),
        (RewardKind.SideObjective, "Each side objective"),
        (RewardKind.ScaledObjective, "Eradicate objective, per difficulty level"),
        (RewardKind.TimeLeft, "Each 1% of mission time left"),
        (RewardKind.DiverExtracted, "Each Helldiver extracted"),
        (RewardKind.SmallOutpost, "Each light outpost destroyed"),
        (RewardKind.MediumOutpost, "Each medium outpost destroyed"),
        (RewardKind.LargeOutpost, "Each heavy outpost destroyed"),
        (RewardKind.MegaOutpost, "Each mega nest or fortress destroyed")
    ];
    MissionRewardSettings rewards = new();
    // Fills every box from the settings; a box's own change while this runs is not the player's.
    readonly List<Action> showReward = [];
    bool showingRewards;

    string MissionRewardsFile => MissionRewardSettings.PathFor(paths.HostRoot);

    void InitializeMissionRewards()
    {
        BuildHellForgeRewards();
        BuildHelldiversRewards();
        HellForgeRewardsTab.Click += (_, _) => ChooseRewardStyle(RewardStyle.HellForge);
        HelldiversRewardsTab.Click += (_, _) => ChooseRewardStyle(RewardStyle.HelldiversII);
        StandardRewardsButton.Click += (_, _) => ChangeRewards(() => rewards.HellForge = new());
        AcceleratedRewardsButton.Click += (_, _) => ChangeRewards(() => rewards.HellForge = HellForgeRewardTable.Accelerated());
        HelldiversRealRewardsButton.Click += (_, _) => ChangeRewards(() => rewards.Helldivers = new());
        HelldiversAcceleratedRewardsButton.Click += (_, _) => ChangeRewards(() => rewards.Helldivers = HelldiversRewardTable.Accelerated());
        rewards = MissionRewardSettings.Load(MissionRewardsFile, message => Append(message, Red));
        ShowRewards();
    }

    void BuildHellForgeRewards()
    {
        RewardHeaders(HellForgeRewardsGrid, "", "Medals", "Mission XP", "Requisition");
        for (var d = MissionRewardSettings.FirstDifficulty; d <= MissionRewardSettings.LastDifficulty; d++)
        {
            var level = d;
            void Set(Func<DifficultyReward, DifficultyOverride> change) => rewards.HellForge.Set(level, change(rewards.HellForge.For(level)));
            RewardRow(HellForgeRewardsGrid, "D" + level,
                RewardBox(MissionRewardSettings.MaxMedals, 1, () => rewards.HellForge.For(level).Medals, v => Set(r => new((int?)v, r.Experience, r.Requisition))),
                RewardBox(MissionRewardSettings.MaxExperience, 50, () => rewards.HellForge.For(level).Experience, v => Set(r => new(r.Medals, (int?)v, r.Requisition))),
                RewardBox(MissionRewardSettings.MaxRequisition, 100, () => rewards.HellForge.For(level).Requisition, v => Set(r => new(r.Medals, r.Experience, (int?)v))));
        }
        RewardRow(HellForgeExtrasGrid, "XP for each completed objective",
            RewardBox(HellForgeRewardTable.MaxObjectiveExperience, 10, () => rewards.HellForge.ObjectiveExperience, v => rewards.HellForge.ObjectiveExperience = (int)(v ?? HellForgeRewardTable.DefaultObjectiveExperience)));
        RewardRow(HellForgeExtrasGrid, "Mission XP a lost mission pays, in %",
            RewardBox(HellForgeRewardTable.MaxLostPercent, 5, () => rewards.HellForge.LostPercent, v => rewards.HellForge.LostPercent = (int)(v ?? HellForgeRewardTable.DefaultLostPercent)));
    }

    void BuildHelldiversRewards()
    {
        RewardHeaders(HelldiversPricesGrid, "", "XP", "Requisition");
        foreach (var (kind, label) in RewardPrices)
            RewardRow(HelldiversPricesGrid, label,
                RewardBox(HelldiversRewardTable.MaxPrice, 5, () => rewards.Helldivers.Price(kind).Experience, v => rewards.Helldivers.SetPrice(kind, (int?)v, rewards.Helldivers.Price(kind).Requisition)),
                RewardBox(HelldiversRewardTable.MaxPrice, 10, () => rewards.Helldivers.Price(kind).Requisition, v => rewards.Helldivers.SetPrice(kind, rewards.Helldivers.Price(kind).Experience, (int?)v)));
        RewardHeaders(HelldiversLevelsGrid, "", "Multiplier", "Medals, mission 1", "Mission 2", "Mission 3");
        for (var d = MissionRewardSettings.FirstDifficulty; d <= MissionRewardSettings.LastDifficulty; d++)
        {
            var level = d;
            var boxes = new List<Control> { RewardBox(HelldiversRewardTable.MaxMultiplier, 0.25m, () => rewards.Helldivers.Multiplier(level), v => rewards.Helldivers.SetMultiplier(level, v), "0.##") };
            for (var m = 1; m <= HelldiversRewardTable.Missions(level); m++)
            {
                var mission = m;
                boxes.Add(RewardBox(MissionRewardSettings.MaxMedals, 1, () => rewards.Helldivers.Medals(level, mission), v => rewards.Helldivers.SetMedals(level, mission, (int?)v)));
            }
            RewardRow(HelldiversLevelsGrid, "D" + level, [.. boxes]);
        }
    }

    static void RewardHeaders(Grid grid, params string[] titles)
    {
        grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        for (var c = 0; c < titles.Length; c++)
            PlaceReward(grid, new TextBlock { Text = titles[c], FontWeight = FontWeight.SemiBold }, 0, c);
    }

    static void RewardRow(Grid grid, string label, params Control[] boxes)
    {
        var row = grid.RowDefinitions.Count;
        grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        PlaceReward(grid, new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap }, row, 0);
        for (var c = 0; c < boxes.Length; c++) PlaceReward(grid, boxes[c], row, c + 1);
    }

    static void PlaceReward(Grid grid, Control control, int row, int column)
    {
        Grid.SetRow(control, row);
        Grid.SetColumn(control, column);
        grid.Children.Add(control);
    }

    // A number box over one value. An emptied box (null) goes back to its default, and one holding what the settings do not
    // keep (a fraction) shows what was kept.
    NumericUpDown RewardBox(decimal maximum, decimal step, Func<decimal> get, Action<decimal?> set, string format = "0")
    {
        var box = new NumericUpDown { Minimum = 0, Maximum = maximum, Increment = step, FormatString = format, MinWidth = 110 };
        showReward.Add(() => box.Value = get());
        box.ValueChanged += (_, _) =>
        {
            if (showingRewards) return;
            set(box.Value);
            SaveRewards();
            if (box.Value != get()) ShowRewards();
        };
        return box;
    }

    void ChooseRewardStyle(RewardStyle style)
    {
        if (rewards.Style != style) ChangeRewards(() => rewards.Style = style);
    }

    void ChangeRewards(Action change)
    {
        change();
        SaveRewards();
        ShowRewards();
    }

    void ShowRewards()
    {
        showingRewards = true;
        try { foreach (var show in showReward) show(); }
        finally { showingRewards = false; }
        var helldivers = rewards.Style == RewardStyle.HelldiversII;
        HellForgeRewardsTab.Classes.Set("selected", !helldivers);
        HelldiversRewardsTab.Classes.Set("selected", helldivers);
        HellForgeRewardsPage.IsVisible = !helldivers;
        HelldiversRewardsPage.IsVisible = helldivers;
    }

    void SaveRewards()
    {
        try { rewards.Save(MissionRewardsFile); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Append("Could not save Mission Rewards: " + error.Message, Red); }
    }

    // The results screen's prices are read as the game logs in, so the rewards change between sessions only.
    void SetMissionRewardsLocked(bool locked)
    {
        MissionRewardsPanel.IsEnabled = !locked;
        MissionRewardsLockedText.IsVisible = locked;
    }
}
