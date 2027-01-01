// dsstatsDb.ts v1.5
export * from "./replay-backfill";
import { BRAWL_COMMANDERS, preserveBrawl } from "./replay-backfill";
import { openDB, STORES } from "./db-core";
import { ExportedReplays, FileInfoRecord, PlayerDto, ProfileCandidateDto, PwaConfig, ReplayDto, ReplayFilter, ReplayListDto, ReplayMeta, TrackedProfileDto, UploadRequestDto, ExportResult, ReplayRatingDto, SessionWindowSettingsDto, TableOrder, RequestNames, SpawnPlaybackExportDto } from "./dtos";
import { getReplaysFromFolder, readFileContentStream } from "./pick-replays";
import { exportBackup, importBackup } from "./backup";
import { MyPlayerStats } from "./stats/stats-dto";
import { StatsService } from "./stats/stats";
import { addDirectoryHandle, addFallbackDirectoryFiles, deleteDirectoryHandle, DirectoryHandleEntry, getAllDirectoryHandleEntries, getAllDirectoryHandles, getDirectoryHandle, getDirectorySourceFromUser, renameDirectoryHandle as renameDirHandle, verifyAllDirectoryPermissions as verifyAllDirPerms } from "./file-handle-repository";
import { replayListMatchesDetailProjection, replayListNeedsFullDetailCheck, replayMatchesDetailFilter } from "./replay-detail-filter";

const CONFIG_KEYS = {
    app: "app",
    trackedProfiles: "trackedProfiles",
    dismissedProfileKeys: "dismissedProfileKeys",
    sessionWindowSettings: "sessionWindowSettings",
    inHouseSession: "inHouseSession"
} as const;

const QUERY_CACHE_LIMIT = 8;
const MIN_SPAWN_PLAYBACK_PLAYER_COUNT = 2;
const MIN_SPAWN_PLAYBACK_DURATION_SECONDS = 300;
const queryCache = new Map<string, string[]>();

type UploadReplaySelection = {
    hash: string;
    replay: ReplayDto;
    spawnPlayback?: Uint8Array;
};

// A replay hash uses a time bucket. A different recording or a better decode
// can have the same hash. Ignore the local path and derived start estimate.
function sameRecording(a: ReplayDto, b: ReplayDto): boolean {
    return a.gametime === b.gametime && a.duration === b.duration && a.winnerTeam === b.winnerTeam
        && a.regionId === b.regionId && a.gameMode === b.gameMode && a.title === b.title
        && a.baseBuild === b.baseBuild && a.version === b.version
        && (a.randomSeed ?? null) === (b.randomSeed ?? null)
        && (a.recordingDurationMs ?? null) === (b.recordingDurationMs ?? null)
        && !!a.resumedFromReplay === !!b.resumedFromReplay
        && a.cannon === b.cannon && a.bunker === b.bunker
        && JSON.stringify(a.middleChanges) === JSON.stringify(b.middleChanges)
        && JSON.stringify(a.players) === JSON.stringify(b.players);
}

function sessionPlayers(replay: ReplayDto) {
    return replay.players.map(p => ({ toonId: p.player.toonId, teamId: p.teamId }));
}

// Save replay and its projection + meta in one transaction
export async function saveReplayFull(
    replayHash: string,
    replay: ReplayDto,
    list: ReplayListDto,
    meta: ReplayMeta,
    spawnPlaybackPayload?: unknown
): Promise<void> {
    const database = await openDB();
    const normalizedSpawnPlaybackPayload = normalizeByteArray(spawnPlaybackPayload);
    const preparedSpawnPlaybackPayload = await prepareSpawnPlaybackPayload(replay, normalizedSpawnPlaybackPayload);
    const hasSpawnPlayback = !!preparedSpawnPlaybackPayload && preparedSpawnPlaybackPayload.length > 0;

    if (hasSpawnPlayback) {
        console.debug(`saveReplayFull: storing spawn playback sidecar for ${replayHash} (${preparedSpawnPlaybackPayload!.length} bytes).`, {
            compression: replay.spawnPlayback?.compression,
            payloadType: getPayloadType(spawnPlaybackPayload),
        });
    }

    return new Promise((resolve, reject) => {
        const storeNames = hasSpawnPlayback
            ? [STORES.replays, STORES.lists, STORES.meta, STORES.spawnPlayback]
            : [STORES.replays, STORES.lists, STORES.meta];
        const tx = database.transaction(storeNames, "readwrite");

        const replays = tx.objectStore(STORES.replays);
        const lists = tx.objectStore(STORES.lists);
        const metas = tx.objectStore(STORES.meta);

        function write(saved?: ReplayMeta) {
            replays.put({ ...replay, replayHash });
            metas.put(saved ? { ...saved, filePath: meta.filePath, size: meta.size, lastModified: meta.lastModified } : meta);
            lists.put({ ...list, sessionPlayers: sessionPlayers(replay) });
            if (hasSpawnPlayback) {
                tx.objectStore(STORES.spawnPlayback).put({ replayHash, payload: preparedSpawnPlaybackPayload });
            }
        }

        const previousMeta = metas.get(replayHash);
        previousMeta.onsuccess = () => {
            const saved = previousMeta.result as ReplayMeta | undefined;
            if (!saved && replay.gameMode !== BRAWL_COMMANDERS) return write();

            const previous = replays.get(replayHash);
            previous.onsuccess = () => {
                const old = previous.result as ReplayDto | undefined;
                if (!old) return write();
                if (replay.gameMode === BRAWL_COMMANDERS) {
                    preserveBrawl(old, replay);
                    return write(saved);
                }
                if (!sameRecording(old, replay)) return write();
                if (!preparedSpawnPlaybackPayload) {
                    // A transient playback decode failure must not discard a good sidecar.
                    replay.spawnPlayback = old.spawnPlayback;
                    return write(saved);
                }
                if (!old.spawnPlayback?.available
                    || JSON.stringify(old.spawnPlayback) !== JSON.stringify(replay.spawnPlayback)) return write();

                const playback = tx.objectStore(STORES.spawnPlayback).get(replayHash);
                playback.onsuccess = () => {
                    const bytes = normalizeByteArray(playback.result?.payload);
                    const unchanged = bytes?.length === preparedSpawnPlaybackPayload.length
                        && bytes.every((value, i) => value === preparedSpawnPlaybackPayload[i]);
                    write(unchanged ? saved : undefined);
                };
            };
        };

        tx.oncomplete = () => {
            clearReplayQueryCache();
            resolve();
        };
        tx.onerror = () => reject(tx.error);
        tx.onabort = () => reject(tx.error);
    });
}

