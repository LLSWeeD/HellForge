using HellForge.Core;

namespace HellForge.LocalBackend;

// The mission rewards the player chose (backend --mission-rewards <file>). The file is read again once its write time
// changes, so a hand edit of it counts without a restart; the results screen's prices are the ones from login.
public sealed class MissionRewardSource(string? path, Action<string> log)
{
    readonly object gate = new();
    MissionRewardSettings settings = new();
    DateTime stamp = DateTime.MinValue;
    bool loaded;

    public MissionRewardSettings Current
    {
        get
        {
            lock (gate)
            {
                var now = path != null && File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;
                if (loaded && now == stamp) return settings;
                (loaded, stamp) = (true, now);
                settings = MissionRewardSettings.Load(path, log);
                log(settings.IsDefault ? "Mission rewards: HellForge style, the defaults." :
                    $"Mission rewards: {(settings.Style == RewardStyle.HelldiversII ? "Helldivers II" : "HellForge")} style, with the player's settings.");
                return settings;
            }
        }
    }

    public void Note(string message) => log(message);
}
