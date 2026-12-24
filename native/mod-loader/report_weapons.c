/* Each player's weapons in the mission report. A player's "loadout" there names the primary only (twice), so HellForge adds
 * "primaryWeapon", "secondaryWeapon" and "throwable" to every player's entry: the loadout ids of what they had equipped as
 * the mission ended, left out when the slot is empty or the loadout is not known (docs/multiplayer-in-game.md). Included by
 * hellforge_modloader.c after loadout_scrub.c's LS_ offsets (live_content.c) and packages.c (PinMatches). */

/* game.dll 25480438. The mission's end gathers the results in RW_GATHER (rdx: the results). Player i has their account id
 * there (0 ends the list) and is the one in slot i of the player table, whose loadout record 0x1361F40 finds by peer id
 * (PlayerHistory, loadout_scrub.c). The weapons are noted right there, since a player may leave before the report is made. */
#define RW_GATHER 0x62EC20u
#define RW_WRITE 0x11E9680u
#define RW_SLOTS 0x3326468u
#define RW_SLOT_PEER 0x2C8u
#define RW_SLOT 0x38u
#define RW_RESULT_ACCOUNT 0x2C8u
#define RW_RESULT 0x40u
#define RW_ENTRY 0x60u /* a record's loadout: the primary, the secondary, the throwable (0x1751350 reads them so) */
/* RW_WRITE (rcx: the body's root node, r8: the results) writes the report in the same order, with the engine's node API: a
 * member by name +0x150, an element +0x158, a number +0xF8. Its caller sends the body after it, so the fields go in behind it. */
#define RW_API 0x3326308u
#define RW_MAX_PLAYERS 32u
#define RW_WEAPONS 3u

static const uint8_t kReportGatherPin[] = {0x48,0x8b,0xc4,0x48,0x89,0x58,0x08,0x55,0x56,0x57,0x41,0x54,0x41,0x55,0x41,0x56,0x41,0x57,0x48,0x81,0xec,0x50,0x0e,0x00,0x00};
static const uint8_t kReportWritePin[] = {0x48,0x89,0x5c,0x24,0x20,0x55,0x56,0x57,0x41,0x54,0x41,0x55,0x41,0x56,0x41,0x57,0x48,0x81,0xec,0x80,0x00,0x00,0x00};
/* what the offsets above were read from: the account's place, the slot's peer, a record's weapons, the report's players */
static const uint8_t kReportAccountPin[] = {0x48,0xc1,0xe1,0x06,0x80,0xbc,0x24,0xa1,0x00,0x00,0x00,0x00,0x48,0x89,0x84,0x39,0xc8,0x02,0x00,0x00};
static const uint8_t kReportSlotPin[] = {0x4d,0x6b,0xc5,0x38,0x4f,0x8b,0x84,0x38,0xc8,0x02,0x00,0x00};
static const uint8_t kReportRecordPin[] = {0x8b,0x01,0x48,0x8b,0xf9,0x48,0x8b,0x1d,0x72,0xba,0xd2,0x01,0x33,0xd2,0x41,0xb8,0x00,0x01,0x00,0x00,0x89,0x43,0x40,0x8b,0x41,0x60,0x89,0x43,0x44,0x8b,0x81,0xc0,0x00,0x00,0x00,0x89,0x43,0x48};
static const uint8_t kReportPlayersPin[] = {0x49,0x8d,0xb4,0x24,0xd4,0x02,0x00,0x00};
static const char* const kReportFields[RW_WEAPONS] = {"primaryWeapon", "secondaryWeapon", "throwable"};

typedef void (*ReportGatherFn)(uintptr_t missions, uintptr_t results, uintptr_t state);
typedef void (*ReportWriteFn)(void* root, const char* mission, uintptr_t results);
typedef void* (*ReportMemberFn)(void* node, const char* name);
typedef void* (*ReportElementFn)(void* list, uint32_t index);
typedef void (*ReportNumberFn)(void* node, const char* name, uint32_t value);
static ReportGatherFn g_reportGatherOriginal;
static ReportWriteFn g_reportWriteOriginal;
static int g_reportWeaponsState;
/* The players of the last results gathered, in their order: the account the report names, and their weapons. */
static struct { uint64_t account; uint32_t weapons[RW_WEAPONS]; } g_reportPlayers[RW_MAX_PLAYERS];
static uint32_t g_reportPlayerCount;

/* The weapons of the loadout record of peer; 0 when there is none. */
static int ReportLoadout(uintptr_t game, uint64_t peer, uint32_t weapons[RW_WEAPONS])
{
    uintptr_t history = 0;
    uint32_t records = 0;
    if (peer == 0 || SafeRead(game + LS_HISTORY, &history, 8) || history == 0 || SafeRead(history + LS_RECORDS, &records, 4)) return 0;
    for (uint32_t r = 0; r < records && r < LS_MAX_RECORDS; r++)
    {
        uintptr_t record = history + (uintptr_t)r * LS_RECORD;
        uint64_t owner = 0;
        if (SafeRead(record, &owner, 8) || owner != peer) continue;
        for (uint32_t w = 0; w < RW_WEAPONS; w++)
            if (SafeRead(record + LS_LOADOUT + (uintptr_t)w * RW_ENTRY, &weapons[w], 4)) return 0;
        return 1;
    }
    return 0;
}

