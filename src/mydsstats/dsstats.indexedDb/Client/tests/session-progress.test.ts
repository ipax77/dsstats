import { afterEach, describe, expect, it, vi } from 'vitest';
import { closeDB, DB_NAME, openDB, STORES } from '../db-core';
import {
    refreshTrackedProfiles,
    getSessionReplays,
    saveReplayRatings,
    getSessionWindowSettings,
    getTrackedProfiles,
    saveReplayFull,
    saveSessionWindowSettings,
    saveTrackedProfiles
} from '../dsstatsDb';
import { SessionWindowSettingsDto, TrackedProfileDto } from '../dtos';
import { getTestReplay, getTestReplayList, getTestReplayMeta } from './replays.test';

async function saveGame(region: number, day: number, ids: number[]) {
    const replay = getTestReplay(region * 100 + day);
    replay.regionId = region;
    replay.gametime = new Date(Date.UTC(2026, 0, day)).toISOString();
    replay.players = ids.map((id, i) => ({
        ...replay.players[0],
        gamePos: i + 1,
        player: {
            ...replay.players[0].player,
            name: 'Player' + id + '-' + day,
            toonId: { region, realm: 1, id }
        }
    }));
    await saveReplayFull(replay.compatHash, replay, getTestReplayList(replay), getTestReplayMeta(replay));
}

