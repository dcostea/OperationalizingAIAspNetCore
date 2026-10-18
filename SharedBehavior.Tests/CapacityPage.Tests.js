import test from 'node:test';
import assert from 'node:assert/strict';
import { setTimeout as delay } from 'node:timers/promises';
import { compareLatestRun, configureReplicas, classify, summarize, sendRequest, runMeasurement } from '../CapacityTesting/wwwroot/capacity.js';

const settings = { name: '3 APIs', urls: ['http://localhost:1', 'http://localhost:2'],
  requests: 5, burstSize: 3, maxConcurrency: 1, maxP95Ms: 600, maxRejectionPct: 5, message: 'same workload' };
const success = milliseconds => ({ status: 200, milliseconds,
  body: JSON.stringify({ answer: 'useful answer', replica: 'api-1' }) });
const response = (status, body) => new Response(JSON.stringify(body), { status });
const answer = () => response(200, { answer: 'same workload', replica: 'api-1' });

test('only selected replicas are configured before any warmup or measured call', async () => {
  const calls = [];
  const signal = new AbortController().signal;
  const fetchImpl = async (url, options) => {
    calls.push(url);
    assert.equal(options.method, 'POST');
    if (url.includes('/capacity?')) {
      assert.equal(options.body, undefined);
      return response(200, { maxConcurrency: 2 });
    }
    return answer();
  };
  await configureReplicas(settings.urls, 2, signal, fetchImpl);
  await runMeasurement({ ...settings, maxConcurrency: 2 }, { signal, fetchImpl });
  assert.deepEqual(calls.slice(0, 2), settings.urls.map(url => `${url}/capacity?maxConcurrency=2`));
  assert.ok(calls.slice(2).every(url => url.endsWith('/chat')));
  assert.equal(calls.length, 9);
});

test('failed configuration prevents warmups and measurement', async () => {
  const calls = [];
  const signal = new AbortController().signal;
  const fetchImpl = async url => {
    calls.push(url);
    return calls.length === 1 ? response(200, { maxConcurrency: 3 }) : response(409, { title: 'This replica is busy' });
  };
  await assert.rejects(async () => {
    await configureReplicas(settings.urls, 3, signal, fetchImpl);
    await runMeasurement(settings, { signal, fetchImpl });
  }, /This replica is busy/);
  assert.equal(calls.length, 2);
  assert.ok(calls.every(url => url.endsWith('/capacity?maxConcurrency=3')));
});

test('configuration must confirm the requested limit and respect cancellation', async () => {
  const controller = new AbortController();
  await assert.rejects(configureReplicas(settings.urls, 2, controller.signal,
    async () => response(200, { maxConcurrency: 1 })), /did not confirm 2/);
  controller.abort();
  await assert.rejects(configureReplicas(settings.urls, 2, controller.signal,
    async () => assert.fail('No request after cancellation')), { name: 'AbortError' });
});

test('local rejections, unexpected responses, and transport failures are distinct', () => {
  assert.equal(classify({ status: 429, body: '{"title":"API capacity reached"}' }).kind, 'api429');
  assert.equal(classify({ status: 500, body: '{"title":"Unexpected failure"}' }).kind, 'other');
  assert.equal(classify({ status: 200, body: '{"replica":"api-1","answer":""}' }).kind, 'other');
  assert.equal(classify({ status: 0, body: '' }).kind, 'transport');
});

test('percentiles exclude failures and source counts account for every request', () => {
  const results = [10, 20, 30, 40, 50].map(success).concat([
    { status: 429, milliseconds: 1, body: '{"title":"API capacity reached"}' },
    { status: 0, milliseconds: 30000, body: '' }, { status: 200, milliseconds: 1, body: '{}' }
  ]);
  const row = summarize(results, 2000, settings);
  assert.equal(row.successes, 5);
  assert.equal(row.p50Ms, 30);
  assert.equal(row.p95Ms, 50);
  assert.equal(row.successRps, 2.5);
  assert.equal(row.api429s, 1);
  assert.equal(row.transportErrors, 1);
  assert.equal(row.other, 1);
  assert.equal(row.successes + row.api429s + row.errors, row.requests);
  assert.equal(row.verdict, 'FAIL');
  assert.match(row.reason, /transport/);
  assert.equal(row.replicas, 'api-1');
  assert.equal(row.burstSize, 3);
  assert.equal(row.maxConcurrency, 1);
});