// Query for overview table
export async function getAllReplayLists(): Promise<ReplayListDto[]> {
    const database = await openDB();

    return new Promise((resolve, reject) => {
        const tx = database.transaction(STORES.lists, "readonly");
        const store = tx.objectStore(STORES.lists);

        const request = store.getAll();

        request.onsuccess = () => {
            const results = request.result.map((r: ReplayListDto) => ({
                ...r,
                gameTime: r.gametime,
            }));
            resolve(results);
        };

        request.onerror = () => reject(request.error);
    });
}

export async function getAllReplayMatas(): Promise<ReplayMeta[]> {
    const database = await openDB();

    return new Promise((resolve, reject) => {
        const tx = database.transaction(STORES.meta, "readonly");
        const store = tx.objectStore(STORES.meta);

        const request = store.getAll();

        request.onsuccess = () => {
            resolve(request.result);
        };

        request.onerror = () => reject(request.error);
    });
}

/**
 * Get a full ReplayDto by replayHash
 */
export async function getReplayByHash(hash: string): Promise<ReplayDto | undefined> {
    const database = await openDB();

    return new Promise((resolve, reject) => {
        const tx = database.transaction(STORES.replays, "readonly");
        const store = tx.objectStore(STORES.replays);

        const request = store.get(hash);

        request.onsuccess = () => {
            const result = request.result as ReplayDto | undefined;
            // Preserve .NET's fractional UTC ticks for original-file verification.
            if (result) {
                const time = new Date(result.gametime);
                if (result.gametime == null || !Number.isFinite(time.getTime())) {
                    resolve(undefined);
                    return;
                }
                if (typeof result.gametime !== "string") result.gametime = time.toISOString();
            }
            resolve(result);
        };

        request.onerror = () => reject(request.error);
    });
}

export async function saveReplaySpawnPlayback(replayHash: string, payload: Uint8Array): Promise<void> {
    const database = await openDB();

    return new Promise((resolve, reject) => {
        const tx = database.transaction(STORES.spawnPlayback, "readwrite");
        tx.objectStore(STORES.spawnPlayback).put({ replayHash, payload });
        tx.oncomplete = () => resolve();
        tx.onerror = () => reject(tx.error);
    });
}

export async function getReplaySpawnPlayback(replayHash: string): Promise<Uint8Array | undefined> {
    const database = await openDB();

    return new Promise((resolve, reject) => {
        const tx = database.transaction(STORES.spawnPlayback, "readonly");
        const request = tx.objectStore(STORES.spawnPlayback).get(replayHash);
        request.onsuccess = () => resolve(request.result?.payload as Uint8Array | undefined);
        request.onerror = () => reject(request.error);
    });
}

export async function getStorageEstimate(): Promise<{ usage: number; quota: number } | undefined> {
    if (!navigator.storage?.estimate) {
        return undefined;
    }

    const estimate = await navigator.storage.estimate();
    return {
        usage: estimate.usage ?? 0,
        quota: estimate.quota ?? 0,
    };
}

/**
 * Get the latest N unuploaded replays and return their hashes + gzipped data.
 */
export async function exportUnuploadedReplays(limit: number = 1000): Promise<ExportedReplays> {
    const database = await openDB();

    const selected = await getLatestUnuploadedReplays(database, limit, false);
    if (selected.length === 0) {
        return { hashes: [], payload: gzipString("[]") };
    }

    const hashes = selected.map((x) => x.hash);
    const replays = selected.map((x) => x.replay);
    const payload = gzipString(JSON.stringify(replays));

    return { hashes, payload };
}

/**
 * Get the latest N unuploaded replays and return their hashes + gzipped data.
 */
export async function exportUnuploadedReplays10(uploadRequest: UploadRequestDto, limit: number = 250): Promise<ExportResult> {
    const database = await openDB();

    try {
        const selected = await getLatestUnuploadedReplays(database, limit, true);

        if (selected.length === 0) {
            return { hashes: [], payload: new Uint8Array(0), sidecars: [] };
        }

        const hashes = selected.map((x) => x.hash);
        // Create a plain JS object from the .NET proxy object to avoid stack overflow issues
        // when stringifying an object that contains a .NET proxy.
        const plainUploadRequest = JSON.parse(JSON.stringify(uploadRequest));
        const requestNames = (plainUploadRequest.requestNames ?? []) as RequestNames[];
        const uploaderToonKeys = new Set(
            requestNames
                .filter(requestName => requestName.toonId > 0)
                .map(requestName => requestToonKey(requestName))
        );
        const validSidecarHashes = new Set(
            selected
                .filter(entry => hasValidSpawnPlaybackSidecar(entry, false))
                .map(entry => entry.hash)
        );
        const replays = selected.map((x) =>
            createUploadReplay(x.replay, uploaderToonKeys, validSidecarHashes.has(x.hash))
        );

        const request: UploadRequestDto = {
            ...plainUploadRequest,
            requestNames,
            replays
        };

        const payload = gzipStringRaw(JSON.stringify(request));
        const sidecars = createSpawnPlaybackExports(selected);

        return { hashes, payload, sidecars };
    } catch (err) {
        console.error("exportUnuploadedReplays10 failed:", err);
        throw err;
    }
}

