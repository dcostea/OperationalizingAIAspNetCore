import { compareLatestRun, configureReplicas, runMeasurement } from './capacity.js';

const byId = id => document.getElementById(id);
const form = byId('settings');
let controller = null;
let rows = [];
const lanes = new Map();
const chips = new Map();
const labels = { pending: 'Pending', success: '200 OK', api429: 'API 429',
  transport: 'Transport failure', other: 'Other failure', canceled: 'Canceled' };
const format = value => value === null ? '—' : Number(value).toFixed(1);

function element(tag, className, text) {
  const node = document.createElement(tag);
  node.className = className;
  if (text !== undefined) node.textContent = text;
  return node;
}

function replicaUrls() {
  return [61384, 61385, 61386].map(port => `http://${location.hostname}:${port}`);
}

function prepareRequests(count) {
  chips.clear();
  const fragment = document.createDocumentFragment();
  for (let number = 1; number <= count; number++) {
    const chip = element('span', 'request unsent', number);
    const text = `Request ${number}: not sent`;
    chip.setAttribute('role', 'img');
    chip.setAttribute('aria-label', text);
    chip.title = text;
    chips.set(number, chip);
    fragment.append(chip);
  }
  byId('source-requests').replaceChildren(fragment);
  byId('source-count').textContent = `${count} left`;
}

function drawLanes(urls, activeUrls) {
  byId('lanes').replaceChildren();
  lanes.clear();
  urls.forEach((url, index) => {
    const column = element('div', 'col-md-4');
    const card = element('div', `card card-body lane ${activeUrls.includes(url) ? 'active' : 'idle'}`);
    card.append(element('h3', 'h6', `API ${index + 1}`), element('p', 'lane-url text-body-secondary', url));
    const counter = element('p', 'lane-counter', activeUrls.includes(url)
      ? 'Pending: 0 · OK: 0 · rejected: 0'
      : activeUrls.length ? 'Not used in this test' : 'Ready for a test');
    const requests = element('div', 'requests');
    requests.tabIndex = 0;
    requests.setAttribute('role', 'group');
    requests.setAttribute('aria-label', `API ${index + 1} dispatched requests`);
    card.append(counter, requests);
    column.append(card);
    byId('lanes').append(column);
    lanes.set(url, { counter, requests, pending: 0, ok: 0, rejected: 0 });
  });
}

function drawRequest(event) {
  const lane = lanes.get(event.url);
  if (!lane) return;
  if (event.state === 'pending') {
    lane.pending++;
    lane.requests.append(chips.get(event.number));
    byId('source-count').textContent = `${byId('source-requests').childElementCount} left`;
  } else {
    lane.pending--;
    if (event.state === 'success') lane.ok++;
    else if (event.state === 'api429') lane.rejected++;
  }
  const chip = chips.get(event.number);
  chip.className = `request ${event.state}`;
  const text = `Request ${event.number}: ${labels[event.state]}${event.milliseconds === undefined ? '' : `, ${format(event.milliseconds)} ms`}`;
  chip.title = text;
  chip.setAttribute('aria-label', text);
  lane.counter.textContent = `Pending: ${lane.pending} · OK: ${lane.ok} · rejected: ${lane.rejected}`;
}

function appendResult(row) {
  const tr = document.createElement('tr');
  tr.setAttribute('aria-label', `Row ${rows.length}: ${row.configuration}`);
  tr.title = `Row ${rows.length}: ${row.requests} requests · burst ${row.burstSize} · ${row.maxConcurrency} concurrent calls/API`;
  const values = [row.apis, row.successes, row.api429s,
    format(row.rejectionPct), format(row.successRps), format(row.p50Ms), format(row.p95Ms)];
  values.forEach(value => tr.append(element('td', '', value)));
  tr.append(element('td', row.verdict === 'PASS' ? 'text-success fw-bold' : 'text-warning fw-bold', row.verdict));
  byId('results').append(tr);
  if (row.lastAnswer) {
    byId('answer-details').hidden = false;
    byId('answer').textContent = row.lastAnswer;
  }
}

function showComparison() {
  const comparison = compareLatestRun(rows);
  byId('comparison').hidden = !comparison;
  byId('comparison-details').disabled = !comparison;
  if (!comparison) return;
  const { baseline, current } = comparison;
  byId('comparison-heading').textContent = `Rows ${comparison.baselineRow} → ${comparison.currentRow} · ${comparison.kind}: ${comparison.kind === 'Replica count' ? `${baseline.apis} → ${current.apis}` : `${baseline.maxConcurrency} → ${current.maxConcurrency}`}`;
  byId('throughput-change').textContent = `${format(comparison.throughputRatio)}× successful req/s`;
  byId('rejection-change').textContent = `${comparison.rejectionChange > 0 ? '+' : ''}${format(comparison.rejectionChange)} percentage points rejected`;
  byId('latency-change').textContent = `${comparison.p95Change > 0 ? '+' : ''}${format(comparison.p95Change)} ms p95`;
  byId('comparison-capacity').textContent = `${baseline.apis} API(s) × ${baseline.maxConcurrency} permit(s) = ${baseline.apis * baseline.maxConcurrency} total → ${current.apis} API(s) × ${current.maxConcurrency} permit(s) = ${current.apis * current.maxConcurrency} total · burst ${current.burstSize}`;
}