describe('session progress helpers', () => {
    afterEach(async () => {
        vi.restoreAllMocks();
        closeDB();
        await new Promise<void>((resolve, reject) => {
            const deleteRequest = indexedDB.deleteDatabase(DB_NAME);
            deleteRequest.onsuccess = () => resolve();
            deleteRequest.onerror = () => reject(deleteRequest.error);
            deleteRequest.onblocked = () => reject('Database deletion blocked');
        });
    });

    it('indexes already decoded games on upgrade from version 9 without changing existing profiles', async () => {
        const saved = { name: 'EU', active: true, autoDetected: true, toonId: { region: 2, realm: 1, id: 8 } };
        await new Promise<void>((resolve, reject) => {
            const request = indexedDB.open(DB_NAME, 9);
            request.onupgradeneeded = () => {
                const db = request.result;
                db.createObjectStore(STORES.config).put([saved], 'trackedProfiles');
                const store = db.createObjectStore(STORES.replays, { keyPath: 'replayHash' });
                store.createIndex('gametime', 'gametime');
                for (let day = 1; day <= 5; day++) {
                    const replay = getTestReplay(day);
                    store.put({ ...replay, replayHash: replay.compatHash, players: replay.players.slice(0, 1) });
                }
            };
            request.onsuccess = () => {
                request.result.close();
                resolve();
            };
            request.onerror = () => reject(request.error);
        });

        const { profiles } = await refreshTrackedProfiles();
        expect(profiles).toEqual([
            saved,
            { name: 'PlayerOne', active: true, autoDetected: true, toonId: { region: 1, realm: 1, id: 1 } }
        ]);
    });

    it('stores tracked profiles and session window settings', async () => {
        const profiles: TrackedProfileDto[] = [{
            name: 'Main',
            active: true,
            autoDetected: true,
            toonId: {
                region: 1,
                realm: 1,
                id: 123
            }
        }];

        const settings: SessionWindowSettingsDto = {
            mode: 1,
            hours: 12,
            replayCount: 30,
            gameMode: 7
        };

        await saveTrackedProfiles(profiles);
        await saveSessionWindowSettings(settings);

        expect(await getTrackedProfiles()).toEqual(profiles);
        expect(await getSessionWindowSettings()).toEqual(settings);

        await saveSessionWindowSettings({ ...settings, ratingMode: 1 });
        closeDB();
        await openDB();
        expect(await getSessionWindowSettings()).toEqual({ ...settings, ratingMode: 1 });
    });

    it('detects profiles and reads newest-first session summaries without fetching full replays', async () => {
        const replay1 = getTestReplay(1);
        replay1.players[0].player.name = 'MainPlayer';
        replay1.players[0].player.toonId.id = 7;
        replay1.players[1].player.toonId.id = 101;
        replay1.gametime = '2026-04-12T11:00:00.000Z';

        const replay2 = getTestReplay(2);
        replay2.players[0].player.name = 'MainPlayer';
        replay2.players[0].player.toonId.id = 7;
        replay2.players[1].player.toonId.id = 102;
        replay2.gametime = '2026-04-12T10:30:00.000Z';

        const replay3 = getTestReplay(3);
        replay3.players[0].player.name = 'AltPlayer';
        replay3.players[0].player.toonId.id = 8;
        replay3.players[1].player.toonId.id = 103;
        replay3.gametime = '2026-04-12T08:00:00.000Z';

        for (const replay of [replay1, replay2, replay3]) {
            await saveReplayFull(replay.compatHash, replay, getTestReplayList(replay), getTestReplayMeta(replay));
        }

        const { profiles, regions: [{ candidates }] } = await refreshTrackedProfiles();
        expect(profiles).toEqual([]);
        expect(candidates[0].name).toBe('MainPlayer');
        expect(candidates[0].toonId.id).toBe(7);
        expect(candidates[0].count).toBe(2);

        const rating = { ratingType: 3, avgRating: 1500, leaverType: 0, isPreRating: false,
            expectedWinProbability: 0.5, replayPlayerRatings: [] };
        await saveReplayRatings(replay2.compatHash, [rating]);
        const reads = vi.spyOn(IDBObjectStore.prototype, 'get');
        const transactions = vi.spyOn(IDBDatabase.prototype, 'transaction');
        const recent = await getSessionReplays(2, null);
        expect(transactions).toHaveBeenCalledTimes(1);
        expect(recent.map(r => r.replayHash)).toEqual([replay1.compatHash, replay2.compatHash]);
        expect(recent[0].players).toEqual(replay1.players.map(p => ({ toonId: p.player.toonId, teamId: p.teamId })));
        expect(recent[0].cachedRatings).toEqual({ ratings: [], isComplete: false });
        expect(recent[1].tournamentEdition).toBe(true);
        expect(recent[1].cachedRatings).toEqual({ ratings: [rating], isComplete: true });
        expect(await getSessionReplays(1, replay2.gametime)).toEqual(recent);
        expect(reads.mock.contexts.some(s => s.name === STORES.replays)).toBe(false);
    });

    it('backfills only selected legacy lists once and preserves incomplete ratings', async () => {
        const db = await openDB();
        const older = getTestReplay(1);
        const newer = getTestReplay(2);
        const legacy = { replayHash: newer.compatHash, ratingType: 0, replayPlayerRatings: [] };
        await new Promise<void>((resolve, reject) => {
            const tx = db.transaction([STORES.lists, STORES.replays, STORES.ratings], 'readwrite');
            for (const replay of [older, newer]) {
                tx.objectStore(STORES.replays).put({ ...replay, replayHash: replay.compatHash });
                tx.objectStore(STORES.lists).put(getTestReplayList(replay));
            }
            tx.objectStore(STORES.ratings).put(legacy);
            tx.oncomplete = () => resolve();
            tx.onabort = () => reject(tx.error);
        });
        const reads = vi.spyOn(IDBObjectStore.prototype, 'get');
        const window = await getSessionReplays(1, null);
        expect(window).toHaveLength(1);
        expect(window[0].cachedRatings).toEqual({ ratings: [legacy], isComplete: false });
        expect(window[0].players[1]).toEqual({ toonId: newer.players[1].player.toonId, teamId: 2 });
        closeDB();
        expect(await getSessionReplays(1, null)).toEqual(window);
        expect(reads.mock.contexts.filter(s => s.name === STORES.replays)).toHaveLength(1);
    });

    it('skips tracked regions on Home while discovering a new region', async () => {
        await saveTrackedProfiles([{ name: 'Manual', active: true, autoDetected: false,
            toonId: { region: 2, realm: 1, id: 8 } }]);
        for (let day = 1; day <= 5; day++) {
            await saveGame(2, day, [8]);
            await saveGame(1, day, [7]);
        }
        const reads = vi.spyOn(IDBObjectStore.prototype, 'get');
        const result = await refreshTrackedProfiles(true);
        expect(result.profiles.map(p => p.toonId.id)).toEqual([8, 7]);
        expect(result.regions.map(r => r.region)).toEqual([1]);
        expect(reads.mock.contexts.filter(s => s.name === STORES.replays)).toHaveLength(5);
        reads.mockClear();
        expect((await refreshTrackedProfiles(true)).regions).toEqual([]);
        expect(reads.mock.contexts.filter(s => s.name === STORES.replays)).toHaveLength(0);
        expect((await refreshTrackedProfiles()).regions).toHaveLength(2);
    });

    it('uses the newest ten games per region even when all EU games are newer than NA', async () => {
        for (let day = 12; day >= 1; day--) {
            // Same numeric toon ID in both regions, different older leaders.
            await saveGame(2, day + 12, [day > 2 ? 7 : 8]);
            await saveGame(1, day, [day > 2 ? 7 : 9]);
        }

        const { profiles, regions } = await refreshTrackedProfiles();
        expect(regions).toHaveLength(2);
        for (const region of regions) {
            expect(region.replayCount).toBe(10);
            expect(region.candidates).toHaveLength(1);
            expect(region.candidates[0].count).toBe(10);
        }
        expect(profiles).toHaveLength(2);
        expect(profiles).toEqual(expect.arrayContaining([
            { name: 'Player7-24', active: true, autoDetected: true, toonId: { region: 2, realm: 1, id: 7 } },
            { name: 'Player7-12', active: true, autoDetected: true, toonId: { region: 1, realm: 1, id: 7 } }
        ]));
        expect(await getTrackedProfiles()).toEqual(profiles);
    });

    it.each([
        [4, 4, 1, false],  // too few replays
        [5, 4, 3, true],   // both thresholds exactly met
        [10, 7, 1, false], // insufficient participation
        [10, 8, 6, true],
        [10, 9, 8, false], // frequent teammate
        [10, 10, 10, false]
    ] as const)('checks %i games with %i leader and %i runner-up appearances', async (games, leader, runnerUp, qualifies) => {
        for (let day = 1; day <= games; day++) {
            await saveGame(1, day, [day <= leader ? 7 : 100 + day, day <= runnerUp ? 8 : 200 + day]);
        }
        const { profiles, regions } = await refreshTrackedProfiles();
        expect(regions[0].candidates.slice(0, 2).map(p => p.count)).toEqual([leader, runnerUp]);
        expect(profiles.map(p => p.toonId.id)).toEqual(qualifies ? [7] : []);
        expect(await getTrackedProfiles()).toEqual(profiles);
    });

    it('counts each toon once per game and keeps realms separate', async () => {
        for (let day = 1; day <= 5; day++) {
            const replay = getTestReplay(day);
            replay.players[1].player.toonId = { region: 1, realm: day <= 3 ? 1 : 2, id: 1 };
            await saveReplayFull(replay.compatHash, replay, getTestReplayList(replay), getTestReplayMeta(replay));
        }
        const { regions } = await refreshTrackedProfiles();
        expect(regions[0].candidates.map(c => [c.toonId.realm, c.count])).toEqual([[1, 5], [2, 2]]);
    });

    it('keeps disabled and manual profiles while filling missing regions only once', async () => {
        const manual = { name: 'Manual', active: false, autoDetected: false, toonId: { region: 2, realm: 1, id: 8 } };
        await saveTrackedProfiles([manual]);
        for (let day = 1; day <= 5; day++) {
            await saveGame(2, day, [7]);
            await saveGame(1, day, [9]);
        }
        await Promise.all([refreshTrackedProfiles(), refreshTrackedProfiles()]);
        expect(await getTrackedProfiles()).toEqual([
            manual,
            { name: 'Player9-5', active: true, autoDetected: true, toonId: { region: 1, realm: 1, id: 9 } }
        ]);
    });

    it('does not re-add a removed leader or promote the runner-up', async () => {
        for (let day = 1; day <= 5; day++) await saveGame(1, day, day === 5 ? [7] : [7, 8]);
        const { profiles } = await refreshTrackedProfiles();
        expect(profiles[0].toonId.id).toBe(7);
        await saveTrackedProfiles([]);
        closeDB();
        expect((await refreshTrackedProfiles()).profiles).toEqual([]);
        await saveTrackedProfiles([{ ...profiles[0], autoDetected: false }]);
        expect((await refreshTrackedProfiles()).profiles[0].autoDetected).toBe(false);
    });
});