async function getLatestUnuploadedReplays(
    database: IDBDatabase,
    limit: number,
    includeSpawnPlayback: boolean
): Promise<UploadReplaySelection[]> {
    if (limit <= 0) {
        return [];
    }

    return new Promise((resolve, reject) => {
        const storeNames = includeSpawnPlayback
            ? [STORES.lists, STORES.meta, STORES.replays, STORES.spawnPlayback]
            : [STORES.lists, STORES.meta, STORES.replays];
        const tx = database.transaction(storeNames, "readonly");
        const listIndex = tx.objectStore(STORES.lists).index("gametime");
        const metaStore = tx.objectStore(STORES.meta);
        const replayStore = tx.objectStore(STORES.replays);
        const spawnPlaybackStore = includeSpawnPlayback
            ? tx.objectStore(STORES.spawnPlayback)
            : undefined;
        const selected: UploadReplaySelection[] = [];

        const cursorRequest = listIndex.openCursor(null, "prev");
        cursorRequest.onsuccess = (event) => {
            const cursor = (event.target as IDBRequest<IDBCursorWithValue>).result;
            if (!cursor || selected.length >= limit) {
                resolve(selected);
                return;
            }

            const list = cursor.value as ReplayListDto;
            const hash = list.replayHash;
            const metaRequest = metaStore.get(hash);

            metaRequest.onsuccess = () => {
                const meta = metaRequest.result as ReplayMeta | undefined;
                if (!meta || meta.uploaded !== 0) {
                    cursor.continue();
                    return;
                }

                const replayRequest = replayStore.get(hash);
                replayRequest.onsuccess = () => {
                    const replay = replayRequest.result as ReplayDto | undefined;
                    if (!replay) {
                        cursor.continue();
                        return;
                    }

                    if (!includeSpawnPlayback || !replay.spawnPlayback?.available || !spawnPlaybackStore) {
                        selected.push({ hash, replay });
                        cursor.continue();
                        return;
                    }

                    const sidecarRequest = spawnPlaybackStore.get(hash);
                    sidecarRequest.onsuccess = () => {
                        selected.push({
                            hash,
                            replay,
                            spawnPlayback: normalizeByteArray(sidecarRequest.result?.payload),
                        });
                        cursor.continue();
                    };
                    sidecarRequest.onerror = () => reject(sidecarRequest.error);
                };
                replayRequest.onerror = () => reject(replayRequest.error);
            };
            metaRequest.onerror = () => reject(metaRequest.error);
        };

        cursorRequest.onerror = () => reject(cursorRequest.error);
        tx.onerror = () => reject(tx.error);
    });
}

function createSpawnPlaybackExports(
    selected: { hash: string; replay: ReplayDto; spawnPlayback?: Uint8Array }[]
): SpawnPlaybackExportDto[] {
    const sidecars: SpawnPlaybackExportDto[] = [];
    for (const entry of selected) {
        if (!hasValidSpawnPlaybackSidecar(entry)) {
            continue;
        }

        const info = entry.replay.spawnPlayback;
        const payload = entry.spawnPlayback!;

        sidecars.push({
            replayHash: entry.hash,
            partName: `sidecar-${sidecars.length}`,
            payload,
            formatVersion: info!.formatVersion,
            compression: info!.compression ?? 1,
            compressedLength: info!.compressedLength,
            uncompressedLength: info!.uncompressedLength,
            unitCount: info!.unitCount,
        });
    }

    return sidecars;
}

function hasValidSpawnPlaybackSidecar(
    entry: { hash: string; replay: ReplayDto; spawnPlayback?: Uint8Array },
    warn: boolean = true
): boolean {
    const info = entry.replay.spawnPlayback;
    const payload = entry.spawnPlayback;
    if (!info?.available) {
        return false;
    }

    if (!payload || payload.length === 0) {
        if (warn) {
            warnSkippedSpawnPlaybackSidecar(entry, "missing payload");
        }
        return false;
    }

    if (info.compressedLength !== payload.length) {
        if (warn) {
            warnSkippedSpawnPlaybackSidecar(
                entry,
                `metadata length ${info.compressedLength} does not match payload length ${payload.length}`
            );
        }
        return false;
    }

    if (info.formatVersion <= 0
        || info.compressedLength <= 0
        || info.uncompressedLength <= 0
        || info.unitCount <= 0
        || !isSpawnPlaybackEligible(entry.replay)) {
        if (warn) {
            warnSkippedSpawnPlaybackSidecar(entry, "invalid metadata");
        }
        return false;
    }

    return true;
}

function warnSkippedSpawnPlaybackSidecar(
    entry: { hash: string; replay: ReplayDto; spawnPlayback?: Uint8Array },
    reason: string
): void {
    const info = entry.replay.spawnPlayback;
    const payloadLength = entry.spawnPlayback?.length ?? 0;
    console.warn(
        `Skipping spawn playback sidecar for ${entry.hash}: ${reason}. ` +
        `fileName=${entry.replay.fileName || "missing"}, ` +
        `title=${entry.replay.title || "missing"}, ` +
        `duration=${entry.replay.duration ?? "missing"}, ` +
        `playerCount=${entry.replay.players?.length ?? "missing"}, ` +
        `available=${info?.available ?? false}, ` +
        `compression=${info?.compression ?? "missing"}, ` +
        `formatVersion=${info?.formatVersion ?? "missing"}, ` +
        `compressedLength=${info?.compressedLength ?? "missing"}, ` +
        `payloadLength=${payloadLength}, ` +
        `uncompressedLength=${info?.uncompressedLength ?? "missing"}, ` +
        `unitCount=${info?.unitCount ?? "missing"}.`
    );
}

