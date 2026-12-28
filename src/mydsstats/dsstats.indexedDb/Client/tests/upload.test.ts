import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { closeDB, DB_NAME, openDB, STORES } from '../db-core';
import { addFallbackDirectoryFiles } from '../file-handle-repository';
import { saveBrawl, acceptedDigest, confirmMetadata, metadataBatch, metadataCheckpoint, metadataInventory, saveConfig, saveMetadata, exportUnuploadedReplays, exportUnuploadedReplays10, getAllReplayMatas, getReplayByHash, getReplaySpawnPlayback, markReplaysAsUploaded, pickDirectoryInit, saveReplayFull } from '../dsstatsDb';
import { shareLink } from '../../../../common/dsstats.weblib/wwwroot/js/replayShare.js';
import { getTestReplay, getTestReplayList, getTestReplayMeta } from './replays.test';

vi.mock("pako", () => ({
  gzip: (content: string | Uint8Array) =>
    typeof content === "string"
      ? new TextEncoder().encode(content)
      : new Uint8Array(content),
  ungzip: (binary: Uint8Array) => new TextDecoder().decode(binary),
}));

describe("dsstats IndexedDb Upload Flow", () => {
    beforeEach(async () => {
        await openDB();
    });

    afterEach(async () => {
        closeDB();
        await new Promise<void>((resolve, reject) => {
            const deleteRequest = indexedDB.deleteDatabase(DB_NAME);
            deleteRequest.onsuccess = () => resolve();
            deleteRequest.onerror = () => reject(deleteRequest.error);
            deleteRequest.onblocked = () => {
                console.warn("Database deletion blocked.");
                reject("Database deletion blocked");
            };
        });
    });


    it("skips missing or invalid timestamps and preserves fractional UTC ticks", async () => {
        const db = await openDB();
        const store = db.transaction(STORES.replays, "readwrite").objectStore(STORES.replays);
        const precise = "2026-07-26T22:25:34.08452Z";
        store.put({ replayHash: "missing" });
        store.put({ replayHash: "invalid", gametime: "invalid" });
        store.put({ replayHash: "valid", gametime: precise });
        expect(await getReplayByHash("missing")).toBeUndefined();
        expect(await getReplayByHash("invalid")).toBeUndefined();
        expect((await getReplayByHash("valid"))?.gametime).toBe(precise);
    });

    it("keeps per-hash receipts across reload and never infers old share keys", async () => {
        const first = getTestReplay(1), other = getTestReplay(2);
        const digest = "a".repeat(64);
        for (const replay of [first, other]) {
            await saveReplayFull(replay.compatHash, replay, getTestReplayList(replay),
                { ...getTestReplayMeta(replay), matchVersion: 1, matchDigest: digest });
        }
        expect(await acceptedDigest(first.compatHash)).toBeNull();
        await markReplaysAsUploaded([first.compatHash]);
        closeDB();
        expect(await acceptedDigest(first.compatHash)).toBe(digest);
        expect(await acceptedDigest(other.compatHash)).toBeNull();
    });

    it("skips a previously decoded replacement even when the older hash sorts last in IndexedDB", async () => {
        const file = new File(["replacement"], "replay.SC2Replay", { lastModified: 3000 });
        const root = await addFallbackDirectoryFiles([file], "replay");
        const [record] = await pickDirectoryInit("replay", root);
        for (const id of [2, 1]) {
            const replay = { ...getTestReplay(id), fileName: record.path };
            await saveReplayFull(replay.compatHash, replay, getTestReplayList(replay), {
                ...getTestReplayMeta(replay), size: id === 1 ? record.size : 100, lastModified: id === 1 ? record.lastModified : 1000,
            });
        }
        closeDB();
        expect(await pickDirectoryInit("replay", root)).toEqual([]);
        expect((await exportUnuploadedReplays()).hashes).toHaveLength(2);
    });

    it("keeps the receipt and pending metadata when a confirmed Commander replay is decoded again", async () => {
        const replay = { ...getTestReplay(), gameMode: 3, randomSeed: 0 };
        const hash = replay.compatHash;
        const digest = "a".repeat(64);
        const meta = { ...getTestReplayMeta(replay), matchVersion: 1, matchDigest: digest };
        await saveReplayFull(hash, replay, getTestReplayList(replay), meta);
        await markReplaysAsUploaded([hash]);
        await saveMetadata(hash, { gametime: replay.gametime, randomSeed: 0, recordingDurationMs: 800000 }, null);
        closeDB();

        const copy = { ...replay, fileName: "root/copy", recordingDurationMs: 800000 };
        await saveReplayFull(hash, copy, getTestReplayList(copy), {
            ...getTestReplayMeta(copy), size: 123, lastModified: 456,
        });
        closeDB();
        expect(await getAllReplayMatas()).toMatchObject([{
            filePath: "root/copy", size: 123, lastModified: 456, uploaded: 1, metadataPending: true,
        }]);
        expect(await acceptedDigest(hash)).toBe(digest);
        expect((await exportUnuploadedReplays()).hashes).toEqual([]);
    });

    it("exports only the new recording after rescanning confirmed replays with playback", async () => {
        const request = { appGuid: "test", appVersion: "test", requestNames: [], replays: [] };
        const sidecar = new Uint8Array([9, 8, 7]);
        async function save(id: number) {
            const replay = { ...getTestReplay(id), gameMode: 3, spawnPlayback: {
                available: true, formatVersion: 3, compression: 2, compressedLength: 3, uncompressedLength: 8, unitCount: 1,
            }};
            await saveReplayFull(replay.compatHash, replay, getTestReplayList(replay), getTestReplayMeta(replay), sidecar);
        }
        await save(1);
        await save(2);
        await markReplaysAsUploaded((await exportUnuploadedReplays10(request)).hashes);
        closeDB();
        await save(1);
        await save(2);
        await save(3);
        const next = await exportUnuploadedReplays10(request);
        expect(next.hashes).toEqual([getTestReplay(3).compatHash]);
        expect(next.sidecars.map(s => s.replayHash)).toEqual(next.hashes);
    });

    it.each([{ duration: 900 }, { winnerTeam: 2 }, { randomSeed: 0 }, { recordingDurationMs: 800000 },
        { gametime: "2025-08-19T21:30:46.536566Z" }])("queues changed recording data with the same hash: %o", async change => {
        const replay = { ...getTestReplay(), gameMode: 3, winnerTeam: 0 };
        const hash = replay.compatHash;
        await saveReplayFull(hash, replay, getTestReplayList(replay), {
            ...getTestReplayMeta(replay), uploaded: 1, matchVersion: 1, matchDigest: "a".repeat(64),
        });
        const updated = { ...replay, ...change };
        await saveReplayFull(hash, updated, getTestReplayList(updated), getTestReplayMeta(updated));
        expect(await acceptedDigest(hash)).toBeNull();
        expect((await exportUnuploadedReplays()).hashes).toEqual([hash]);
    });

    it("queues new or changed playback and retains good playback on a failed re-decode", async () => {
        const replay = getTestReplay();
        const hash = replay.compatHash;
        await saveReplayFull(hash, replay, getTestReplayList(replay), getTestReplayMeta(replay));
        await markReplaysAsUploaded([hash]);
        replay.spawnPlayback = {
            available: true, formatVersion: 3, compression: 2, compressedLength: 3, uncompressedLength: 8, unitCount: 1,
        };
        await saveReplayFull(hash, replay, getTestReplayList(replay), getTestReplayMeta(replay), new Uint8Array([9, 8, 7]));
        expect((await exportUnuploadedReplays()).hashes).toEqual([hash]);
        await markReplaysAsUploaded([hash]);
        await saveReplayFull(hash, getTestReplay(), getTestReplayList(replay), getTestReplayMeta(replay));
        expect((await exportUnuploadedReplays()).hashes).toEqual([]);
        expect((await getReplayByHash(hash))?.spawnPlayback?.available).toBe(true);
        expect(Array.from((await getReplaySpawnPlayback(hash))!)).toEqual([9, 8, 7]);
        await saveReplayFull(hash, replay, getTestReplayList(replay), getTestReplayMeta(replay), new Uint8Array([9, 8, 6]));
        expect((await exportUnuploadedReplays()).hashes).toEqual([hash]);
    });

    it("backfills Brawl locally without changing upload, seed sync or sharing state", async () => {
        const first = getTestReplay(1);
        first.gameMode = 1;
        first.randomSeed = 42;
        first.recordingDurationMs = 900000;
        const hash = first.compatHash;
        const meta = { ...getTestReplayMeta(first), matchVersion: 1, matchDigest: "a".repeat(64), uploaded: 1 };
        await saveReplayFull(hash, first, getTestReplayList(first), meta);
        await metadataCheckpoint({ lastHash: hash }, true);
        expect((await metadataInventory([])).progress).toBeUndefined();
        expect((await metadataInventory([], true)).eligible).toEqual([hash]);
        expect((await metadataInventory([first.fileName], true)).eligible).toEqual([]);
        const picks = [{ name: "Fire", gameLoop: 123 }, { name: "Fire", gameLoop: 190 }];
        const update = { ...first, brawlModifiers: ["Aura", "Aura", "Aura"],
            players: first.players.map((p, i) => ({ toonId: p.player.toonId, auraPicks: i ? [] : picks })).reverse() };
        expect(await saveBrawl(hash, { ...update, randomSeed: 43 })).toBe(false);
        expect(await saveBrawl(hash, update)).toBe(true);
        expect(await saveBrawl(hash, update)).toBe(false);
        await saveReplayFull(hash, first, getTestReplayList(first), getTestReplayMeta(first));
        closeDB();
        expect((await getReplayByHash(hash))?.players[0].auraPicks).toEqual(picks);
        const extended = getTestReplay(1);
        extended.gameMode = 1;
        extended.brawlModifiers = update.brawlModifiers;
        extended.players[0].auraPicks = [...picks, { name: "Life", gameLoop: 300 }];
        const conflict = structuredClone(extended);
        conflict.players[0].auraPicks![0].name = "Force";
        conflict.players[1].auraPicks = picks;
        await saveReplayFull(hash, conflict, getTestReplayList(conflict), getTestReplayMeta(conflict));
        expect((await getReplayByHash(hash))?.players[1].auraPicks).toEqual([]);
        await saveReplayFull(hash, extended, getTestReplayList(extended), getTestReplayMeta(extended));
        expect((await getReplayByHash(hash))?.players[0].auraPicks).toEqual(extended.players[0].auraPicks);
        expect((await metadataInventory([], true)).eligible).toEqual([]);
        expect((await metadataInventory([])).pending).toEqual([]);
        expect(await acceptedDigest(hash)).toBe(meta.matchDigest);
        expect((await exportUnuploadedReplays()).hashes).toEqual([]);
    });

    it("backfills in place, treats zero as a seed and retries only unconfirmed metadata", async () => {
        const first = getTestReplay(1), other = getTestReplay(2);
        for (const replay of [first, other]) {
            await saveReplayFull(replay.compatHash, replay, getTestReplayList(replay), getTestReplayMeta(replay));
        }
        await markReplaysAsUploaded([first.compatHash]);
        expect((await metadataInventory([first.fileName])).eligible).toHaveLength(0);
        expect((await metadataInventory([])).uploaded).toBe(1);
        for (const replay of [first, other]) {
            expect(await saveMetadata(replay.compatHash,
                { gametime: replay.gametime, randomSeed: 0, recordingDurationMs: 900000 }, null)).toBe(true);
        }
        await metadataCheckpoint({ lastHash: first.compatHash });
        closeDB();
        const state = await metadataInventory([]);
        expect(state.eligible).toEqual([]);
        expect(state.pending).toEqual([first.compatHash]);
        expect(state.progress.lastHash).toBe(first.compatHash);
        expect((await getReplayByHash(first.compatHash))?.gametime).toBe(first.gametime);
        expect((await getReplayByHash(first.compatHash))?.players).toEqual(first.players);
        const hashes = [first.compatHash, other.compatHash];
        await saveConfig({ uploadCredential: false } as any);
        expect(await metadataBatch(hashes)).toEqual([]);
        await saveConfig({ uploadCredential: true } as any);
        const batch = await metadataBatch(hashes);
        expect(batch).toEqual([{ hash: first.compatHash, gametime: first.gametime, randomSeed: 0, recordingDurationMs: 900000 }]);
        await confirmMetadata([{ ...batch[0], digest: "b".repeat(64) }]);
        expect(await metadataBatch(hashes)).toEqual([]);
        expect((await exportUnuploadedReplays()).hashes).toEqual([other.compatHash]);
    });

    it("respects cancelled device shares and handles unavailable clipboards", async () => {
        const share = vi.fn().mockRejectedValue({ name: "AbortError" });
        vi.stubGlobal("navigator", { share });
        try {
            expect(await shareLink("https://example.test", false)).toBe("cancelled");
            expect(await shareLink("https://example.test", true)).toBe("manual");
            expect(share).toHaveBeenCalledOnce();
        } finally { vi.unstubAllGlobals(); }
    });

    it("should export only unuploaded replays", async () => {
        const replay1 = getTestReplay();
        const meta1 = getTestReplayMeta(replay1);

        // mark both as not uploaded
        meta1.uploaded = 0;

        await saveReplayFull(replay1.compatHash, replay1, getTestReplayList(replay1), meta1);

        const exported = await exportUnuploadedReplays();
        expect(exported.hashes.length).toBe(1);
        expect(exported.hashes).toContain(replay1.compatHash);
        expect(exported.payload).toBeDefined();
    });

    it("should preserve replay-player compat hashes in exported replays", async () => {
        const replay = getTestReplay();
        const meta = getTestReplayMeta(replay);
        meta.uploaded = 0;

        await saveReplayFull(replay.compatHash, replay, getTestReplayList(replay), meta);

        const exported = await exportUnuploadedReplays();
        const exportedReplays = JSON.parse(atob(exported.payload));

        expect(exportedReplays[0].players.map((player: { compatHash?: string }) => player.compatHash)).toEqual(
            replay.players.map(player => player.compatHash)
        );
    });

    it("should preserve the lobby seed and player compat hashes in upload request exports", async () => {
        const replay = getTestReplay();
        replay.randomSeed = 4294967295;
        const meta = getTestReplayMeta(replay);
        meta.uploaded = 0;

        await saveReplayFull(replay.compatHash, replay, getTestReplayList(replay), meta);

        const exported = await exportUnuploadedReplays10({
            appGuid: "test-app",
            appVersion: "1.0.0",
            requestNames: [],
            replays: []
        });
        const uploadRequest = JSON.parse(new TextDecoder().decode(exported.payload));

        expect(uploadRequest.replays[0].randomSeed).toBe(4294967295);
        expect(uploadRequest.replays[0].players.map((player: { compatHash?: string }) => player.compatHash)).toEqual(
            replay.players.map(player => player.compatHash)
        );
    });

    it("should mark matching request name players as uploaders only in upload request exports", async () => {
        const replay = getTestReplay();
        const meta = getTestReplayMeta(replay);
        meta.uploaded = 0;

        await saveReplayFull(replay.compatHash, replay, getTestReplayList(replay), meta);

        const requestNames = [
            {
                name: "PlayerOne",
                toonId: replay.players[0].player.toonId.id,
                regionId: replay.players[0].player.toonId.region,
                realmId: replay.players[0].player.toonId.realm
            }
        ];
        const exported = await exportUnuploadedReplays10({
            appGuid: "test-app",
            appVersion: "1.0.0",
            requestNames,
            replays: []
        });
        const uploadRequest = JSON.parse(new TextDecoder().decode(exported.payload));
        const exportedReplay = uploadRequest.replays[0];

        expect(uploadRequest.requestNames).toEqual(requestNames);
        expect(exportedReplay.players[0].isUploader).toBe(true);
        expect(exportedReplay.players[1].isUploader).toBe(false);

        const storedReplay = await getReplayByHash(replay.compatHash);
        expect(storedReplay?.players.map(player => player.isUploader)).toEqual([false, false]);
    });

    it("should Brotli-compress raw spawn playback sidecars before upload request exports", async () => {
        const replay = getTestReplay();
        const meta = getTestReplayMeta(replay);
        const rawSidecar = new Uint8Array([0x44, 0x53, 0x50, 0x42, 1, 2, 3, 4]);
        meta.uploaded = 0;
        replay.spawnPlayback = {
            available: true,
            formatVersion: 3,
            compression: 1,
            compressedLength: rawSidecar.length,
            uncompressedLength: rawSidecar.length,
            unitCount: 1,
        };

        await saveReplayFull(replay.compatHash, replay, getTestReplayList(replay), meta, rawSidecar);

        const storedReplay = await getReplayByHash(replay.compatHash);
        expect(storedReplay?.spawnPlayback?.compression).toBe(1);
        expect(storedReplay?.spawnPlayback?.compressedLength).toBe(3);
        expect(storedReplay?.spawnPlayback?.uncompressedLength).toBe(rawSidecar.length);

        const exported = await exportUnuploadedReplays10({
            appGuid: "test-app",
            appVersion: "1.0.0",
            requestNames: [],
            replays: []
        });

        expect(exported.sidecars.length).toBe(1);
        expect(exported.sidecars[0].compression).toBe(1);
        expect(exported.sidecars[0].compressedLength).toBe(3);
        expect(exported.sidecars[0].uncompressedLength).toBe(rawSidecar.length);
        expect(Array.from(exported.sidecars[0].payload)).toEqual([7, 8, 9]);
    });

    it("should preserve existing gzip spawn playback sidecars in upload request exports", async () => {
        const replay = getTestReplay();
        const meta = getTestReplayMeta(replay);
        const gzipSidecar = new Uint8Array([9, 8, 7]);
        meta.uploaded = 0;
        replay.spawnPlayback = {
            available: true,
            formatVersion: 3,
            compression: 2,
            compressedLength: gzipSidecar.length,
            uncompressedLength: 8,
            unitCount: 1,
        };

        await saveReplayFull(replay.compatHash, replay, getTestReplayList(replay), meta, gzipSidecar);

        const exported = await exportUnuploadedReplays10({
            appGuid: "test-app",
            appVersion: "1.0.0",
            requestNames: [],
            replays: []
        });

        expect(exported.sidecars.length).toBe(1);
        expect(exported.sidecars[0].compression).toBe(2);
        expect(exported.sidecars[0].compressedLength).toBe(gzipSidecar.length);
        expect(exported.sidecars[0].uncompressedLength).toBe(8);
        expect(Array.from(exported.sidecars[0].payload)).toEqual([9, 8, 7]);
    });

    it("should export a bounded newest-first upload request with matching sidecars", async () => {
        for (let id = 1; id <= 3; id++) {
            const replay = getTestReplay(id);
            const meta = getTestReplayMeta(replay);
            const gzipSidecar = new Uint8Array([id, id + 1, id + 2]);
            meta.uploaded = 0;
            replay.spawnPlayback = {
                available: true,
                formatVersion: 3,
                compression: 2,
                compressedLength: gzipSidecar.length,
                uncompressedLength: 8,
                unitCount: id,
            };

            await saveReplayFull(replay.compatHash, replay, getTestReplayList(replay), meta, gzipSidecar);
        }

        const exported = await exportUnuploadedReplays10({
            appGuid: "test-app",
            appVersion: "1.0.0",
            requestNames: [],
            replays: []
        }, 2);
        const uploadRequest = JSON.parse(new TextDecoder().decode(exported.payload));

        expect(exported.hashes).toEqual([getTestReplay(3).compatHash, getTestReplay(2).compatHash]);
        expect(uploadRequest.replays.map((replay: { compatHash: string }) => replay.compatHash)).toEqual(exported.hashes);
        expect(exported.sidecars.map(sidecar => sidecar.replayHash)).toEqual(exported.hashes);
        expect(exported.sidecars.map(sidecar => sidecar.partName)).toEqual(["sidecar-0", "sidecar-1"]);
        expect(exported.sidecars.map(sidecar => Array.from(sidecar.payload))).toEqual([[3, 4, 5], [2, 3, 4]]);
    });

    it("should not store zero-unit spawn playback sidecars", async () => {
        const replay = getTestReplay();
        const meta = getTestReplayMeta(replay);
        const sidecar = new Uint8Array([9, 8, 7]);
        meta.uploaded = 0;
        replay.spawnPlayback = {
            available: true,
            formatVersion: 3,
            compression: 2,
            compressedLength: sidecar.length,
            uncompressedLength: 8,
            unitCount: 0,
        };

        await saveReplayFull(replay.compatHash, replay, getTestReplayList(replay), meta, sidecar);

        const storedReplay = await getReplayByHash(replay.compatHash);
        const storedSidecar = await getReplaySpawnPlayback(replay.compatHash);
        expect(storedReplay?.spawnPlayback).toBeUndefined();
        expect(storedSidecar).toBeUndefined();

        const warnSpy = vi.spyOn(console, "warn").mockImplementation(() => undefined);
        let exported;
        try {
            exported = await exportUnuploadedReplays10({
                appGuid: "test-app",
                appVersion: "1.0.0",
                requestNames: [],
                replays: []
            });
            expect(warnSpy).not.toHaveBeenCalled();
        } finally {
            warnSpy.mockRestore();
        }

        const uploadRequest = JSON.parse(new TextDecoder().decode(exported.payload));
        expect(exported.hashes).toEqual([replay.compatHash]);
        expect(exported.sidecars).toEqual([]);
        expect(uploadRequest.replays[0].compatHash).toBe(replay.compatHash);
        expect(uploadRequest.replays[0].spawnPlayback).toBeUndefined();
    });

    it("should not store spawn playback sidecars for ineligible replay shapes", async () => {
        const replay = getTestReplay();
        const meta = getTestReplayMeta(replay);
        const sidecar = new Uint8Array([9, 8, 7]);
        meta.uploaded = 0;
        replay.duration = 300;
        replay.spawnPlayback = {
            available: true,
            formatVersion: 3,
            compression: 2,
            compressedLength: sidecar.length,
            uncompressedLength: 8,
            unitCount: 1,
        };

        await saveReplayFull(replay.compatHash, replay, getTestReplayList(replay), meta, sidecar);

        expect((await getReplayByHash(replay.compatHash))?.spawnPlayback).toBeUndefined();
        expect(await getReplaySpawnPlayback(replay.compatHash)).toBeUndefined();
    });

    it("should skip legacy malformed sidecars without blocking replay upload exports", async () => {
        const replay = getTestReplay();
        const meta = getTestReplayMeta(replay);
        const sidecar = new Uint8Array([9, 8, 7]);
        meta.uploaded = 0;

        await saveReplayFull(replay.compatHash, replay, getTestReplayList(replay), meta);
        await putLegacySpawnPlayback(replay.compatHash, {
            available: true,
            formatVersion: 3,
            compression: 2,
            compressedLength: sidecar.length,
            uncompressedLength: 8,
            unitCount: 0,
        }, sidecar);

        const warnSpy = vi.spyOn(console, "warn").mockImplementation(() => undefined);
        let exported;
        let warning = "";
        try {
            exported = await exportUnuploadedReplays10({
                appGuid: "test-app",
                appVersion: "1.0.0",
                requestNames: [],
                replays: []
            });
            expect(warnSpy).toHaveBeenCalledOnce();
            warning = warnSpy.mock.calls[0][0] as string;
        } finally {
            warnSpy.mockRestore();
        }
        const uploadRequest = JSON.parse(new TextDecoder().decode(exported.payload));

        expect(exported.hashes).toEqual([replay.compatHash]);
        expect(exported.sidecars).toEqual([]);
        expect(uploadRequest.replays[0].compatHash).toBe(replay.compatHash);
        expect(uploadRequest.replays[0].spawnPlayback).toBeUndefined();
        expect(warning).toContain(`Skipping spawn playback sidecar for ${replay.compatHash}: invalid metadata.`);
        expect(warning).toContain(`fileName=${replay.fileName}`);
        expect(warning).toContain(`title=${replay.title}`);
        expect(warning).toContain(`duration=${replay.duration}`);
        expect(warning).toContain(`playerCount=${replay.players.length}`);
        expect(warning).toContain("available=true");
        expect(warning).toContain("compression=2");
        expect(warning).toContain("formatVersion=3");
        expect(warning).toContain("compressedLength=3");
        expect(warning).toContain("payloadLength=3");
        expect(warning).toContain("uncompressedLength=8");
        expect(warning).toContain("unitCount=0");
    });

    it("should not export uploaded replays", async () => {
        const replay = getTestReplay();
        const meta = getTestReplayMeta(replay);
        meta.uploaded = 1; // already uploaded
        await saveReplayFull(replay.compatHash, replay, getTestReplayList(replay), meta);

        const exported = await exportUnuploadedReplays();
        expect(exported.hashes.length).toBe(0);
    });

    it("should mark replays as uploaded", async () => {
        const replay = getTestReplay();
        const meta = getTestReplayMeta(replay);
        meta.uploaded = 0;
        await saveReplayFull(replay.compatHash, replay, getTestReplayList(replay), meta);

        // Verify it's unuploaded first
        let exported = await exportUnuploadedReplays();
        expect(exported.hashes).toContain(replay.compatHash);

        // Mark as uploaded
        await markReplaysAsUploaded([replay.compatHash]);

        // Verify it's now gone from export list
        exported = await exportUnuploadedReplays();
        expect(exported.hashes).not.toContain(replay.compatHash);
    });
});

async function putLegacySpawnPlayback(
    replayHash: string,
    spawnPlayback: {
        available: boolean;
        formatVersion: number;
        compression: number;
        compressedLength: number;
        uncompressedLength: number;
        unitCount: number;
    },
    payload: Uint8Array
): Promise<void> {
    const database = await openDB();

    return new Promise((resolve, reject) => {
        const tx = database.transaction([STORES.replays, STORES.spawnPlayback], "readwrite");
        const replayStore = tx.objectStore(STORES.replays);
        const replayRequest = replayStore.get(replayHash);

        replayRequest.onsuccess = () => {
            const replay = replayRequest.result;
            replayStore.put({ ...replay, spawnPlayback });
            tx.objectStore(STORES.spawnPlayback).put({ replayHash, payload });
        };
        replayRequest.onerror = () => reject(replayRequest.error);
        tx.oncomplete = () => resolve();
        tx.onerror = () => reject(tx.error);
    });
}
