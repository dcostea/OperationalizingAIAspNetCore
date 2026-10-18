export async function configureReplicas(urls, maxConcurrency, signal, fetchImpl = globalThis.fetch) {
  for (const url of urls) {
    signal.throwIfAborted();
    const response = await fetchImpl(`${url}/capacity?maxConcurrency=${maxConcurrency}`, {
      method: 'POST', credentials: 'omit',
      signal: AbortSignal.any([signal, AbortSignal.timeout(5000)])
    });
    const body = await response.json().catch(() => null);
    if (!response.ok) {
      throw new Error(`Cannot configure ${url}: ${body?.title ?? `HTTP ${response.status}`}.`);
    }
    if (body?.maxConcurrency !== maxConcurrency) {
      throw new Error(`API at ${url} did not confirm ${maxConcurrency} concurrent calls.`);
    }
  }
}

export function classify(result) {
  let body;
  try { body = JSON.parse(result.body); } catch { body = null; }
  if (result.status === 200 && typeof body?.answer === 'string' && body.answer.trim() &&
      typeof body?.replica === 'string' && body.replica.trim()) {
    return { kind: 'success', body };
  }
  if (result.status === 429 && body?.title === 'API capacity reached') return { kind: 'api429', body };
  return { kind: result.status === 0 ? 'transport' : 'other', body };
}

export async function sendRequest(baseUrl, message, signal, fetchImpl = globalThis.fetch, timeoutMs = 30000) {
  const started = performance.now();
  try {
    const response = await fetchImpl(`${baseUrl.replace(/\/$/, '')}/chat`, {
      method: 'POST', headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ message }), credentials: 'omit',
      signal: AbortSignal.any([signal, AbortSignal.timeout(timeoutMs)])
    });
    const body = await response.text();
    return { status: response.status, body, milliseconds: performance.now() - started };
  } catch (error) {
    if (signal.aborted) throw error;
    return { status: 0, body: '', milliseconds: performance.now() - started,
      failure: error.name === 'TimeoutError' ? 'Request timed out' : 'Request could not complete' };
  }
}

export function summarize(results, durationMs, settings) {
  const classified = results.map(result => ({ ...result, ...classify(result) }));
  const successful = classified.filter(result => result.kind === 'success');
  const durations = successful.map(result => result.milliseconds).sort((a, b) => a - b);
  const percentile = p => durations.length ? durations[Math.ceil(durations.length * p) - 1] : null;
  const count = kind => classified.filter(result => result.kind === kind).length;
  const api429s = count('api429');
  const transportErrors = count('transport');
  const other = count('other');
  const p95Ms = percentile(0.95);
  const rejectionPct = results.length ? 100 * api429s / results.length : 0;
  const reasons = [];
  if (!successful.length) reasons.push('No successful responses');
  if (rejectionPct > settings.maxRejectionPct) reasons.push(`API rejections exceed ${settings.maxRejectionPct}%`);
  if (p95Ms !== null && p95Ms > settings.maxP95Ms) reasons.push(`p95 exceeds ${settings.maxP95Ms} ms`);
  if (transportErrors) reasons.push(`${transportErrors} transport error(s)`);
  if (other) reasons.push(`${other} other failure(s)`);
  return {
    configuration: settings.name, message: settings.message,
    requests: results.length, burstSize: settings.burstSize, maxConcurrency: settings.maxConcurrency,
    maxP95Ms: settings.maxP95Ms, maxRejectionPct: settings.maxRejectionPct,
    successes: successful.length, api429s, transportErrors, other,
    errors: transportErrors + other, rejectionPct,
    successRps: durationMs > 0 ? successful.length * 1000 / durationMs : 0,
    p50Ms: percentile(0.5), p95Ms, durationMs,
    replicas: [...new Set(successful.map(result => result.body.replica))].join(', '),
    verdict: reasons.length ? 'FAIL' : 'PASS', reason: reasons.join('; ') || 'All targets met',
    lastAnswer: successful.at(-1)?.body.answer ?? ''
  };
}

export function compareLatestRun(rows) {
  const current = rows.at(-1);
  if (!current || current.errors || current.successRps <= 0 || current.p95Ms === null) return null;
  const workload = ['message', 'requests', 'burstSize', 'maxP95Ms', 'maxRejectionPct'];
  for (let index = rows.length - 2; index >= 0; index--) {
    const baseline = rows[index];
    if (baseline.errors || baseline.successRps <= 0 || baseline.p95Ms === null ||
        !workload.every(key => baseline[key] === current[key])) continue;
    const scaleOut = baseline.apis !== current.apis && baseline.maxConcurrency === current.maxConcurrency;
    const permits = baseline.apis === current.apis && baseline.maxConcurrency !== current.maxConcurrency;
    if (!scaleOut && !permits) continue;
    return {
      baselineRow: index + 1, currentRow: rows.length,
      kind: scaleOut ? 'Replica count' : 'Permits per API',
      baseline, current,
      throughputRatio: current.successRps / baseline.successRps,
      rejectionChange: current.rejectionPct - baseline.rejectionPct,
      p95Change: current.p95Ms - baseline.p95Ms
    };
  }
  return null;
}

export async function runMeasurement(settings, { signal, onProgress = () => {}, onRequest = () => {}, fetchImpl = globalThis.fetch }) {
  signal.throwIfAborted();
  onProgress({ phase: 'warmup' });
  for (const url of settings.urls) {
    const warmup = await sendRequest(url, settings.message, signal, fetchImpl);
    if (classify(warmup).kind !== 'success') {
      throw new Error(`Warmup at ${url} failed: ${classify(warmup).body?.title ?? warmup.failure ?? 'no usable answer'}. No measured run was completed.`);
    }
  }
  const results = [];
  const started = performance.now();
  for (let start = 0; start < settings.requests; start += settings.burstSize) {
    signal.throwIfAborted();
    const count = Math.min(settings.burstSize, settings.requests - start);
    onProgress({ phase: 'burst', number: Math.floor(start / settings.burstSize) + 1,
      total: Math.ceil(settings.requests / settings.burstSize) });
    const burst = Array.from({ length: count }, async (_, offset) => {
      const number = start + offset + 1;
      const url = settings.urls[(number - 1) % settings.urls.length];
      onRequest({ number, url, state: 'pending' });
      try {
        const result = await sendRequest(url, settings.message, signal, fetchImpl);
        onRequest({ number, url, state: classify(result).kind, milliseconds: result.milliseconds });
        return result;
      } catch (error) {
        onRequest({ number, url, state: 'canceled' });
        throw error;
      }
    });
    const settled = await Promise.allSettled(burst);
    const failed = settled.find(result => result.status === 'rejected');
    if (failed) throw failed.reason;
    results.push(...settled.map(result => result.value));
  }
  signal.throwIfAborted();
  return summarize(results, performance.now() - started, settings);
}