async function prepareSpawnPlaybackPayload(replay: ReplayDto, payload: Uint8Array | undefined): Promise<Uint8Array | undefined> {
    if (!payload || payload.length === 0) {
        replay.spawnPlayback = undefined;
        return undefined;
    }

    const info = replay.spawnPlayback;
    if (!info?.available || info.unitCount <= 0 || !isSpawnPlaybackEligible(replay)) {
        replay.spawnPlayback = undefined;
        return undefined;
    }

    if (info?.compression === 1 && isRawSpawnPlaybackPayload(payload)) {
        try {
            const { compressSpawnPlaybackPayload } = await import("./spawn-playback-compression");
            const compressed = await compressSpawnPlaybackPayload(payload);
            replay.spawnPlayback = {
                ...info,
                compressedLength: compressed.length,
                uncompressedLength: payload.length,
            };
            return compressed;
        } catch (error) {
            console.warn("Failed to Brotli-compress spawn playback sidecar payload:", error);
            replay.spawnPlayback = undefined;
            return undefined;
        }
    }

    return payload;
}

function isRawSpawnPlaybackPayload(payload: Uint8Array): boolean {
    return payload.length >= 4
        && payload[0] === 0x44
        && payload[1] === 0x53
        && payload[2] === 0x50
        && payload[3] === 0x42;
}

function isSpawnPlaybackEligible(replay: ReplayDto): boolean {
    return replay.players.length >= MIN_SPAWN_PLAYBACK_PLAYER_COUNT
        && replay.duration > MIN_SPAWN_PLAYBACK_DURATION_SECONDS;
}

function normalizeByteArray(value: unknown): Uint8Array | undefined {
    if (value instanceof Uint8Array) {
        return value;
    }
    if (ArrayBuffer.isView(value)) {
        return new Uint8Array(value.buffer, value.byteOffset, value.byteLength);
    }
    if (value instanceof ArrayBuffer) {
        return new Uint8Array(value);
    }
    if (Array.isArray(value)) {
        return new Uint8Array(value);
    }
    if (typeof value === "string" && value.length > 0) {
        const binary = atob(value);
        const bytes = new Uint8Array(binary.length);
        for (let i = 0; i < binary.length; i++) {
            bytes[i] = binary.charCodeAt(i);
        }
        return bytes;
    }

    return undefined;
}

function getPayloadType(value: unknown): string {
    if (value === undefined) {
        return "undefined";
    }
    if (value === null) {
        return "null";
    }
    if (ArrayBuffer.isView(value)) {
        return value.constructor.name;
    }
    if (value instanceof ArrayBuffer) {
        return "ArrayBuffer";
    }
    if (Array.isArray(value)) {
        return "Array";
    }
    return typeof value;
}

export async function acceptedDigest(hash: string): Promise<string | null> {
    const db = await openDB();
    return new Promise((resolve, reject) => {
        const get = db.transaction(STORES.meta).objectStore(STORES.meta).get(hash);
        get.onsuccess = () => {
            const meta = get.result as ReplayMeta | undefined;
            resolve(meta?.uploaded === 1 && meta.matchVersion === 1 ? meta.matchDigest ?? null : null);
        };
        get.onerror = () => reject(get.error);
    });
}

export async function markReplaysAsUploaded(hashes: string[]): Promise<void> {
    const database = await openDB();
    const tx = database.transaction(STORES.meta, "readwrite");
    const store = tx.objectStore(STORES.meta);

    const committed = new Promise<void>((resolve, reject) => {
        tx.oncomplete = () => resolve();
        tx.onabort = () => reject(tx.error);
    });
    await Promise.all([
        committed,
        ...hashes.map(
            (hash) =>
                new Promise<void>((res, rej) => {
                    const getReq = store.get(hash);
                    getReq.onsuccess = () => {
                        const record = getReq.result;
                        if (record) {
                            record.uploaded = 1;
                            const putReq = store.put(record);
                            putReq.onsuccess = () => res();
                            putReq.onerror = () => rej(putReq.error);
                        } else {
                            res(); // nothing to update
                        }
                    };
                    getReq.onerror = () => rej(getReq.error);
                })
        )
    ]);
}

export async function pickDirectoryInit(
    startName: string,
    dirKey?: string,
    count: number = 100,
    ignoredReplayPaths: string[] = [],
): Promise<FileInfoRecord[]> {
    const metas = await getAllReplayMatas();

    let dirHandle: FileSystemDirectoryHandle | null = null;
    let rootKey: string | undefined = undefined;

    if (dirKey) {
        const entry = await getDirectoryHandle(dirKey);
        if (entry) {
            dirHandle = entry.handle;
            rootKey = dirKey;
        }
    }

    return await getReplaysFromFolder(startName, [], count, dirHandle, rootKey, metas, ignoredReplayPaths);
}

export async function pickDirectoryHandle(startName: string): Promise<string | null> {
    const source = await getDirectorySourceFromUser();
    if (!source) {
        return null;
    }

    if (source.kind === "handle") {
        return await addDirectoryHandle(source.handle, startName, undefined);
    }

    return await addFallbackDirectoryFiles(source.files, startName, undefined, source.displayName);
}

export async function getFileContentStream(path: string) {
    return await readFileContentStream(path);
}

export async function verifyAllDirectoryPermissions(keys: string[]): Promise<string[]> {
    return await verifyAllDirPerms(keys);
}

export async function getConfig(): Promise<PwaConfig | undefined> {
    return await getConfigEntry<PwaConfig>(CONFIG_KEYS.app);
}

