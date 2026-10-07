const byId = (id) => document.getElementById(id);
const form = byId("prompt-form");
const message = byId("message");
const providerSelect = byId("provider-select");
const slowConsumer = byId("slowConsumer");
const streamButton = byId("stream-btn");
const cancelButton = byId("cancel-btn");
const output = byId("output");
const secondsFormat = new Intl.NumberFormat(undefined, { minimumFractionDigits: 1, maximumFractionDigits: 1 });
const numberFormat = new Intl.NumberFormat();

let eventSource = null;
let elapsedTimer = null;
let startedAt = 0;
let stoppedAt = null;
let chunkCount = 0;

function providerLabel(provider) {
  return provider === "FAKE" ? "Fake" : "OpenAI";
}

function setControls(running) {
  message.disabled = running;
  providerSelect.disabled = running;
  slowConsumer.disabled = running;
  streamButton.disabled = running;
  cancelButton.disabled = !running;
}

function updateProviderSelection() {
  if (eventSource) return;
  const fake = providerSelect.value === "FAKE";
  byId("provider-name").textContent = providerLabel(providerSelect.value);
  byId("generation-delay").textContent = fake ? "Configured" : "Variable";
  byId("generation-help").textContent = fake ? "Chunk interval from appsettings.json" : "OpenAI controls generation speed";
  byId("provider-help").className = fake ? "field-help" : "field-help text-warning-emphasis";
  byId("provider-help").textContent = fake
    ? "Local fake provider. No provider cost."
    : "Real OpenAI calls incur cost. Speed and answer length vary.";
}

function updateConsumerMode() {
  if (eventSource) return;
  byId("consumer-delay").textContent = slowConsumer.checked ? "Configured" : "None";
}

function showError(description) {
  byId("error").textContent = description;
  byId("error").hidden = false;
}

function elapsedText() {
  return `${secondsFormat.format(((stoppedAt ?? performance.now()) - startedAt) / 1000)} s`;
}

function setStatus(text, tone, description) {
  byId("status-badge").className = `badge text-bg-${tone}`;
  byId("status-badge").textContent = text;
  byId("status-message").textContent = description;
}

function recordActivity(event, detail) {
  const activity = byId("activity-scroll");
  const followingLatest = activity.scrollHeight - activity.scrollTop - activity.clientHeight <= 32;
  const row = byId("activity-body").insertRow();
  row.insertCell().textContent = elapsedText();
  const cell = row.insertCell();
  const title = document.createElement("span");
  title.className = "event-title";
  title.textContent = event;
  const description = document.createElement("span");
  description.className = "event-detail";
  description.textContent = detail;
  cell.append(title, description);
  row.cells[0].className = "measurement text-body-secondary";
  if (followingLatest) activity.scrollTop = activity.scrollHeight;
}

function finish(label, tone, description, emptyText = "No text was received.") {
  const restoreFocus = document.activeElement === streamButton || document.activeElement === cancelButton
    || document.activeElement === document.body;
  const source = eventSource;
  // Invalidate callbacks before closing so late events cannot update a stopped or newer run.
  eventSource = null;
  if (source) source.close();
  stoppedAt = performance.now();
  clearInterval(elapsedTimer);
  elapsedTimer = null;
  byId("elapsed").textContent = elapsedText();
  byId("settings-scope").textContent = "Next request";
  output.setAttribute("aria-busy", "false");
  setControls(false);
  setStatus(label, tone, description);
  if (chunkCount === 0) byId("result-placeholder").textContent = emptyText;
  if (restoreFocus) (chunkCount > 0 ? output : streamButton).focus({ preventScroll: true });
}

