import test from 'node:test';
import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { once } from 'node:events';
import { createServer } from 'node:net';
import { join } from 'node:path';
import { setTimeout as delay } from 'node:timers/promises';
import { fileURLToPath } from 'node:url';

// Exercise the real endpoints with the shared FakeChatClient, without adding test-server packages.
async function startApi(t, scenario = 'None', latencyMs = 1500) {
  const listener = createServer();
  listener.listen(0, '127.0.0.1');
  await once(listener, 'listening');
  const port = listener.address().port;
  await new Promise((resolve, reject) => listener.close(error => error ? reject(error) : resolve()));

  const project = fileURLToPath(new URL('../CapacityTesting', import.meta.url));
  const process = spawn('dotnet', [join(project, 'bin', 'Debug', 'net10.0', 'CapacityTesting.dll'),
    '--urls', `http://127.0.0.1:${port}`, '--CapacityOptions:Replica=endpoint-test',
    '--CapacityOptions:MaxConcurrency=1', `--FakeChatClientOptions:Scenario=${scenario}`,
    `--FakeChatClientOptions:LatencyMs=${latencyMs}`], {
    cwd: project, env: { ...globalThis.process.env, ASPNETCORE_ENVIRONMENT: 'Testing', DOTNET_ENVIRONMENT: 'Testing' }
  });
  let output = '';
  process.stdout.on('data', data => { output += data; });
  process.stderr.on('data', data => { output += data; });
  const exited = once(process, 'exit');
  t.after(async () => {
    if (process.exitCode === null && process.signalCode === null) process.kill();
    await exited;
  });

  const url = `http://127.0.0.1:${port}`;
  const deadline = Date.now() + 15000;
  while (Date.now() < deadline) {
    if (process.exitCode !== null) assert.fail(`API exited during startup:\n${output}`);
    try {
      const response = await fetch(`${url}/health/ready`, { signal: AbortSignal.timeout(500) });
      await response.text();
      assert.equal(response.status, 200);
      return {
        configure: limit => fetch(`${url}/capacity?maxConcurrency=${limit}`, {
          method: 'POST', signal: AbortSignal.timeout(5000)
        }),
        chat: signal => fetch(`${url}/chat`, {
          method: 'POST', headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ message: 'capacity endpoint test' }),
          signal: signal ? AbortSignal.any([signal, AbortSignal.timeout(10000)]) : AbortSignal.timeout(10000)
        })
      };
    } catch (error) {
      // Connection failures are expected only while Kestrel is starting.
      if (!(error instanceof TypeError) && error.name !== 'TimeoutError') throw error;
      await delay(50);
    }
  }
  assert.fail(`API did not become ready:\n${output}`);
}

async function waitForCapacityStatus(api, limit, expected) {
  const deadline = Date.now() + 5000;
  while (Date.now() < deadline) {
    const response = await api.configure(limit);
    const body = await response.json();
    if (response.status === expected) return body;
    assert.equal(response.status, expected === 200 ? 409 : 200);
    await delay(10);
  }
  assert.fail(`Capacity endpoint never returned ${expected}.`);
}

test('capacity endpoint accepts only the browser limits and enforces each against overlapping chat calls', { timeout: 30000 }, async t => {
  // Arrange
  const api = await startApi(t);

  for (const limit of [-1, 0, 4]) {
    const response = await api.configure(limit);
    assert.equal(response.status, 400);
    assert.match((await response.json()).title, /between 1 and 3/);
  }

  for (const limit of [1, 2, 3]) {
    const configured = await api.configure(limit);
    assert.equal(configured.status, 200);
    assert.deepEqual(await configured.json(), { replica: 'endpoint-test', maxConcurrency: limit });

    // Act: keep enough requests overlapping to fill the limit and reject the excess.
    const responses = await Promise.all(Array.from({ length: 6 }, () => api.chat()));
    const results = await Promise.all(responses.map(async response => ({
      status: response.status, body: await response.json()
    })));

    // Assert
    const successes = results.filter(result => result.status === 200);
    const rejections = results.filter(result => result.status === 429);
    assert.equal(successes.length, limit);
    assert.equal(rejections.length, 6 - limit);
    for (const result of successes) {
      assert.deepEqual(result.body, { answer: 'capacity endpoint test', replica: 'endpoint-test' });
    }
    for (const result of rejections) assert.equal(result.body.title, 'API capacity reached');
  }

  // A lower limit can be applied once all successful calls have released their slots.
  const configured = await api.configure(1);
  assert.equal(configured.status, 200);
  assert.equal((await configured.json()).maxConcurrency, 1);
});

test('busy replicas reject reconfiguration and canceled chat calls release their slots', { timeout: 30000 }, async t => {
  // Arrange
  const api = await startApi(t);
  const cancellation = new AbortController();
  const pending = api.chat(cancellation.signal);
  await waitForCapacityStatus(api, 1, 409);

  // Act / Assert
  const busy = await api.configure(3);
  assert.equal(busy.status, 409);
  assert.equal((await busy.json()).title, 'This replica is busy');
  const rejected = await api.chat();
  assert.equal(rejected.status, 429);
  assert.equal((await rejected.json()).title, 'API capacity reached');

  const canceled = assert.rejects(pending, { name: 'AbortError' });
  cancellation.abort();
  await canceled;
  const configured = await waitForCapacityStatus(api, 3, 200);
  assert.equal(configured.maxConcurrency, 3);

  const response = await api.chat();
  assert.equal(response.status, 200);
  assert.equal((await response.json()).answer, 'capacity endpoint test');
});

test('provider failures release the active-call count in finally', { timeout: 30000 }, async t => {
  // Arrange: use a deterministic fake failure, not a real provider call.
  const api = await startApi(t, 'ServiceUnavailable', 0);

  // Act / Assert
  for (let attempt = 0; attempt < 2; attempt++) {
    const failed = await api.chat();
    assert.equal(failed.status, 500);
    await failed.text();
    const configured = await api.configure(1);
    assert.equal(configured.status, 200);
    assert.equal((await configured.json()).maxConcurrency, 1);
  }
});