export async function saveConfig(
    config: PwaConfig,
): Promise<void> {
    await saveConfigEntry(CONFIG_KEYS.app, config);
}

export async function getTrackedProfiles(): Promise<TrackedProfileDto[]> {
    return await getConfigEntry<TrackedProfileDto[]>(CONFIG_KEYS.trackedProfiles) ?? [];
}

export async function saveTrackedProfiles(
    profiles: TrackedProfileDto[],
): Promise<void> {
    await updateTrackedProfiles((previous, dismissed) => {
        // A manual removal must survive the refresh immediately after Save.
        for (const profile of previous) dismissed.add(toonKey(profile.toonId));
        for (const profile of profiles) dismissed.delete(toonKey(profile.toonId));
        return profiles;
    });
}

async function updateTrackedProfiles(
    update: (profiles: TrackedProfileDto[], dismissed: Set<string>) => TrackedProfileDto[]
): Promise<TrackedProfileDto[]> {
    const database = await openDB();
    return new Promise((resolve, reject) => {
        // Home and upload can both refresh. Merge with the latest choices in one transaction.
        const tx = database.transaction(STORES.config, "readwrite");
        const store = tx.objectStore(STORES.config);
        const saved = store.get(CONFIG_KEYS.trackedProfiles);
        const removed = store.get(CONFIG_KEYS.dismissedProfileKeys);
        let profiles: TrackedProfileDto[];
        removed.onsuccess = () => {
            const previous: TrackedProfileDto[] = saved.result ?? [];
            const dismissed = new Set<string>(removed.result);
            profiles = update(previous, dismissed);
            if (profiles !== previous) {
                store.put(profiles, CONFIG_KEYS.trackedProfiles);
                store.put([...dismissed], CONFIG_KEYS.dismissedProfileKeys);
            }
        };
        tx.oncomplete = () => resolve(profiles);
        tx.onabort = () => reject(tx.error);
    });
}

export async function getSessionWindowSettings(): Promise<SessionWindowSettingsDto | undefined> {
    return await getConfigEntry<SessionWindowSettingsDto>(CONFIG_KEYS.sessionWindowSettings);
}

export async function saveSessionWindowSettings(
    settings: SessionWindowSettingsDto,
): Promise<void> {
    await saveConfigEntry(CONFIG_KEYS.sessionWindowSettings, settings);
}

export async function getInHouseSession<T>(): Promise<T | undefined> {
    return await getConfigEntry<T>(CONFIG_KEYS.inHouseSession);
}

export async function saveInHouseSession<T>(
    session: T,
): Promise<void> {
    await saveConfigEntry(CONFIG_KEYS.inHouseSession, session);
}

export async function clearInHouseSession(): Promise<void> {
    const database = await openDB();

    return new Promise((resolve, reject) => {
        const tx = database.transaction(STORES.config, "readwrite");
        const store = tx.objectStore(STORES.config);
        store.delete(CONFIG_KEYS.inHouseSession);

        tx.oncomplete = () => resolve();
        tx.onerror = () => reject(tx.error);
    });
}

async function getConfigEntry<T>(key: string): Promise<T | undefined> {
    const database = await openDB();

    return new Promise((resolve, reject) => {
        const tx = database.transaction(STORES.config, "readonly");
        const store = tx.objectStore(STORES.config);
        const request = store.get(key);

        request.onsuccess = () => {
            resolve(request.result as T | undefined);
        };

        request.onerror = () => reject(request.error);
    });
}

async function saveConfigEntry<T>(key: string, value: T): Promise<void> {
    const database = await openDB();

    return new Promise((resolve, reject) => {
        const tx = database.transaction(STORES.config, "readwrite");
        const store = tx.objectStore(STORES.config);

        store.put(value, key);

        tx.oncomplete = () => resolve();
        tx.onerror = () => reject(tx.error);
    });
}

async function getMatchingReplayHashes(filter: ReplayFilter): Promise<string[]> {
    const cacheKey = getReplayQueryCacheKey(filter);
    const cached = queryCache.get(cacheKey);
    if (cached) {
        queryCache.delete(cacheKey);
        queryCache.set(cacheKey, cached);
        return cached;
    }

    const database = await openDB();
    const orders = getReplayListOrders(filter);
    const hashes = canUseIndexedOrder(orders)
        ? await getMatchingReplayHashesByCursor(database, filter, orders[0])
        : await getMatchingReplayHashesBySort(database, filter, orders);

    setReplayQueryCache(cacheKey, hashes);
    return hashes;
}

async function getMatchingReplayHashesByCursor(database: IDBDatabase, filter: ReplayFilter, order: TableOrder): Promise<string[]> {
    return new Promise((resolve, reject) => {
        const tx = database.transaction([STORES.lists, STORES.replays], "readonly");
        const listStore = tx.objectStore(STORES.lists);
        const replayStore = tx.objectStore(STORES.replays);
        const source = listStore.index(order.name);
        const direction: IDBCursorDirection = order.ascending ? "next" : "prev";
        const request = source.openCursor(null, direction);
        const hashes: string[] = [];

        request.onsuccess = (event) => {
            const cursor = (event.target as IDBRequest<IDBCursorWithValue>).result;
            if (!cursor) {
                resolve(hashes);
                return;
            }

            const replayList = cursor.value as ReplayListDto;
            if (!replayListMatchesProjectionFilters(replayList, filter)) {
                cursor.continue();
                return;
            }

            if (!replayListNeedsFullDetailCheck(replayList, filter.detailFilter)) {
                hashes.push(replayList.replayHash);
                cursor.continue();
                return;
            }

            const replayRequest = replayStore.get(replayList.replayHash);
            replayRequest.onsuccess = () => {
                const replay = replayRequest.result as ReplayDto | undefined;
                if (replay && replayMatchesDetailFilter(replay, filter.detailFilter)) {
                    hashes.push(replayList.replayHash);
                }
                cursor.continue();
            };
            replayRequest.onerror = () => reject(replayRequest.error);
        };

        request.onerror = () => reject(request.error);
        tx.onerror = () => reject(tx.error);
    });
}

