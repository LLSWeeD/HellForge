using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace HellForge.LocalBackend;

internal sealed record HesRulesDecision(EconomyRules Rules, bool Refuse);

// Local opt-in rules session: one document is compiled at backend start and saved hidden in the profile.
// Missions bind to that snapshot at Start, or on a guest before its first relay credit, and never re-evaluate
// against a later file or session. Bound missions keep working without the setting; corrupt state fails closed.
internal sealed class HesRulesRuntime
{
    internal const string Section = "hesRulesV1";
    internal const int SchemaVersion = 1;
    internal const int MaxMissions = 256;
    internal static readonly TimeSpan MissionRetention = TimeSpan.FromDays(60);
    enum Lookup { Unbound, Bound, Corrupt }

    readonly object gate = new();
    readonly ProfileStore profile;
    readonly string profileId;
    readonly HesRulesCompiled? session;
    readonly string? fileError;
    bool stateInvalid;
    string? stateError;
    long resolveCalls;
    long creditBindings;

    HesRulesRuntime(ProfileStore profile, string profileId, HesRulesCompiled? session, string? fileError)
    {
        this.profile = profile;
        this.profileId = profileId;
        this.session = session;
        this.fileError = fileError;
    }

    internal HesRulesCompiled? Snapshot => session;
    internal string SnapshotId => session?.Id ?? "";
    internal long ResolveCalls => Interlocked.Read(ref resolveCalls);
    internal long CreditBindings => Interlocked.Read(ref creditBindings);
    internal bool HasState { get; private set; }
    internal bool StateInvalid { get { lock (gate) return stateInvalid; } }
    internal string? FileError => fileError;
    internal string? Error { get { lock (gate) return stateInvalid ? stateError : fileError; } }
    internal bool Corrupt => StateInvalid || fileError != null;
    internal bool RecoveryOnly { get { lock (gate) return session == null && fileError == null && !stateInvalid && HasState; } }
    internal bool SessionActive => session != null && !StateInvalid;
    internal string Diagnostic
    {
        get
        {
            lock (gate)
                return $"mode={(stateInvalid ? "error" : session != null ? "active" : HasState ? "recovery" : "error")};" +
                    $"state={(stateInvalid ? "invalid" : HasState || session != null ? "ok" : "missing")};error={Error ?? "none"}";
        }
    }
    internal EconomyRules EffectiveRules => session != null && !StateInvalid ? session.Rules : EconomyRules.Hmo5;

    internal static HesRulesRuntime? Open(ProfileStore profile, string? path, out string? error)
    {
        error = null;
        var session = ParseSession(path, out var readError);
        var hasSection = profile.Current()["progression"]?[Section] != null;
        if (readError == null && session == null && !hasSection) return null;
        string profileId;
        try { profileId = profile.ProfileId; }
        catch (InvalidDataException)
        {
            error = "profile_identity";
            return new HesRulesRuntime(profile, "", session, readError ?? "profile_identity");
        }
        var runtime = new HesRulesRuntime(profile, profileId, session, readError);
        runtime.Initialise();
        error = runtime.Error;
        return runtime;
    }

