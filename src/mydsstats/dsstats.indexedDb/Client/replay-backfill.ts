import { openDB, STORES } from "./db-core";
import { ReplayDto, ReplayMeta, ReplayPlayerDto, ToonIdDto } from "./dtos";
import { getAllDirectoryHandleEntries, getDirectoryHandle, getDirectorySourceFromUser,
    getSessionFallbackFiles, DirectorySource } from "./file-handle-repository";
import { toFallbackPath } from "./pick-replays";

const checkpoint = (brawl: boolean) => brawl ? "brawlCheckpoint" : "replayMetadataCheckpoint";
export const BRAWL_COMMANDERS = 1;
const selectedRoots = new Map<string, DirectorySource>();

function read<T>(request: IDBRequest<T>): Promise<T> {
    return new Promise((resolve, reject) => {
        request.onsuccess = () => resolve(request.result);
        request.onerror = () => reject(request.error);
    });
}

function commit(tx: IDBTransaction): Promise<void> {
    return new Promise((resolve, reject) => {
        tx.oncomplete = () => resolve();
        tx.onabort = () => reject(tx.error);
    });
}

// Release the read transaction between pages so new imports can proceed.
export async function metadataInventory(ignored: string[], brawl = false) {
    const db = await openDB();
    const excluded = new Set(ignored);
    const eligible: string[] = [], pending: string[] = [];
    const roots = new Set<string>();
    const progress = await read(db.transaction(STORES.config).objectStore(STORES.config).get(checkpoint(brawl)));
    let uploaded = 0;
    let after: IDBValidKey | undefined;
    do {
        const tx = db.transaction([STORES.meta, STORES.replays]);
        const meta = tx.objectStore(STORES.meta);
        const range = after === undefined ? undefined : IDBKeyRange.lowerBound(after, true);
        after = await new Promise<IDBValidKey | undefined>((resolve, reject) => {
            const request = tx.objectStore(STORES.replays).openCursor(range);
            let count = 0;
            tx.onabort = () => reject(tx.error);
            request.onsuccess = () => {
                const cursor = request.result;
                if (!cursor) { resolve(undefined); return; }
                const replay = cursor.value as ReplayDto;
                const get = meta.get(cursor.primaryKey);
                get.onsuccess = () => {
                    const row = get.result as ReplayMeta | undefined;
                    if (row && !row.skip && !excluded.has(row.filePath)) {
                        if (!brawl && row.metadataPending && row.uploaded === 1) pending.push(row.replayHash);
                        if (brawl ? replay.gameMode === BRAWL_COMMANDERS && !replay.brawlModifiers?.length
                            : replay.randomSeed == null || replay.recordingDurationMs == null) {
                            eligible.push(row.replayHash);
                            if (row.uploaded === 1) uploaded++;
                            if (row.filePath?.includes("/")) roots.add(row.filePath.split("/")[0]);
                        }
                    }
                    if (++count === 100) resolve(cursor.primaryKey);
                    else cursor.continue();
                };
            };
        });
    } while (after !== undefined);
    return { eligible, uploaded, pending, roots: [...roots], progress };
}

// A manual re-selection is scoped to this maintenance session. Do not change discovery state.
export async function selectMetadataFolder(root: string) {
    const source = await getDirectorySourceFromUser();
    if (source) selectedRoots.set(root, source);
}

export async function metadataFile(hash: string): Promise<File | null> {
    const db = await openDB();
    const row: ReplayMeta = await read(db.transaction(STORES.meta).objectStore(STORES.meta).get(hash));
    if (!row?.filePath || row.skip) return null;
    const [root, ...parts] = row.filePath.split("/");
    if (!parts.length || parts.some(p => !p || p === "." || p === "..")) return null;
    const selected = selectedRoots.get(root);
    let key = root;
    let entry = await getDirectoryHandle(key);
    if (!entry && !selected) {
        const matches = (await getAllDirectoryHandleEntries()).filter(e => e.displayName === root);
        if (matches.length !== 1) return null;
        key = matches[0].key;
        entry = await getDirectoryHandle(key);
    }
    const handle = selected?.kind === "handle" ? selected.handle : selected ? null : entry?.handle;
    let file: File;
    if (handle) {
        let directory = handle;
        for (const part of parts.slice(0, -1)) directory = await directory.getDirectoryHandle(part);
        file = await (await directory.getFileHandle(parts[parts.length - 1])).getFile();
    } else {
        const files = selected?.kind === "files" ? selected.files : getSessionFallbackFiles(key);
        const matches = files?.filter(f => toFallbackPath(f, root) === row.filePath);
        if (!matches || matches.length !== 1) return null;
        file = matches[0];
    }
    return (row.size && row.size !== file.size) || (row.lastModified && row.lastModified !== file.lastModified)
        ? null : file;
}

type BrawlUpdate = Pick<ReplayDto, "gametime" | "title" | "baseBuild" | "randomSeed" | "recordingDurationMs" | "brawlModifiers">
    & { players: { toonId: ToonIdDto; auraPicks?: ReplayPlayerDto["auraPicks"] }[] };

function key(id: ToonIdDto): string {
    return `${id.region}-${id.realm}-${id.id}`;
}