async function getMatchingReplayHashesBySort(database: IDBDatabase, filter: ReplayFilter, orders: TableOrder[]): Promise<string[]> {
    const replayLists = await getAllReplayListRecords(database);
    const matches: ReplayListDto[] = [];

    for (const replayList of replayLists) {
        if (!replayListMatchesProjectionFilters(replayList, filter)) {
            continue;
        }

        if (replayListNeedsFullDetailCheck(replayList, filter.detailFilter)) {
            const replay = await getReplayByHashFromDatabase(database, replayList.replayHash);
            if (!replay || !replayMatchesDetailFilter(replay, filter.detailFilter)) {
                continue;
            }
        }

        matches.push(replayList);
    }

    matches.sort((left, right) => compareReplayLists(left, right, orders));
    return matches.map(replayList => replayList.replayHash);
}

function replayListMatchesProjectionFilters(replayList: ReplayListDto, filter: ReplayFilter): boolean {
    if (!replayListMatchesDetailProjection(replayList, filter.detailFilter)) {
        return false;
    }

    const searchNames = getSearchNames(filter);
    const commanders = filter.commanders ?? [];
    const hasNameFilter = searchNames.length > 0;
    const hasCommandersFilter = commanders.length > 0;

    if (filter.linkCommanders && hasNameFilter && hasCommandersFilter) {
        const allCommanders = [...replayList.commandersTeam1, ...replayList.commandersTeam2];
        const lowerCasePlayerNames = (replayList.playerNames ?? []).map(name => name.toLowerCase());

        return lowerCasePlayerNames.some((playerName, playerIndex) => {
            const nameMatch = searchNames.every(searchName => playerName.includes(searchName));
            return nameMatch && commanders.includes(allCommanders[playerIndex]);
        });
    }

    if (hasNameFilter) {
        const lowerCasePlayerNames = (replayList.playerNames ?? []).map(name => name.toLowerCase());
        if (!searchNames.every(searchName => lowerCasePlayerNames.some(playerName => playerName.includes(searchName)))) {
            return false;
        }
    }

    if (hasCommandersFilter) {
        const allCommanders = [...replayList.commandersTeam1, ...replayList.commandersTeam2];
        if (!commanders.some(commander => allCommanders.includes(commander))) {
            return false;
        }
    }

    return true;
}

async function getAllReplayListRecords(database: IDBDatabase): Promise<ReplayListDto[]> {
    return new Promise((resolve, reject) => {
        const tx = database.transaction(STORES.lists, "readonly");
        const store = tx.objectStore(STORES.lists);
        const request = store.getAll();
        request.onsuccess = () => resolve(request.result as ReplayListDto[]);
        request.onerror = () => reject(request.error);
    });
}

async function getReplayListsByHashes(hashes: string[]): Promise<ReplayListDto[]> {
    if (hashes.length === 0) {
        return [];
    }

    const database = await openDB();

    return new Promise((resolve, reject) => {
        const tx = database.transaction(STORES.lists, "readonly");
        const store = tx.objectStore(STORES.lists);

        const requests = hashes.map(hash => new Promise<ReplayListDto | undefined>((res, rej) => {
            const request = store.get(hash);
            request.onsuccess = () => res(request.result as ReplayListDto | undefined);
            request.onerror = () => rej(request.error);
        }));

        Promise.all(requests)
            .then(replayLists => resolve(replayLists.filter((replayList): replayList is ReplayListDto => !!replayList)))
            .catch(reject);
    });
}

async function getReplayByHashFromDatabase(database: IDBDatabase, hash: string): Promise<ReplayDto | undefined> {
    return new Promise((resolve, reject) => {
        const tx = database.transaction(STORES.replays, "readonly");
        const store = tx.objectStore(STORES.replays);
        const request = store.get(hash);
        request.onsuccess = () => resolve(request.result as ReplayDto | undefined);
        request.onerror = () => reject(request.error);
    });
}

function getReplayListOrders(filter: ReplayFilter): TableOrder[] {
    const orders = (filter.tableOrders?.length ?? 0) > 0
        ? filter.tableOrders!
        : [{ name: "gametime", ascending: false }];

    return orders.map(order => ({
        name: normalizeReplayListOrderName(order.name),
        ascending: order.ascending,
    }));
}

function canUseIndexedOrder(orders: TableOrder[]): boolean {
    return orders.length === 1 && ["gametime", "gameMode", "duration"].includes(orders[0].name);
}

function compareReplayLists(left: ReplayListDto, right: ReplayListDto, orders: TableOrder[]): number {
    for (const order of orders) {
        const leftValue = left[order.name as keyof ReplayListDto];
        const rightValue = right[order.name as keyof ReplayListDto];

        if (Array.isArray(leftValue) || Array.isArray(rightValue)) {
            continue;
        }

        const result = compareReplayListValues(leftValue, rightValue);
        if (result !== 0) {
            return order.ascending ? result : -result;
        }
    }

    return compareReplayListValues(right.gametime, left.gametime);
}

function compareReplayListValues(left: string | number | boolean | undefined, right: string | number | boolean | undefined): number {
    const leftValue = left ?? 0;
    const rightValue = right ?? 0;

    if (leftValue < rightValue) {
        return -1;
    }

    if (leftValue > rightValue) {
        return 1;
    }

    return 0;
}

function getSearchNames(filter: ReplayFilter): string[] {
    return filter.name?.toLowerCase().split(" ").map(name => name.trim()).filter(Boolean) ?? [];
}