    static HesRulesCompiled? ParseSession(string? path, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(path)) return null;
        var bytes = ReadBoundedFile(path, out error);
        if (bytes == null) return null;
        var text = DecodeRulesText(bytes, out error);
        if (error != null) return null;
        try { return HesRulesDocument.Parse(text); }
        catch (HesRulesException exception) { error = exception.Code; return null; }
    }

    static byte[]? ReadBoundedFile(string path, out string? error)
    {
        error = null;
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists) { error = "missing_file"; return null; }
            if (info.Length > HesRulesDocument.MaxBytes) { error = "too_large"; return null; }
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var buffer = new byte[HesRulesDocument.MaxBytes + 1];
            var total = 0;
            while (total < buffer.Length)
            {
                var read = stream.Read(buffer, total, buffer.Length - total);
                if (read == 0) break;
                total += read;
            }
            if (total > HesRulesDocument.MaxBytes) { error = "too_large"; return null; }
            return buffer[..total];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            error = "unreadable_file";
            return null;
        }
    }

    static string DecodeRulesText(byte[] data, out string? error)
    {
        error = null;
        var offset = data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF ? 3 : 0;
        try { return new UTF8Encoding(false, true).GetString(data, offset, data.Length - offset); }
        catch (DecoderFallbackException) { error = "invalid_json"; return ""; }
    }

    void MarkStateInvalid(string code)
    {
        stateInvalid = true;
        stateError ??= code;
    }

    void Initialise()
    {
        lock (gate)
        {
            var state = ReadState(out var missing, out var invalid);
            if (!missing && (invalid || state == null))
            {
                MarkStateInvalid("corrupt_state");
                return;
            }
            if (missing)
            {
                HasState = false;
                if (session == null) return; // configured-file error without saved state; no writes
                var fresh = FreshState(session);
                TryWrite((progression, _) =>
                {
                    if (progression[Section] != null) return false;
                    progression[Section] = fresh;
                    return true;
                });
                var confirmed = ReadState(out var missingNow, out var invalidNow);
                if (missingNow || invalidNow || confirmed == null || !HoldsSnapshot(confirmed, session.Id))
                {
                    MarkStateInvalid("persist_failed");
                    return;
                }
                HasState = true;
                return;
            }
            HasState = true;
            if (session == null) return; // recovery-only or configured-file error; saved state is kept as is
            var snapshots = state!["snapshots"]!.AsObject();
            if (snapshots.TryGetPropertyValue(session.Id, out var existing) && !VerifySnapshotNode(existing, session.Id))
            {
                // Never overwrite an existing snapshot with the same id: if it is damaged, fail closed.
                MarkStateInvalid("corrupt_snapshot");
                return;
            }
            if (HoldsSnapshot(state!, session.Id)) return;
            TryWrite((progression, inventory) =>
            {
                if (progression[Section] is not JsonObject live || !StateShapeValid(live, out var liveSnapshots, out _)) return false;
                if (liveSnapshots[session.Id] != null && !VerifySnapshotNode(liveSnapshots[session.Id], session.Id)) return false;
                liveSnapshots[session.Id] = session.NormalizedOverlay;
                live["activeSnapshotId"] = session.Id;
                if (live["missions"] is JsonObject liveMissions) PruneSnapshots(liveSnapshots, liveMissions, session.Id);
                return true;
            });
            var check = ReadState(out var missingCheck, out var invalidCheck);
            if (missingCheck || invalidCheck || check == null || !HoldsSnapshot(check, session.Id))
                MarkStateInvalid("persist_failed");
        }
    }

    JsonObject FreshState(HesRulesCompiled snapshot) => new()
    {
        ["schemaVersion"] = SchemaVersion,
        ["profileId"] = profileId,
        ["activeSnapshotId"] = snapshot.Id,
        ["snapshots"] = new JsonObject { [snapshot.Id] = snapshot.NormalizedOverlay },
        ["missions"] = new JsonObject(),
    };

    static bool StateShapeValid(JsonObject state, out JsonObject snapshots, out JsonObject missions)
    {
        snapshots = null!;
        missions = null!;
        if (state["schemaVersion"] is not JsonValue schemaValue || !schemaValue.TryGetValue<int>(out var schema) || schema != SchemaVersion ||
            state["profileId"] is not JsonValue profileValue || !profileValue.TryGetValue<string>(out _) ||
            state["activeSnapshotId"] is not JsonValue activeValue || !activeValue.TryGetValue<string>(out _)) return false;
        if (state["snapshots"] is not JsonObject liveSnapshots || state["missions"] is not JsonObject liveMissions) return false;
        foreach (var (id, node) in liveSnapshots)
            if (node is not JsonValue value || !value.TryGetValue<string>(out _) || !HesRulesRuntime.IsRulesId(id)) return false;
        foreach (var (mission, node) in liveMissions)
        {
            if (string.IsNullOrEmpty(mission) || node is not JsonObject item || item.Count != 2 ||
                item["snapshotId"] is not JsonValue snapshotValue || !snapshotValue.TryGetValue<string>(out var snapshotId) ||
                !IsRulesId(snapshotId) ||
                item["boundUtcTicks"] is not JsonValue ticksValue || !ticksValue.TryGetValue<long>(out var ticks) || ticks <= 0) return false;
        }
        snapshots = liveSnapshots;
        missions = liveMissions;
        return true;
    }

    static bool IsRulesId(string? id)
    {
        if (id is not { Length: 64 }) return false;
        foreach (var c in id)
            if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'))) return false;
        return true;
    }

    bool VerifySnapshotNode(JsonNode? node, string expectedId)
    {
        if (node is not JsonValue value || !value.TryGetValue<string>(out var document)) return false;
        try
        {
            var compiled = HesRulesDocument.Parse(document);
            return compiled.Id == expectedId;
        }
        catch (HesRulesException) { return false; }
    }

    bool HoldsSnapshot(JsonObject state, string id)
    {
        var snapshots = state["snapshots"]!.AsObject();
        if (snapshots[id] == null || !VerifySnapshotNode(snapshots[id], id)) return false;
        return state["activeSnapshotId"] is JsonValue active && active.TryGetValue<string>(out var value) && value == id;
    }

    JsonObject? ReadState(out bool missing, out bool invalid)
    {
        missing = false;
        invalid = false;
        var section = profile.Current()["progression"]?[Section];
        if (section == null)
        {
            missing = true;
            return null;
        }
        if (section is not JsonObject state)
        {
            invalid = true;
            return null;
        }
        if (!StateShapeValid(state, out _, out _) ||
            state["profileId"] is not JsonValue profileValue || !profileValue.TryGetValue<string>(out var storedProfile) || storedProfile != profileId)
        {
            invalid = true;
            return null;
        }
        return state;
    }

    bool TryWrite(Func<JsonObject, JsonArray, bool> edit)
    {
        try { return profile.TryChange(edit); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException) { return false; }
    }

    Lookup TryResolveBound(JsonObject state, string missionId, out EconomyRules rules)
    {
        rules = EconomyRules.Hmo5;
        var missions = state["missions"]!.AsObject();
        if (!missions.TryGetPropertyValue(missionId, out var node)) return Lookup.Unbound;
        if (node is not JsonObject item || item["snapshotId"] is not JsonValue idValue || !idValue.TryGetValue<string>(out var snapshotId) ||
            item["boundUtcTicks"] is not JsonValue ticksValue || !ticksValue.TryGetValue<long>(out _) ||
            state["snapshots"] is not JsonObject snapshots || snapshots[snapshotId] is not JsonValue documentValue ||
            !documentValue.TryGetValue<string>(out var document))
        {
            MarkStateInvalid("corrupt_snapshot");
            return Lookup.Corrupt;
        }
        try
        {
            var compiled = HesRulesDocument.Parse(document);
            if (compiled.Id != snapshotId) throw new HesRulesException("id_mismatch");
            rules = compiled.Rules;
            return Lookup.Bound;
        }
        catch (HesRulesException)
        {
            MarkStateInvalid("corrupt_snapshot");
            return Lookup.Corrupt;
        }
    }

    static bool MissionReferenced(JsonObject progression, string mission, long nowTicks) =>
        PendingReferences(progression, mission) ||
        ReceiptReferences(progression, mission, nowTicks) ||
        PaidMission(progression, mission);

    static bool PendingReferences(JsonObject progression, string mission)
    {
        if (progression[MissionRewardOutbox.Pending] is not JsonObject pending) return false;
        foreach (var (key, _) in pending)
            if (key.EndsWith("/" + mission, StringComparison.Ordinal)) return true;
        return false;
    }

    static bool ReceiptReferences(JsonObject progression, string mission, long nowTicks)
    {
        if (progression[MissionRewardOutbox.Receipts] is not JsonObject receipts) return false;
        foreach (var (key, value) in receipts)
        {
            if (key != mission && !key.StartsWith(mission + "/", StringComparison.Ordinal)) continue;
            if (value is JsonValue expiry && expiry.TryGetValue<long>(out var until) && until > nowTicks) return true;
        }
        return false;
    }

    static bool PaidMission(JsonObject progression, string mission)
    {
        if (progression["paidMissions"] is not JsonArray paid) return false;
        foreach (var item in paid)
            if (item is JsonValue id && id.TryGetValue<string>(out var paidId) && paidId == mission) return true;
        return false;
    }

    static bool PruneMissions(JsonObject progression, JsonObject missions, long nowTicks)
    {
        var cutoff = nowTicks - HesRulesRuntime.MissionRetention.Ticks;
        foreach (var mission in missions.Select(pair => pair.Key).ToArray())
        {
            if (missions[mission] is JsonObject item && item["boundUtcTicks"] is JsonValue ticksValue &&
                ticksValue.TryGetValue<long>(out var bound) && bound <= cutoff &&
                !MissionReferenced(progression, mission, nowTicks))
                missions.Remove(mission);
        }
        return missions.Count < MaxMissions;
    }

    static void PruneSnapshots(JsonObject snapshots, JsonObject missions, string activeId)
    {
        var used = new HashSet<string>(StringComparer.Ordinal) { activeId };
        foreach (var (_, node) in missions)
            if (node is JsonObject item && item["snapshotId"] is JsonValue value && value.TryGetValue<string>(out var id))
                used.Add(id);
        foreach (var id in snapshots.Select(pair => pair.Key).ToArray())
            if (!used.Contains(id)) snapshots.Remove(id);
    }

    bool TryBindLocked(ProfileStore store, string missionId, string snapshotId, out string? error)
    {
        error = null;
        if (stateInvalid || !ReferenceEquals(store, profile)) { error = "corrupt_state"; return false; }
        if (string.IsNullOrEmpty(missionId)) { error = "invalid_mission"; return false; }
        var state = ReadState(out var missing, out var invalid);
        if (missing || invalid || state == null) { MarkStateInvalid("corrupt_state"); error = "corrupt_state"; return false; }
        var snapshots = state["snapshots"]!.AsObject();
        if (snapshots[snapshotId] == null || !VerifySnapshotNode(snapshots[snapshotId], snapshotId))
        {
            MarkStateInvalid("corrupt_snapshot");
            error = "corrupt_snapshot";
            return false;
        }
        var missions = state["missions"]!.AsObject();
        if (missions.TryGetPropertyValue(missionId, out var bound))
            return ExistingBinding(bound, snapshotId, out error);
        var now = DateTime.UtcNow.Ticks;
        var capacity = true;
        var changed = TryWrite((progression, _) =>
        {
            var added = AddBinding(progression, snapshotId, missionId, now, out var full);
            if (!added && full) capacity = false;
            return added;
        });
        if (changed) return true;
        if (!capacity) { error = "mission_capacity"; return false; }
        return ConfirmBinding(missionId, snapshotId, out error);
    }

    static bool ExistingBinding(JsonNode? bound, string snapshotId, out string? error)
    {
        error = null;
        if (bound is JsonObject existing && existing["snapshotId"] is JsonValue idValue &&
            idValue.TryGetValue<string>(out var id) && id == snapshotId) return true;
        error = "mission_conflict";
        return false;
    }

    bool AddBinding(JsonObject progression, string snapshotId, string missionId, long now, out bool full)
    {
        full = false;
        if (progression[Section] is not JsonObject live || !StateShapeValid(live, out var liveSnapshots, out var liveMissions)) return false;
        if (liveSnapshots[snapshotId] == null || !VerifySnapshotNode(liveSnapshots[snapshotId], snapshotId)) return false;
        if (!PruneMissions(progression, liveMissions, now)) { full = true; return false; }
        if (liveMissions.ContainsKey(missionId)) return false;
        liveMissions[missionId] = new JsonObject { ["snapshotId"] = snapshotId, ["boundUtcTicks"] = now };
        if (live["activeSnapshotId"] is JsonValue activeValue && activeValue.TryGetValue<string>(out var activeId))
            PruneSnapshots(liveSnapshots, liveMissions, activeId);
        return true;
    }

    bool ConfirmBinding(string missionId, string snapshotId, out string? error)
    {
        error = null;
        var confirmed = ReadState(out var missing, out var invalid);
        if (!missing && !invalid && confirmed != null && SameBound(confirmed, missionId, snapshotId)) return true;
        MarkStateInvalid("persist_failed");
        error = "persist_failed";
        return false;
    }

    static bool SameBound(JsonObject state, string missionId, string snapshotId) =>
        state["missions"]?[missionId] is JsonObject stored && stored["snapshotId"] is JsonValue value &&
        value.TryGetValue<string>(out var id) && id == snapshotId;

    internal bool BindMission(ProfileStore store, string missionId)
    {
        lock (gate)
        {
            if (stateInvalid || !ReferenceEquals(store, profile)) return false;
            if (fileError != null) return false;
            if (session == null)
            {
                // Compatibility without HES: new local missions stay Hmo5; saved bound missions still resolve.
                var state = ReadState(out var missing, out var invalid);
                if (missing || invalid || state == null)
                {
                    MarkStateInvalid("corrupt_state");
                    return false;
                }
                return true;
            }
            return TryBindLocked(store, missionId, session.Id, out _);
        }
    }

    internal void Fault(string error)
    {
        lock (gate) MarkStateInvalid(error);
    }

    internal HesRulesDecision Resolve(ProfileStore store, string? missionId)
    {
        lock (gate)
        {
            Interlocked.Increment(ref resolveCalls);
            if (stateInvalid || !ReferenceEquals(store, profile)) return new(EconomyRules.Hmo5, true);
            var state = ReadState(out var missing, out var invalid);
            if (missing || invalid || state == null)
            {
                MarkStateInvalid("corrupt_state");
                return new(EconomyRules.Hmo5, true);
            }
            if (string.IsNullOrEmpty(missionId))
            {
                if (session != null || fileError != null) return new(EconomyRules.Hmo5, true);
                return new(EconomyRules.Hmo5, false);
            }
            var lookup = TryResolveBound(state, missionId, out var rules);
            if (lookup == Lookup.Bound) return new(rules, false);
            if (lookup == Lookup.Corrupt || stateInvalid) return new(EconomyRules.Hmo5, true);
            // Unbound local End: active HES requires Start; a configured-file error fails closed; recovery-only keeps Hmo5.
            if (fileError != null) return new(EconomyRules.Hmo5, true);
            if (session != null) return new(EconomyRules.Hmo5, true);
            return new(EconomyRules.Hmo5, false);
        }
    }

    internal HesRulesDecision ResolveForCredit(ProfileStore store, string? missionId)
    {
        lock (gate)
        {
            Interlocked.Increment(ref resolveCalls);
            if (stateInvalid || !ReferenceEquals(store, profile)) return new(EconomyRules.Hmo5, true);
            if (string.IsNullOrEmpty(missionId)) return new(EconomyRules.Hmo5, true);
            var state = ReadState(out var missing, out var invalid);
            if (missing || invalid || state == null)
            {
                MarkStateInvalid("corrupt_state");
                return new(EconomyRules.Hmo5, true);
            }
            var lookup = TryResolveBound(state, missionId, out var rules);
            if (lookup == Lookup.Bound) return new(rules, false);
            if (lookup == Lookup.Corrupt || stateInvalid) return new(EconomyRules.Hmo5, true);
            if (fileError != null) return new(EconomyRules.Hmo5, true);
            if (session != null) return BindCreditLocked(store, missionId);
            // No opt-in in this session: bound missions were handled above; a new unbound credit stays Hmo5.
            return new(EconomyRules.Hmo5, false);
        }
    }

    HesRulesDecision BindCreditLocked(ProfileStore store, string missionId)
    {
        if (!TryBindLocked(store, missionId, session!.Id, out var bindError))
        {
            if (bindError == "persist_failed" || stateInvalid) MarkStateInvalid(bindError ?? "bind_failed");
            return new(EconomyRules.Hmo5, true);
        }
        Interlocked.Increment(ref creditBindings);
        return new(session.Rules, false);
    }
}