test('retained results snapshot each run settings rather than current controls', () => {
  const controls = { ...settings };
  const first = summarize([success(400)], 500, controls);
  Object.assign(controls, { name: '1 API', message: 'changed prompt', burstSize: 6,
    maxConcurrency: 3, maxP95Ms: 800, maxRejectionPct: 10 });
  const second = summarize([success(450)], 550, controls);
  const snapshot = row => [row.configuration, row.message, row.requests, row.burstSize,
    row.maxConcurrency, row.maxP95Ms, row.maxRejectionPct];
  assert.deepEqual(snapshot(first), ['3 APIs', 'same workload', 1, 3, 1, 600, 5]);
  assert.deepEqual(snapshot(second), ['1 API', 'changed prompt', 1, 6, 3, 800, 10]);
  assert.equal(first.p95Ms, 400);
  assert.equal(second.p95Ms, 450);
});

test('comparison distinguishes replica scale-out from per-API permits', () => {
  const baseline = { ...summarize([success(400)], 400, settings), apis: 1, successRps: 2.5, rejectionPct: 66.7 };
  const scaled = { ...baseline, apis: 3, successRps: 7.5, rejectionPct: 0, p95Ms: 410 };
  const result = compareLatestRun([baseline, scaled]);
  assert.equal(result.kind, 'Replica count');
  assert.equal(result.throughputRatio, 3);
  assert.equal(result.rejectionChange, -66.7);
  assert.equal(result.p95Change, 10);
  assert.equal(result.baselineRow, 1);
  assert.equal(result.currentRow, 2);
  const morePermits = { ...baseline, maxConcurrency: 2, successRps: 5, rejectionPct: 33.3 };
  assert.equal(compareLatestRun([baseline, morePermits]).kind, 'Permits per API');
  const reduced = compareLatestRun([scaled, baseline]);
  assert.equal(reduced.throughputRatio, 1 / 3);
  assert.equal(reduced.p95Change, -10);
});

test('comparison skips mismatched workloads, mixed changes, and unusable runs', () => {
  const baseline = { ...summarize([success(400)], 400, settings), apis: 1 };
  const current = { ...baseline, apis: 3 };
  assert.equal(compareLatestRun([]), null);
  assert.equal(compareLatestRun([baseline]), null);
  for (const change of [{ message: 'different' }, { requests: 2 }, { burstSize: 6 },
    { maxP95Ms: 900 }, { maxRejectionPct: 10 }, { maxConcurrency: 3 },
    { errors: 1 }, { successRps: 0 }, { p95Ms: null }]) {
    assert.equal(compareLatestRun([baseline, { ...current, ...change }]), null);
  }
  assert.equal(compareLatestRun([baseline, { ...baseline, errors: 1 }, current]).baselineRow, 1);
  assert.equal(compareLatestRun([baseline, { ...baseline }]), null);
});

test('target boundaries use raw values', () => {
  const pass = summarize([success(600)], 1000, settings);
  const fail = summarize([success(600.01)], 1000, settings);
  assert.equal(pass.verdict, 'PASS');
  assert.equal(fail.verdict, 'FAIL');
  const rejectionBoundary = Array.from({ length: 19 }, () => success(400));
  rejectionBoundary.push({ status: 429, body: '{"title":"API capacity reached"}', milliseconds: 1 });
  assert.equal(summarize(rejectionBoundary, 1000, settings).verdict, 'PASS');
});

test('no-success responses cannot fabricate latency measurements', () => {
  const row = summarize([{ status: 0, body: '', milliseconds: 10 }], 20, settings);
  assert.equal(row.p95Ms, null);
  assert.equal(row.p50Ms, null);
  assert.equal(row.successRps, 0);
  assert.equal(row.verdict, 'FAIL');
});