function normalizeReplayListOrderName(name: string): string {
    switch (name) {
        case "GameTime":
            return "gametime";
        case "GameMode":
            return "gameMode";
        case "Duration":
            return "duration";
        case "WinnerTeam":
            return "winnerTeam";
        case "Exp2Win":
            return "exp2Win";
        case "AvgRating":
            return "avgRating";
        case "LeaverType":
            return "leaverType";
        case "PlayerPos":
            return "playerPos";
        default:
            return name;
    }
}

function getReplayQueryCacheKey(filter: ReplayFilter): string {
    return JSON.stringify({
        name: filter.name ?? "",
        commanders: filter.commanders ?? [],
        linkCommanders: filter.linkCommanders ?? false,
        tableOrders: getReplayListOrders(filter),
        detailFilter: filter.detailFilter ?? null,
    });
}

function setReplayQueryCache(key: string, hashes: string[]): void {
    queryCache.set(key, hashes);
    while (queryCache.size > QUERY_CACHE_LIMIT) {
        const oldestKey = queryCache.keys().next().value;
        if (oldestKey === undefined) {
            break;
        }
        queryCache.delete(oldestKey);
    }
}

function clearReplayQueryCache(): void {
    queryCache.clear();
}

export async function getFilteredReplayLists(
    filter: ReplayFilter
): Promise<ReplayListDto[]> {
    const hashes = await getMatchingReplayHashes(filter);
    const skip = Math.max(filter.skip ?? 0, 0);
    const take = filter.take ?? hashes.length;
    const pageHashes = take <= 0 ? [] : hashes.slice(skip, skip + take);
    return await getReplayListsByHashes(pageHashes);
}

export async function getFilteredReplayListsCount(filter: ReplayFilter): Promise<number> {
    const hashes = await getMatchingReplayHashes(filter);
    return hashes.length;
}

export async function downloadBackup() {
    await exportBackup();
}

export async function uploadBackup() {
    await importBackup();
    clearReplayQueryCache();
}

export function gzipString(content: string): string {
    const binary = pako.gzip(content);
    return btoa(String.fromCharCode(...binary));
}

export function gzipStringRaw(content: string): Uint8Array {
    return pako.gzip(content);
}

export function ungzipString(base64: string): string {
    const binary = Uint8Array.from(atob(base64), c => c.charCodeAt(0));
    const text = pako.ungzip(binary, { to: "string" });
    return text;
}

export async function saveReplayRatings(replayHash: string, ratings: ReplayRatingDto[]): Promise<void> {
    const database = await openDB();
    return new Promise((resolve, reject) => {
        const tx = database.transaction(STORES.ratings, "readwrite");
        const store = tx.objectStore(STORES.ratings);
        store.put({ replayHash, ratings });
        tx.oncomplete = () => resolve();
        tx.onerror = () => reject(tx.error);
    });
}

function cachedRatings(record?: ReplayRatingDto | { ratings: ReplayRatingDto[] }) {
    if (record && "ratings" in record)
        return { ratings: record.ratings, isComplete: record.ratings.length > 0 };
    return { ratings: record ? [record] : [], isComplete: false };
}

export async function getReplayRatings(replayHash: string): Promise<{ ratings: ReplayRatingDto[]; isComplete: boolean }> {
    const database = await openDB();
    return new Promise((resolve, reject) => {
        const tx = database.transaction(STORES.ratings, "readonly");
        const store = tx.objectStore(STORES.ratings);
        const request = store.get(replayHash);
        request.onsuccess = () => resolve(cachedRatings(request.result));
        request.onerror = () => reject(request.error);
    });
}

export async function getPlayerStats(player: PlayerDto): Promise<MyPlayerStats> {
    const statsService = new StatsService();
    return await statsService.generateStats(player);
}

type RegionalCandidates = {
    region: number;
    replayCount: number;
    candidates: ProfileCandidateDto[];
};

const PROFILE_SAMPLE_SIZE = 10;

export async function refreshTrackedProfiles(skipTrackedRegions = false) {
    const tracked = skipTrackedRegions ? (await getTrackedProfiles()).map(p => p.toonId.region) : [];
    const regions = await detectRegionalCandidates(tracked);
    const profiles = await updateTrackedProfiles((previous, dismissed) => {
        const additions: TrackedProfileDto[] = [];
        for (const { region, replayCount, candidates } of regions) {
            if (previous.some(p => p.toonId.region === region)) continue;

            const [leader, runnerUp] = candidates;
            if (!leader || replayCount < 5 || dismissed.has(toonKey(leader.toonId))) continue;

            // Compare integer counts to keep both percentage thresholds inclusive.
            const lead = leader.count - (runnerUp?.count ?? 0);
            if (leader.count * 100 < replayCount * 80 || lead * 100 < replayCount * 20) continue;

            additions.push({ name: leader.name, toonId: leader.toonId, active: true, autoDetected: true });
        }
        return additions.length ? previous.concat(additions) : previous;
    });
    return { profiles, regions };
}