function startStream(event) {
  event.preventDefault();
  if (eventSource) return;
  const prompt = message.value.trim();
  if (!prompt) {
    message.setCustomValidity("Enter a prompt before starting a stream.");
    message.focus();
    message.reportValidity();
    return;
  }

  const provider = providerSelect.value;
  startedAt = performance.now();
  stoppedAt = null;
  chunkCount = 0;
  byId("activity-body").replaceChildren();
  byId("error").hidden = true;
  byId("first-text-time").textContent = "—";
  byId("chunk-count").textContent = "0";
  byId("elapsed").textContent = `${secondsFormat.format(0)} s`;
  byId("settings-scope").textContent = "Active request";
  byId("result-provider").textContent = `${providerLabel(provider)} · this result`;
  byId("result-placeholder").hidden = false;
  byId("result-placeholder").textContent = "Waiting for the first text update…";
  output.replaceChildren();
  byId("response-scroll").scrollTop = 0;
  output.hidden = true;
  output.setAttribute("aria-busy", "true");
  setControls(true);
  setStatus("Connecting", "primary", "Opening one HTTP connection…");
  recordActivity("START", `${providerLabel(provider)}; slow consumer ${slowConsumer.checked ? "enabled" : "disabled"}.`);
  elapsedTimer = setInterval(() => {
    if (eventSource) byId("elapsed").textContent = elapsedText();
  }, 100);

  const query = new URLSearchParams({ message: prompt, provider, slowConsumer: String(slowConsumer.checked) });
  let source;
  try {
    source = new EventSource(`/stream?${query}`);
  } catch {
    showError("This browser could not open a stream. Check that EventSource is supported, then try again.");
    finish("Failed", "danger", "The streaming connection could not be opened.");
    return;
  }
  eventSource = source;

  source.onopen = () => {
    if (source !== eventSource) return;
    setStatus("Waiting", "primary", "HTTP connection open; waiting for text…");
    recordActivity("CONNECTED", "One SSE response.");
  };

  source.onmessage = (update) => {
    if (source !== eventSource || update.data.length === 0) return;
    if (chunkCount === 0) {
      byId("first-text-time").textContent = elapsedText();
      byId("result-placeholder").hidden = true;
      output.hidden = false;
      setStatus("Streaming", "primary", "Text is arriving before the answer is finished.");
      recordActivity("FIRST TEXT", "Incremental delivery started.");
    }
    chunkCount += 1;
    byId("chunk-count").textContent = numberFormat.format(chunkCount);
    const response = byId("response-scroll");
    const followingLatest = response.scrollHeight - response.scrollTop - response.clientHeight <= 32;
    output.append(document.createTextNode(update.data));
    if (followingLatest) response.scrollTop = response.scrollHeight;
  };

  source.addEventListener("completed", () => {
    if (source !== eventSource) return;
    recordActivity("COMPLETED", `${numberFormat.format(chunkCount)} text chunks received.`);
    finish("Completed", "success", "The server confirmed normal stream completion.", "The stream completed without text.");
  });

  source.onerror = () => {
    if (source !== eventSource) return;
    recordActivity("ERROR", "No completion event; no automatic retry.");
    showError(provider === "OPENAI"
      ? "Completion was not confirmed. Partial text is kept. Check server logs; if OpenAI is not configured, set OpenAI:ApiKey and OpenAI:ModelId on the server, then restart the app. EventSource cannot read the HTTP error details; use Scalar for inspection."
      : "Completion was not confirmed. Partial text is kept. Check server logs, then start again.");
    // Closing prevents EventSource from reconnecting and starting another generation.
    finish(chunkCount > 0 ? "Interrupted" : "Failed", "danger", "The connection ended without confirmed completion. No automatic retry.");
  };
}

updateProviderSelection();
updateConsumerMode();
providerSelect.addEventListener("change", updateProviderSelection);
slowConsumer.addEventListener("change", updateConsumerMode);
form.addEventListener("submit", startStream);
message.addEventListener("input", () => message.setCustomValidity(""));
cancelButton.addEventListener("click", () => {
  if (!eventSource) return;
  recordActivity("STOPPED", "You cancelled; the browser closed the connection.");
  finish("Stopped", "secondary", "Stream stopped. You cancelled this request; partial text is kept. Check server logs to confirm producer cleanup.",
    "Stream stopped before any text arrived.");
});