test('each HTTP duration is independent', async () => {
  let release;
  let slowDone = false;
  const gate = new Promise(resolve => { release = resolve; });
  const urls = [];
  const fetchImpl = async (url, options) => {
    urls.push(url);
    assert.equal(JSON.parse(options.body).message, 'same workload');
    assert.equal(options.credentials, 'omit');
    if (url.includes('slow')) await gate;
    return answer();
  };
  const signal = new AbortController().signal;
  const slow = sendRequest('http://slow', 'same workload', signal, fetchImpl).then(result => { slowDone = true; return result; });
  const fast = await sendRequest('http://fast', 'same workload', signal, fetchImpl);
  assert.equal(slowDone, false);
  await delay(100);
  release();
  const completed = await slow;
  assert.ok(completed.milliseconds - fast.milliseconds >= 90);
  assert.ok(urls.every(url => url.endsWith('/chat')));
});

test('HTTP failures remain responses; network failures and timeouts are counted', async () => {
  const signal = new AbortController().signal;
  const http = await sendRequest('http://test', 'test', signal, async () => response(429, { title: 'API capacity reached' }));
  assert.equal(http.status, 429);
  const network = await sendRequest('http://test', 'test', signal, async () => { throw new TypeError('network'); });
  assert.equal(network.status, 0);
  const timeout = await sendRequest('http://test', 'test', signal, (_, options) => new Promise((resolve, reject) => {
    const timer = setTimeout(() => resolve(answer()), 1000);
    options.signal.addEventListener('abort', () => { clearTimeout(timer); reject(options.signal.reason); }, { once: true });
  }), 10);
  assert.equal(timeout.status, 0);
  assert.equal(timeout.failure, 'Request timed out');
});

test('warmups are excluded, bursts do not overlap, and final partial burst is exact', async () => {
  let calls = 0;
  let active = 0;
  let peak = 0;
  const progress = [];
  const events = [];
  const fetchImpl = async () => {
    calls++;
    active++;
    peak = Math.max(peak, active);
    await delay(5);
    active--;
    return answer();
  };
  const row = await runMeasurement(settings, { signal: new AbortController().signal, fetchImpl,
    onProgress: event => { if (event.phase === 'burst') assert.equal(active, 0); progress.push(event); },
    onRequest: event => events.push(event) });
  assert.equal(calls, 7); // Two warmups, five measured requests.
  assert.equal(peak, 3);
  assert.equal(row.requests, 5);
  assert.equal(row.successes, 5);
  assert.equal(events.filter(event => event.state === 'pending').length, 5);
  assert.equal(events.filter(event => event.state === 'success').length, 5);
  assert.deepEqual(events.filter(event => event.state === 'pending').map(event => event.url),
    [settings.urls[0], settings.urls[1], settings.urls[0], settings.urls[1], settings.urls[0]]);
  assert.equal(progress.filter(event => event.phase === 'burst').length, 2);
});

test('failed warmup stops before measured calls', async () => {
  let calls = 0;
  await assert.rejects(runMeasurement(settings, { signal: new AbortController().signal,
    fetchImpl: async () => { calls++; return response(503, { title: 'Replica unavailable' }); } }), /Replica unavailable/);
  assert.equal(calls, 1);
});

test('stopping aborts all outstanding requests and does not produce a verdict', async () => {
  const controller = new AbortController();
  let calls = 0;
  let active = 0;
  const fetchImpl = async (_, options) => {
    if (++calls <= settings.urls.length) return answer();
    active++;
    return new Promise((resolve, reject) => {
      options.signal.addEventListener('abort', () => { active--; reject(options.signal.reason); }, { once: true });
    });
  };
  await assert.rejects(runMeasurement(settings, { signal: controller.signal, fetchImpl,
    onProgress: event => { if (event.phase === 'burst') setTimeout(() => controller.abort(), 5); } }), { name: 'AbortError' });
  assert.equal(active, 0);
  assert.equal(calls, 5);
});
