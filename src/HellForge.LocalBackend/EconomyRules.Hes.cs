using System.Collections.Immutable;

namespace HellForge.LocalBackend;

internal sealed partial record EconomyRules
{
    // A validated local overlay changes only known row values, stage medals and the civilian penalty.
    internal EconomyRules WithHesOverrides(IReadOnlyDictionary<long, (int X, int R)> rows,
        IReadOnlyDictionary<long, int> steps, int? civilianPenalty)
    {
        var changed = Rows.ToBuilder();
        foreach (var (id, value) in rows)
        {
            var old = changed[id];
            changed[id] = (value.X, value.R, old.D, old.M);
        }
        foreach (var (id, medals) in steps)
        {
            var old = changed[id];
            changed[id] = (old.X, old.R, old.D, medals);
        }
        return this with
        {
            Rows = changed.ToImmutable(),
            CivilianPenalty = civilianPenalty ?? CivilianPenalty,
        };
    }
}