static void ReportNotePlayers(uintptr_t game, uintptr_t results)
{
    uintptr_t slots = 0;
    g_reportPlayerCount = 0;
    if (results == 0 || SafeRead(game + RW_SLOTS, &slots, 8) || slots == 0) return;
    for (uint32_t i = 0; i < RW_MAX_PLAYERS; i++)
    {
        uint64_t account = 0, peer = 0;
        if (SafeRead(results + RW_RESULT_ACCOUNT + (uintptr_t)i * RW_RESULT, &account, 8) || account == 0) return;
        g_reportPlayers[i].account = account;
        if (SafeRead(slots + RW_SLOT_PEER + (uintptr_t)i * RW_SLOT, &peer, 8) || !ReportLoadout(game, peer, g_reportPlayers[i].weapons))
            memset(g_reportPlayers[i].weapons, 0, sizeof g_reportPlayers[i].weapons);
        g_reportPlayerCount = i + 1;
    }
}

/* The noted player whose account a report's entry i names: their own place first, as both lists have one order. */
static int ReportPlayerOf(uint32_t i, uint64_t account)
{
    if (i < g_reportPlayerCount && g_reportPlayers[i].account == account) return (int)i;
    for (uint32_t p = 0; p < g_reportPlayerCount; p++) if (g_reportPlayers[p].account == account) return (int)p;
    return -1;
}

typedef struct ReportNodes { ReportMemberFn member; ReportElementFn element; ReportNumberFn number; } ReportNodes;

static int ReportNodeApi(uintptr_t game, ReportNodes* nodes)
{
    uintptr_t engine = 0, api = 0;
    return !SafeRead(game + RW_API, &engine, 8) && engine != 0 && !SafeRead(engine + 0x128, &api, 8) && api != 0 && !SafeRead(api + 0x150, &nodes->member, 8) &&
        !SafeRead(api + 0x158, &nodes->element, 8) && !SafeRead(api + 0xF8, &nodes->number, 8) && nodes->member != NULL && nodes->element != NULL && nodes->number != NULL;
}

/* The weapons of noted player p go into the report's entry i: 1 when they were known. */
static uint32_t ReportAddPlayer(const ReportNodes* nodes, void* players, uint32_t i, int p)
{
    void* player = p >= 0 && g_reportPlayers[p].weapons[0] != 0 ? nodes->element(players, i) : NULL;
    if (player == NULL) return 0;
    for (uint32_t w = 0; w < RW_WEAPONS; w++)
        if (g_reportPlayers[p].weapons[w]) nodes->number(player, kReportFields[w], g_reportPlayers[p].weapons[w]);
    return 1;
}

static uint32_t ReportAddWeapons(uintptr_t game, void* root, uintptr_t results)
{
    ReportNodes nodes;
    if (root == NULL || results == 0 || !ReportNodeApi(game, &nodes)) return 0;
    void* players = nodes.member(root, "participants");
    uint32_t added = 0;
    for (uint32_t i = 0; players != NULL && i < RW_MAX_PLAYERS; i++)
    {
        uint64_t account = 0;
        if (SafeRead(results + RW_RESULT_ACCOUNT + (uintptr_t)i * RW_RESULT, &account, 8) || account == 0) break;
        added += ReportAddPlayer(&nodes, players, i, ReportPlayerOf(i, account));
    }
    return added;
}

static void ReportGatherDetour(uintptr_t missions, uintptr_t results, uintptr_t state)
{
    g_reportGatherOriginal(missions, results, state);
    ReportNotePlayers(ApiModuleBase("game.dll", NULL), results);
}

static void ReportWriteDetour(void* root, const char* mission, uintptr_t results)
{
    g_reportWriteOriginal(root, mission, results);
    uint32_t added = ReportAddWeapons(ApiModuleBase("game.dll", NULL), root, results);
    Note("mission report: the weapons of %u of %u players added", added, g_reportPlayerCount);
    for (uint32_t i = 0; i < g_reportPlayerCount; i++)
        Note("  player %u: primary %u, secondary %u, throwable %u", i + 1, g_reportPlayers[i].weapons[0], g_reportPlayers[i].weapons[1], g_reportPlayers[i].weapons[2]);
}

static int ReportWeaponsPins(uintptr_t game)
{
    return PinMatches(game + RW_GATHER, kReportGatherPin, sizeof kReportGatherPin) && PinMatches(game + RW_WRITE, kReportWritePin, sizeof kReportWritePin) &&
        PinMatches(game + 0x62EFB0u, kReportAccountPin, sizeof kReportAccountPin) && PinMatches(game + 0x62F007u, kReportSlotPin, sizeof kReportSlotPin) &&
        PinMatches(game + 0x175135Au, kReportRecordPin, sizeof kReportRecordPin) && PinMatches(game + 0x11E9B0Eu, kReportPlayersPin, sizeof kReportPlayersPin);
}

static void InstallReportWeapons(void)
{
    if (g_reportWeaponsState) return;
    uintptr_t game = ApiModuleBase("game.dll", NULL);
    g_reportWeaponsState = -1;
    if (strcmp(g_build, "25480438") || !game) return;
    if (!ReportWeaponsPins(game)) { Note("mission report: the players' weapons are not added; the report's code does not match the reviewed build"); return; }
    if (LoaderHook("mission results", game + RW_GATHER, (void*)ReportGatherDetour, (void**)&g_reportGatherOriginal) ||
        LoaderHook("mission report", game + RW_WRITE, (void*)ReportWriteDetour, (void**)&g_reportWriteOriginal))
    {
        Note("mission report: the players' weapons are not added; its functions could not be hooked");
        return;
    }
    g_reportWeaponsState = 1;
}