// Update just the captured facts. In particular, never enter the metadata sync queue.
export async function saveBrawl(hash: string, value: BrawlUpdate): Promise<boolean> {
    const db = await openDB();
    const tx = db.transaction([STORES.meta, STORES.replays], "readwrite");
    const replays = tx.objectStore(STORES.replays);
    const [replay, row]: [ReplayDto, ReplayMeta] = await Promise.all([
        read(replays.get(hash)), read(tx.objectStore(STORES.meta).get(hash))
    ]);
    if (!row || row.skip || !replay || replay.gameMode !== BRAWL_COMMANDERS ||
        replay.brawlModifiers?.length || !value.brawlModifiers?.length ||
        replay.gametime !== value.gametime || replay.title !== value.title || replay.baseBuild !== value.baseBuild ||
        (replay.randomSeed ?? null) !== (value.randomSeed ?? null) ||
        (replay.recordingDurationMs ?? null) !== (value.recordingDurationMs ?? null)) return false;

    const picks = new Map(value.players.map(p => [key(p.toonId), p.auraPicks]));
    if (picks.size !== replay.players.length || picks.size !== value.players.length) return false;
    for (const player of replay.players) {
        const id = key(player.player.toonId);
        if (!picks.has(id)) return false;
        player.auraPicks = picks.get(id);
        picks.delete(id);
    }
    replay.brawlModifiers = value.brawlModifiers;
    replays.put(replay);
    await commit(tx);
    return true;
}

// Reimport may fill a missing list or extend a compatible prefix. Keep the
// existing sequence when a shorter or inconsistent recording arrives.
export function preserveBrawl(saved: ReplayDto, incoming: ReplayDto) {
    if (!saved.brawlModifiers?.length) return;
    const players = new Map(saved.players.map(p => [key(p.player.toonId), p]));
    const pairs = incoming.players.map(player => ({
        player, previous: players.get(key(player.player.toonId))
    }));
    const compatible = JSON.stringify(saved.brawlModifiers) === JSON.stringify(incoming.brawlModifiers)
        && pairs.length === players.size && pairs.every(({ player, previous }) =>
            previous && !player.auraPicks?.some((pick, i) => {
                const known = previous.auraPicks?.[i];
                return known && (pick.name !== known.name || pick.gameLoop !== known.gameLoop);
            }));
    incoming.brawlModifiers = saved.brawlModifiers;
    for (const { player, previous } of pairs) {
        if (!compatible || (previous?.auraPicks?.length ?? 0) > (player.auraPicks?.length ?? 0))
            player.auraPicks = previous?.auraPicks;
    }
}

type Evidence = Pick<ReplayDto, "gametime" | "randomSeed" | "recordingDurationMs" | "gameStartTime" | "gameStartTimeSource">;

export async function saveMetadata(hash: string, value: Evidence, digest: string | null): Promise<boolean> {
    const db = await openDB();
    const tx = db.transaction([STORES.meta, STORES.replays], "readwrite");
    const replays = tx.objectStore(STORES.replays), metas = tx.objectStore(STORES.meta);
    const [replay, row]: [ReplayDto, ReplayMeta] = await Promise.all([read(replays.get(hash)), read(metas.get(hash))]);
    if (!row || row.skip || !replay || replay.gametime !== value.gametime ||
        (replay.randomSeed != null && replay.randomSeed !== value.randomSeed) ||
        (replay.recordingDurationMs != null && replay.recordingDurationMs !== value.recordingDurationMs)) return false;
    replay.randomSeed ??= value.randomSeed;
    if (replay.recordingDurationMs == null && value.recordingDurationMs != null) {
        replay.recordingDurationMs = value.recordingDurationMs;
        replay.gameStartTime = value.gameStartTime;
        replay.gameStartTimeSource = value.gameStartTimeSource;
    }
    if (row.uploaded === 1) row.metadataPending = true;
    else { row.matchVersion = 1; row.matchDigest = digest; }
    replays.put(replay);
    metas.put(row);
    await commit(tx);
    return true;
}

export async function metadataBatch(hashes: string[]) {
    const db = await openDB();
    const tx = db.transaction([STORES.meta, STORES.replays, STORES.config]);
    const config = await read(tx.objectStore(STORES.config).get("app"));
    if (!config?.uploadCredential) return [];
    const result = [];
    for (const hash of hashes.slice(0, 50)) {
        const meta: ReplayMeta = await read(tx.objectStore(STORES.meta).get(hash));
        if (!meta?.metadataPending || meta.uploaded !== 1 || meta.skip || config.ignoreReplays?.includes(meta.filePath)) continue;
        const replay: ReplayDto = await read(tx.objectStore(STORES.replays).get(hash));
        if (replay) result.push({ hash, gametime: replay.gametime, randomSeed: replay.randomSeed,
            recordingDurationMs: replay.recordingDurationMs });
    }
    return result;
}

export async function confirmMetadata(items: {hash: string, digest: string | null, randomSeed?: number,
    recordingDurationMs?: number}[]) {
    const db = await openDB();
    const tx = db.transaction([STORES.meta, STORES.replays], "readwrite");
    const store = tx.objectStore(STORES.meta);
    for (const item of items) {
        const row: ReplayMeta = await read(store.get(item.hash));
        const replay: ReplayDto = await read(tx.objectStore(STORES.replays).get(item.hash));
        if (!row?.metadataPending || !replay || replay.randomSeed != item.randomSeed ||
            replay.recordingDurationMs != item.recordingDurationMs) continue;
        row.metadataPending = false;
        row.matchVersion = 1;
        row.matchDigest = item.digest;
        store.put(row);
    }
    await commit(tx);
}

export async function metadataCheckpoint(progress: unknown, brawl = false) {
    const db = await openDB();
    const tx = db.transaction(STORES.config, "readwrite");
    tx.objectStore(STORES.config).put(progress, checkpoint(brawl));
    await commit(tx);
}
