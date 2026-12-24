/* The players' weapons in the mission report (report_weapons.c), on a fake game: each player's loadout is found by their
 * slot's peer id, a player who left before the report was written keeps what was noted, an empty slot or an unknown
 * loadout adds nothing, and the fields go into the report's own entries. Included by stats_test.c. */
static struct { uint32_t entry; char name[16]; uint32_t value; } g_rwWrites[32];
static int g_rwWriteCount, g_rwEntries[RW_MAX_PLAYERS];

static void* RwMember(void* node, const char* name) { return strcmp(name, "participants") ? NULL : node; }
static void* RwElement(void* list, uint32_t index) { return &g_rwEntries[index]; }
static void RwNumber(void* node, const char* name, uint32_t value)
{
    g_rwWrites[g_rwWriteCount].entry = (uint32_t)((int*)node - g_rwEntries);
    snprintf(g_rwWrites[g_rwWriteCount].name, sizeof g_rwWrites[0].name, "%s", name);
    g_rwWrites[g_rwWriteCount++].value = value;
}

static void RwRecord(uint8_t* history, uint32_t r, uint64_t peer, uint32_t primary, uint32_t secondary, uint32_t throwable)
{
    uint8_t* record = history + (size_t)r * LS_RECORD;
    memcpy(record, &peer, 8);
    memcpy(record + LS_LOADOUT, &primary, 4);
    memcpy(record + LS_LOADOUT + RW_ENTRY, &secondary, 4);
    memcpy(record + LS_LOADOUT + 2 * RW_ENTRY, &throwable, 4);
}

static void RwPlayer(uint8_t* slots, uint8_t* results, uint32_t i, uint64_t peer, uint64_t account)
{
    memcpy(slots + RW_SLOT_PEER + (size_t)i * RW_SLOT, &peer, 8);
    memcpy(results + RW_RESULT_ACCOUNT + (size_t)i * RW_RESULT, &account, 8);
}

static int RwWrote(uint32_t entry, const char* name, uint32_t value)
{
    for (int i = 0; i < g_rwWriteCount; i++)
        if (g_rwWrites[i].entry == entry && !strcmp(g_rwWrites[i].name, name)) return g_rwWrites[i].value == value;
    return 0;
}

static void ReportWeaponsFixture(void)
{
    uint8_t* game = (uint8_t*)calloc(1, LS_HISTORY + 8);
    uint8_t* history = (uint8_t*)calloc(1, LS_RECORDS + 8);
    uint8_t* slots = (uint8_t*)calloc(1, 0x1000);
    uint8_t* results = (uint8_t*)calloc(1, 0x1000);
    void *api[0x200 / 8] = {0}, *engine[0x130 / 8] = {0};
    int root = 0;
    assert(game != NULL && history != NULL && slots != NULL && results != NULL);
    void* engineAt = engine;
    engine[0x128 / 8] = api;
    api[0x150 / 8] = (void*)RwMember; api[0x158 / 8] = (void*)RwElement; api[0xF8 / 8] = (void*)RwNumber;
    memcpy(game + RW_API, &engineAt, 8);
    memcpy(game + LS_HISTORY, &history, 8);
    memcpy(game + RW_SLOTS, &slots, 8);
    /* four players: the records are in another order than the slots, one has no secondary and one no record */
    uint32_t records = 3;
    memcpy(history + LS_RECORDS, &records, 4);
    RwRecord(history, 0, 102, 20, 21, 22);
    RwRecord(history, 1, 101, 10, 11, 12);
    RwRecord(history, 2, 103, 30, 0, 32);
    for (uint32_t i = 0; i < 4; i++) RwPlayer(slots, results, i, 101 + i, 7001 + i);
    ReportNotePlayers((uintptr_t)game, (uintptr_t)results);
    assert(g_reportPlayerCount == 4 && g_reportPlayers[0].weapons[1] == 11 && g_reportPlayers[1].weapons[1] == 21 && g_reportPlayers[3].weapons[0] == 0);

    /* they leave before the report is written: what was noted counts */
    memset(history, 0, LS_RECORDS + 8);
    memset(slots, 0, 0x1000);
    g_rwWriteCount = 0;
    assert(ReportAddWeapons((uintptr_t)game, &root, (uintptr_t)results) == 3 && g_rwWriteCount == 8);
    assert(RwWrote(0, "primaryWeapon", 10) && RwWrote(0, "secondaryWeapon", 11) && RwWrote(0, "throwable", 12));
    assert(RwWrote(1, "primaryWeapon", 20) && RwWrote(1, "secondaryWeapon", 21) && RwWrote(1, "throwable", 22));
    assert(RwWrote(2, "primaryWeapon", 30) && RwWrote(2, "throwable", 32) && !RwWrote(2, "secondaryWeapon", 0));

    /* the report names the players in another order, and one it never noted */
    RwPlayer(slots, results, 0, 0, 7002);
    RwPlayer(slots, results, 1, 0, 7009);
    RwPlayer(slots, results, 2, 0, 0);
    g_rwWriteCount = 0;
    assert(ReportAddWeapons((uintptr_t)game, &root, (uintptr_t)results) == 1 && RwWrote(0, "secondaryWeapon", 21));

    /* a next mission's players replace them; without a player table, an engine or a body nothing is added */
    uint64_t none = 0;
    memcpy(game + RW_SLOTS, &none, 8);
    ReportNotePlayers((uintptr_t)game, (uintptr_t)results);
    assert(g_reportPlayerCount == 0 && ReportAddWeapons((uintptr_t)game, &root, (uintptr_t)results) == 0);
    memcpy(game + RW_API, &none, 8);
    assert(ReportAddWeapons((uintptr_t)game, &root, (uintptr_t)results) == 0 && ReportAddWeapons((uintptr_t)game, NULL, (uintptr_t)results) == 0);
    free(results);
    free(slots);
    free(history);
    free(game);
}
