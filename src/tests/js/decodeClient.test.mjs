import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import { afterEach, beforeEach, test } from 'node:test';

const source = await readFile(new URL('../../mydsstats/dsstats.pwa/Clients/DecodeClient.razor.js', import.meta.url), 'utf8');
const client = await import(`data:text/javascript;base64,${Buffer.from(source).toString('base64')}`);
const workers = [];

class WorkerStub {
    constructor() { workers.push(this); }
    terminate() { this.terminated = true; }
    postMessage(message) { this.job = message; }
    ready() { this.onmessage({ data: { type: 'ready' } }); }
}

beforeEach(() => {
    workers.length = 0;
    globalThis.Worker = WorkerStub;
    globalThis.document = new EventTarget();
    globalThis.window = new EventTarget();
});
afterEach(() => client.terminateWorkerPool());

test('waits for every worker and dispatches queued replays', async () => {
    client.initWorkerPool(2);
    const ready = client.waitForAllReady();
    const result = client.decodeReplay('AQI=');
    workers[0].ready();
    assert.deepEqual([...workers[0].job.bytes], [1, 2]);
    workers[1].ready();
    await ready;
    workers[0].onmessage({ data: { type: 'result', jobId: workers[0].job.jobId, resultJson: 'decoded' } });
    assert.equal(await result, 'decoded');
});

test('failed resource fetch rejects all startup waiters and permits retry', async () => {
    client.initWorkerPool(2);
    const first = assert.rejects(client.waitForAllReady(), /Failed to fetch/);
    const second = assert.rejects(client.waitForAllReady(), /Failed to fetch/);
    workers[0].onerror({ message: 'Failed to fetch' });
    await Promise.all([first, second]);
    assert.ok(workers.every(worker => worker.terminated));
    await assert.rejects(client.waitForAllReady(), /Failed to fetch/);
    client.initWorkerPool(1);
    workers.at(-1).ready();
    await client.waitForAllReady();
});

test('runtime initialization failure reaches the caller', async () => {
    client.initWorkerPool(1);
    const failed = assert.rejects(client.waitForAllReady(), /runtime boot failed/);
    workers[0].onmessage({ data: { type: 'error', error: 'runtime boot failed' } });
    await failed;
});

test('silent startup times out and terminates the workers', async t => {
    t.mock.timers.enable({ apis: ['setTimeout'] });
    client.initWorkerPool(1);
    const failed = assert.rejects(client.waitForAllReady(), /did not start within 120 seconds/);
    t.mock.timers.tick(120000);
    await failed;
    assert.ok(workers[0].terminated);
});

test('termination settles startup instead of leaving cancellation stuck', async () => {
    client.initWorkerPool(1);
    const cancelled = assert.rejects(client.waitForAllReady(), /stopped/);
    client.terminateWorkerPool();
    await cancelled;
});

test('worker crash rejects active and queued jobs', async () => {
    client.initWorkerPool(1);
    workers[0].ready();
    const active = assert.rejects(client.decodeReplay('AQ=='), /worker crashed/);
    const queued = assert.rejects(client.decodeReplay('Ag=='), /worker crashed/);
    workers[0].onerror({ message: 'worker crashed' });
    await Promise.all([active, queued]);
    await assert.rejects(client.decodeReplay('Aw=='), /worker crashed/);
});

test('partial worker construction failure cleans up already created workers', () => {
    globalThis.Worker = class extends WorkerStub {
        constructor() {
            if (workers.length === 1) throw new Error('Cannot create worker');
            super();
        }
    };
    assert.throws(() => client.initWorkerPool(2), /Cannot create worker/);
    assert.ok(workers[0].terminated);
});

test('message transfer failure rejects the job and stops the pool', async () => {
    client.initWorkerPool(1);
    workers[0].ready();
    workers[0].postMessage = () => { throw new Error('Cannot transfer replay'); };
    await assert.rejects(client.decodeReplay('AQ=='), /Cannot transfer replay/);
    assert.ok(workers[0].terminated);
});

test('worker reports a rejected runtime boot instead of silently abandoning startup', async () => {
    const workerSource = await readFile(new URL('../../mydsstats/dsstats.pwa/Workers/ReplayDecodeWorker.razor.js', import.meta.url), 'utf8');
    const AsyncFunction = Object.getPrototypeOf(async function () {}).constructor;
    const boot = new AsyncFunction('dotnet', 'self', workerSource.replace(/^import .*;\r?\n/gm, ''));
    const messages = [];
    await boot({ create: async () => { throw new Error('Failed to fetch runtime'); } }, {
        postMessage: message => messages.push(message)
    });
    assert.deepEqual(messages, [{ type: 'error', error: 'Error: Failed to fetch runtime' }]);
});
