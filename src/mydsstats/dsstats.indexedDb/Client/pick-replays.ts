import { DirectoryFingerprint, FileInfo, FileInfoRecord, ReplayMeta } from "./dtos";
import { addDirectoryHandle, addFallbackDirectoryFiles, DirectorySource, getDirectoryHandle, getDirectorySourceFromUser, getSessionFallbackFiles, selectFingerprintFiles, updateDirectoryFingerprint, updateDirectoryScanState, verifyDirectoryPermission } from "./file-handle-repository";
import { getFilesFromFolderRecursive } from "./get-files";

const fileHandleMap = new Map<string, File>();

function toLegacyPath(path: string, currentRoot: string, legacyRoot: string): string | null {
    if (!path.startsWith(`${currentRoot}/`)) {
        return null;
    }

    return `${legacyRoot}/${path.slice(currentRoot.length + 1)}`;
}

export async function getReplaysFromFolder(
    startName: string,
    existingPaths: string[],
    count: number,
    dirHandle?: FileSystemDirectoryHandle | null,
    rootKey?: string,
    metas: ReplayMeta[] = [],
    ignoredReplayPaths: string[] = [],
): Promise<FileInfoRecord[]> {
    fileHandleMap.clear(); // reset
    try {
        let previousScanTime = 0;
        let source: DirectorySource | null = null;
        let sourceDisplayName = "";

        if (dirHandle === null || dirHandle === undefined) {
            if (rootKey) {
                const stored = await getDirectoryHandle(rootKey);
                if (stored?.handle) {
                    source = { kind: "handle", handle: stored.handle };
                    dirHandle = stored.handle;
                    sourceDisplayName = stored.displayName || stored.handle.name;
                } else {
                    const sessionFiles = getSessionFallbackFiles(rootKey);
                    if (sessionFiles) {
                        source = {
                            kind: "files",
                            displayName: stored?.displayName || "Replay folder",
                            files: sessionFiles
                        };
                        sourceDisplayName = source.displayName;
                    } else {
                        source = await getDirectorySourceFromUser();
                        if (!source) return [];

                        if (source.kind === "handle") {
                            rootKey = await addDirectoryHandle(source.handle, startName, rootKey);
                            dirHandle = source.handle;
                            sourceDisplayName = source.handle.name;
                        } else {
                            rootKey = await addFallbackDirectoryFiles(source.files, startName, rootKey, stored?.displayName);
                            sourceDisplayName = stored?.displayName || source.displayName;
                        }
                    }
                }
            } else {
                source = await getDirectorySourceFromUser();
                if (!source) return [];

                if (source.kind === "handle") {
                    dirHandle = source.handle;
                    rootKey = await addDirectoryHandle(source.handle, startName, rootKey);
                    sourceDisplayName = source.handle.name;
                } else {
                    rootKey = await addFallbackDirectoryFiles(source.files, startName);
                    sourceDisplayName = source.displayName;
                }
            }
        } else {
            await verifyDirectoryPermission(dirHandle);
            source = { kind: "handle", handle: dirHandle };
            sourceDisplayName = dirHandle.name;
        }

        if (rootKey) {
            const stored = await getDirectoryHandle(rootKey);
            previousScanTime = stored?.lastScannedAt ?? stored?.lastBoundAt ?? 0;
        }

        // Use the UUID (or dirHandle.name as fallback) as the path root so that
        // stored paths are globally unique across handles with the same folder name.
        if (!source) return [];

        const pathRoot = rootKey ?? sourceDisplayName;
        const allRecords = await getFileInfosFromDirectorySource(source, startName, pathRoot);

        const pathPrefixes = new Set<string>([pathRoot]);
        if (sourceDisplayName && sourceDisplayName !== pathRoot) {
            pathPrefixes.add(sourceDisplayName);
        }

        // SC2 can reuse a filename. IndexedDB returns records in hash order, not file order.
        const metaByPath = new Map<string, ReplayMeta[]>();
        for (const meta of metas) {
            if (!pathPrefixes.has(meta.filePath.split("/", 1)[0])) continue;
            const versions = metaByPath.get(meta.filePath);
            if (versions) versions.push(meta);
            else metaByPath.set(meta.filePath, [meta]);
        }
        const knownPaths = new Set(existingPaths);
        const ignoredReplayPathSet = new Set(ignoredReplayPaths);
        if (rootKey) {
            const fingerprintRecords = selectFingerprintFiles(allRecords);
            const fingerprint: DirectoryFingerprint = {
                version: 1,
                files: fingerprintRecords.map((m) => ({
                    name: m.file.name,
                    size: m.file.size,
                    lastModified: m.file.lastModified
                    }))
                };
            await updateDirectoryFingerprint(rootKey, fingerprint);
            await updateDirectoryScanState(rootKey, Date.now());
        }

        const todoRecords = [];
        for (let i = 0; i < allRecords.length; i++) {
            const record = allRecords[i];
            const currentPath = record.record.path;
            if (ignoredReplayPathSet.has(currentPath)) {
                continue;
            }
            const legacyPath = sourceDisplayName !== pathRoot
                ? toLegacyPath(currentPath, pathRoot, sourceDisplayName)
                : null;

            const versions = metaByPath.get(currentPath) ?? (legacyPath ? metaByPath.get(legacyPath) : undefined);
            if (versions) {
                const { size, lastModified } = record.record;
                if (versions.some(m => m.size === size && m.lastModified === lastModified)) continue;
                // Older clients saved zero or missing stamps. Only use the scan time
                // when no recording has enough information for a direct comparison.
                if (!versions.some(m => m.size && m.lastModified)
                    && (!previousScanTime || lastModified <= previousScanTime)) continue;
            } else if (knownPaths.has(currentPath) || (legacyPath && knownPaths.has(legacyPath))) {
                continue;
            }
            todoRecords.push(record);
        }

        // Filter + sort
        const filtered = todoRecords
            .sort((a, b) => b.record.lastModified - a.record.lastModified);

        // Take only {count}; 0 means no limit (all remaining replays)
        const top = count > 0 ? filtered.slice(0, count) : filtered;

        // Store only those files in memory
        for (const { record, file } of top) {
            fileHandleMap.set(record.path, file);
        }

        return top.map(({ record }) => record);
    } catch (error: unknown) {
        console.log("Failed getting file infos: " + (error as Error).message);
        return [];
    }
}

export async function readFileContentStream(path: string): Promise<File> {
    const file = fileHandleMap.get(path);
    if (!file) throw new Error(`File not found: ${path}`);
    return file;
}

async function getFileInfosFromDirectorySource(
    source: DirectorySource,
    startName: string,
    pathRoot: string,
): Promise<FileInfo[]> {
    if (source.kind === "handle") {
        return await getFilesFromFolderRecursive(source.handle, startName, true, pathRoot);
    }

    const out: FileInfo[] = [];
    for (const file of source.files) {
        if (!file.name.startsWith(startName)) continue;

        out.push({
            record: {
                path: toFallbackPath(file, pathRoot),
                name: file.name,
                size: file.size,
                lastModified: file.lastModified,
            },
            file,
        });
    }

    return out;
}

export function toFallbackPath(file: File, pathRoot: string): string {
    const relativePath = file.webkitRelativePath || file.name;
    const parts = relativePath.split("/").filter(Boolean);
    const pathUnderRoot = parts.length > 1 ? parts.slice(1).join("/") : parts.join("/");
    return `${pathRoot}/${pathUnderRoot}`;
}