function showDecisions() {
  byId('decisions').replaceChildren();
  rows.forEach((row, index) => {
    const block = element('div', 'decision');
    block.append(element('strong', '', `Row ${index + 1} · ${row.configuration}: target met = ${row.verdict === 'PASS' ? 'YES' : 'NO'}`));
    block.append(element('p', 'small mb-1', `${row.requests} requests · burst ${row.burstSize} · ${row.maxConcurrency} concurrent calls/API`));
    block.append(element('p', 'small mb-1', `Targets: p95 ≤ ${row.maxP95Ms} ms · rejections ≤ ${row.maxRejectionPct}% · no transport/other failures`));
    block.append(element('p', 'small mb-1', `Prompt: ${row.message}`));
    if (row.verdict === 'FAIL') block.append(element('p', 'small mb-1', row.reason));
    block.append(element('p', 'small text-body-secondary mb-0', `Served by: ${row.replicas || 'none'}`));
    byId('decisions').append(block);
  });
}

function clearResults() {
  if (controller) return;
  rows = [];
  byId('results').replaceChildren();
  byId('decisions').replaceChildren();
  byId('answer').textContent = '';
  byId('answer-details').hidden = true;
  byId('comparison').hidden = true;
  byId('comparison-details').disabled = true;
  setBusy(false);
}

function setBusy(busy) {
  byId('inputs').disabled = busy;
  byId('single').disabled = busy;
  byId('triple').disabled = busy;
  byId('clear-results').disabled = busy || rows.length === 0;
  byId('stop').disabled = !busy;
  byId('result-details').disabled = busy || rows.length === 0;
  byId('comparison-details').disabled = busy || byId('comparison').hidden;
}

async function start(mode = 'single') {
  if (controller || !form.reportValidity()) return;
  if (!['http://localhost:61384', 'http://127.0.0.1:61384'].includes(location.origin)) {
    byId('status').textContent = 'Open the comparison at http://localhost:61384. Startup commands are in Demo guide.';
    return;
  }
  const urls = replicaUrls();
  const settings = {
    message: byId('message').value,
    requests: Number(byId('requests').value), burstSize: Number(byId('burst-size').value),
    maxConcurrency: Number(byId('max-concurrency').value),
    maxP95Ms: Number(byId('p95').value),
    maxRejectionPct: Number(byId('rejections').value)
  };
  const configuration = mode === 'single'
    ? { name: '1 API', urls: [urls[0]] }
    : { name: '3 APIs', urls };

  controller = new AbortController();
  const { signal } = controller;
  setBusy(true);
  drawLanes(urls, configuration.urls);
  prepareRequests(settings.requests);
  byId('activity-heading').textContent = 'Request activity';
  try {
    byId('status').textContent = 'Checking API replicas (no chat calls yet)…';
    for (const url of configuration.urls) {
      let response;
      try {
        response = await fetch(`${url}/health/ready`, { credentials: 'omit',
          signal: AbortSignal.any([signal, AbortSignal.timeout(3000)]) });
      } catch (error) {
        if (signal.aborted) throw error;
        const profile = ['CapacityTesting', 'Replica2', 'Replica3'][urls.indexOf(url)];
        throw new Error(`API ${urls.indexOf(url) + 1} is unreachable at ${url}. Test buttons do not start API processes. From the repository root, run in a separate terminal: dotnet run --project .\\CapacityTesting --launch-profile ${profile}`);
      }
      if (!response.ok) throw new Error(`API at ${url} is not ready (HTTP ${response.status}). Check its console logs.`);
    }
    byId('status').textContent = `Setting ${settings.maxConcurrency} concurrent calls per API…`;
    await configureReplicas(configuration.urls, settings.maxConcurrency, signal);
    const row = await runMeasurement({ ...settings, ...configuration }, {
      signal, onRequest: drawRequest,
      onProgress: progress => {
        byId('activity-heading').textContent = configuration.name;
        byId('status').textContent = `${configuration.name} · ${progress.phase === 'warmup' ? 'warming up (excluded)' : `burst ${progress.number}/${progress.total}`}`;
      }
    });
    byId('activity-heading').textContent = `${configuration.name} · finished`;
    rows.push({ ...row, apis: configuration.urls.length });
    appendResult(rows.at(-1));
    showDecisions();
    showComparison();
    byId('status').textContent = 'Complete. Result added to the table; compare runs with matching workload and targets.';
  } catch (error) {
    controller.abort();
    byId('status').textContent = error.name === 'AbortError'
      ? 'Test stopped. Completed rows are retained; the interrupted run has no verdict.'
      : `Test could not finish: ${error.message}`;
  } finally {
    controller = null;
    setBusy(false);
  }
}

document.querySelectorAll('[data-dialog]').forEach(button => {
  button.addEventListener('click', () => byId(button.dataset.dialog).showModal());
});
document.querySelectorAll('[data-close]').forEach(button => {
  button.addEventListener('click', () => button.closest('dialog').close());
});
form.addEventListener('submit', event => { event.preventDefault(); start(); });
byId('clear-results').addEventListener('click', clearResults);
byId('triple').addEventListener('click', () => start('triple'));
byId('stop').addEventListener('click', () => controller?.abort());
byId('requests').addEventListener('input', event => {
  if (!controller && event.target.validity.valid) prepareRequests(Number(event.target.value));
});
drawLanes(replicaUrls(), []);
prepareRequests(Number(byId('requests').value));