async function detectRegionalCandidates(tracked: number[]): Promise<RegionalCandidates[]> {
    const database = await openDB();

    return new Promise((resolve, reject) => {
        const tx = database.transaction(STORES.replays, "readonly");
        const replays = tx.objectStore(STORES.replays);
        const index = replays.index("regionGametime");
        // Home only needs candidates in regions without a profile. Skip entire
        // tracked regions by key, avoiding reads of the full replay records.
        const request = tracked.length ? index.openKeyCursor(null, "prev") : index.openCursor(null, "prev");
        const regions: RegionalCandidates[] = [];
        const counts = new Map<string, ProfileCandidateDto>();
        let current: RegionalCandidates | undefined;

        request.onsuccess = () => {
            const cursor = request.result;
            if (!cursor) {
                for (const group of regions) {
                    group.candidates.sort((a, b) => b.count - a.count || a.name.localeCompare(b.name));
                }
                resolve(regions);
                return;
            }

            const [region] = cursor.key as [number, string];
            if (!Number.isInteger(region) || region <= 0 || tracked.includes(region)) {
                cursor.continue([region]);
                return;
            }
            if ("value" in cursor) {
                collect(cursor, region, cursor.value as ReplayDto);
            } else {
                const detail = replays.get(cursor.primaryKey);
                detail.onsuccess = () => collect(cursor, region, detail.result);
            }
        };

        function collect(cursor: IDBCursor, region: number, replay: ReplayDto) {
            if (current?.region !== region) {
                current = { region, replayCount: 0, candidates: [] };
                regions.push(current);
                counts.clear();
            }
            current.replayCount++;
            const seen = new Set<string>();

            for (const replayPlayer of replay.players) {
                const toonId = replayPlayer.player?.toonId;
                if (!toonId || toonId.region !== region || !(toonId.realm > 0) || !(toonId.id > 0)) {
                    continue;
                }

                const key = toonKey(toonId);
                if (seen.has(key)) continue;
                seen.add(key);
                const existing = counts.get(key);

                if (existing) {
                    existing.count += 1;
                    continue;
                }

                const candidate = {
                    count: 1,
                    name: replayPlayer.player?.name || replayPlayer.name,
                    toonId: { ...toonId }
                };
                counts.set(key, candidate);
                current.candidates.push(candidate);
            }

            // [region] sorts before all [region, gametime] keys. Skip the older games.
            if (current.replayCount === PROFILE_SAMPLE_SIZE) cursor.continue([region]);
            else cursor.continue();
        }

        tx.onabort = () => reject(tx.error);
    });
}

type SessionReplaySummary = Pick<ReplayListDto, "replayHash" | "gametime" | "gameMode" | "duration" | "winnerTeam"> & {
    tournamentEdition: boolean;
    players: ReturnType<typeof sessionPlayers>;
    cachedRatings: ReturnType<typeof cachedRatings>;
};

export async function getSessionReplays(limit: number, fromUtc: string | null): Promise<SessionReplaySummary[]> {
    const cutoff = fromUtc === null ? null : Date.parse(fromUtc);
    const database = await openDB();

    return new Promise((resolve, reject) => {
        const tx = database.transaction([STORES.lists, STORES.ratings, STORES.replays], "readwrite");
        const lists = tx.objectStore(STORES.lists);
        const request = lists.index("gametime").openCursor(null, "prev");
        const rows: SessionReplaySummary[] = [];
        let visited = 0;
        tx.oncomplete = () => resolve(rows);
        tx.onabort = () => reject(tx.error);

        request.onsuccess = () => {
            const cursor = request.result;
            if (!cursor || (cutoff === null && visited >= limit)) return;
            const item = cursor.value as ReplayListDto;
            const time = new Date(item.gametime);
            if (cutoff !== null && time.getTime() < cutoff) return;
            visited++;
            if (!Number.isFinite(time.getTime())) {
                cursor.continue();
                return;
            }

            // Older lists lack player identities. Backfill just the requested window once.
            if (!item.sessionPlayers || item.tournamentEdition === undefined) {
                const detail = tx.objectStore(STORES.replays).get(item.replayHash);
                detail.onsuccess = () => {
                    const replay = detail.result as ReplayDto | undefined;
                    if (!replay) return;
                    item.sessionPlayers = sessionPlayers(replay);
                    item.tournamentEdition = replay.title.endsWith("TE");
                    lists.put(item);
                };
            }
            // IndexedDB completes requests in issue order, including any backfill above.
            const ratings = tx.objectStore(STORES.ratings).get(item.replayHash);
            ratings.onsuccess = () => {
                if (!item.sessionPlayers) return;
                const { replayHash, gameMode, duration, winnerTeam } = item;
                rows.push({ replayHash, gameMode, duration, winnerTeam,
                    gametime: typeof item.gametime === "string" ? item.gametime : time.toISOString(),
                    tournamentEdition: item.tournamentEdition ?? false,
                    players: item.sessionPlayers, cachedRatings: cachedRatings(ratings.result) });
            };
            cursor.continue();
        };
    });
}

export async function exportAllDirectoryHandles(): Promise<string[]> {
    return await getAllDirectoryHandles();
}

export async function exportAllDirectoryHandleEntries(): Promise<DirectoryHandleEntry[]> {
    return await getAllDirectoryHandleEntries();
}

export async function renameDirectoryHandle(key: string, newDisplayName: string): Promise<void> {
    await renameDirHandle(key, newDisplayName);
}

export async function delDirectoryHandle(key: string): Promise<boolean> {
    return await deleteDirectoryHandle(key);
}

function toonKey(toonId: { region: number; realm: number; id: number }): string {
    return `${toonId.region}:${toonId.realm}:${toonId.id}`;
}

function requestToonKey(requestName: RequestNames): string {
    return `${requestName.regionId}:${requestName.realmId}:${requestName.toonId}`;
}

function createUploadReplay(
    replay: ReplayDto,
    uploaderToonKeys: Set<string>,
    includeSpawnPlayback: boolean = !!replay.spawnPlayback?.available
): ReplayDto {
    const uploadReplay = JSON.parse(JSON.stringify(replay)) as ReplayDto;

    for (const replayPlayer of uploadReplay.players) {
        const playerToonId = replayPlayer.player?.toonId;
        if (playerToonId && uploaderToonKeys.has(toonKey(playerToonId))) {
            replayPlayer.isUploader = true;
        }
    }

    if (!includeSpawnPlayback) {
        uploadReplay.spawnPlayback = undefined;
    }

    return uploadReplay;
}
