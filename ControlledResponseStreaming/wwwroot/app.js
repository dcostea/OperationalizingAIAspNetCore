const byId = (id) => document.getElementById(id);
const form = byId("prompt-form");
const message = byId("message");
const slowConsumer = byId("slowConsumer");
const streamButton = byId("stream-btn");
const cancelButton = byId("cancel-btn");
const output = byId("output");
const steps = [...document.querySelectorAll("[data-step]")];

let eventSource = null;
let elapsedTimer = null;
let startedAt = 0;
let chunkCount = 0;
let activeStep = 0;

function elapsedText() {
  return `${((performance.now() - startedAt) / 1000).toFixed(1)} s`;
}

function setBadge(id, text, tone) {
  const badge = byId(id);
  badge.className = `badge text-bg-${tone}`;
  badge.textContent = text;
}

function setStatus(text, tone, description) {
  setBadge("status-badge", text, tone);
  byId("status-message").textContent = description;
}

function setStep(index, tone, current = false) {
  steps[index].className = `list-group-item flex-fill px-2 py-2 fw-semibold list-group-item-${tone}`;
  if (current) {
    steps.forEach((step) => step.removeAttribute("aria-current"));
    steps[index].setAttribute("aria-current", "step");
    activeStep = index;
  }
}

function recordActivity(event, detail) {
  const activity = byId("activity-scroll");
  const followingLatest = activity.scrollHeight - activity.scrollTop - activity.clientHeight <= 32;
  const row = byId("activity-body").insertRow();
  row.insertCell().textContent = elapsedText();
  row.insertCell().textContent = event;
  row.insertCell().textContent = detail;
  row.cells[0].className = "text-nowrap font-monospace text-body-secondary";
  row.cells[1].className = "font-monospace";
  if (followingLatest) activity.scrollTop = activity.scrollHeight;
}

function finish(label, tone, description) {
  eventSource.close();
  eventSource = null;
  clearInterval(elapsedTimer);
  byId("elapsed").textContent = elapsedText();
  byId("busy-spinner").classList.add("d-none");
  output.setAttribute("aria-busy", "false");
  message.disabled = false;
  slowConsumer.disabled = false;
  streamButton.disabled = false;
  cancelButton.disabled = true;
  setStatus(label, tone, description);
  setStep(activeStep, tone);
  setStep(3, tone, true);

  const resultLabel = chunkCount === 0 ? "No text" : label === "Completed" ? "Stream complete" : "Partial output";
  setBadge("result-badge", resultLabel, tone);
  if (chunkCount === 0) byId("result-placeholder").textContent = "No text was received.";
  if (chunkCount > 0) output.focus({ preventScroll: true });
  else streamButton.focus({ preventScroll: true });
}

function startStream(event) {
  event.preventDefault();
  if (eventSource) return;
  const prompt = message.value.trim();
  if (!prompt) {
    message.setCustomValidity("Enter a prompt before starting a stream.");
    message.reportValidity();
    return;
  }

  startedAt = performance.now();
  chunkCount = 0;
  steps.forEach((step) => {
    step.className = "list-group-item flex-fill px-2 py-2 fw-semibold";
    step.removeAttribute("aria-current");
  });
  setStep(0, "primary", true);
  byId("activity-body").replaceChildren();
  byId("error").hidden = true;
  byId("first-text-time").textContent = "—";
  byId("chunk-count").textContent = "0";
  byId("elapsed").textContent = "0.0 s";
  byId("busy-spinner").classList.remove("d-none");
  byId("result-placeholder").hidden = false;
  byId("result-placeholder").textContent = "Waiting for the first text update…";
  output.replaceChildren();
  byId("response-scroll").scrollTop = 0;
  output.hidden = true;
  output.setAttribute("aria-busy", "true");
  message.disabled = true;
  slowConsumer.disabled = true;
  streamButton.disabled = true;
  cancelButton.disabled = false;
  setBadge("result-badge", "Waiting", "secondary");
  setStatus("Connecting", "primary", "Opening one HTTP connection to the streaming endpoint.");
  recordActivity("GET /stream", slowConsumer.checked
    ? "Slow consumer: 500 ms per chunk in the SSE writer."
    : "Baseline: no added consumer delay.");
  elapsedTimer = setInterval(() => { byId("elapsed").textContent = elapsedText(); }, 100);

  const source = new EventSource(`/stream?message=${encodeURIComponent(prompt)}&slowConsumer=${slowConsumer.checked}`);
  eventSource = source;

  source.onopen = () => {
    if (source !== eventSource) return;
    setStep(0, "success");
    setStep(1, "primary", true);
    setStatus("Connected", "primary", "SSE connection open. Waiting for the first text update.");
    recordActivity("open", "Connection established; the response is still in progress.");
  };

  source.onmessage = (update) => {
    if (source !== eventSource || update.data.length === 0) return;
    if (chunkCount === 0) {
      byId("first-text-time").textContent = elapsedText();
      byId("result-placeholder").hidden = true;
      output.hidden = false;
      setStep(1, "success");
      setStep(2, "primary", true);
      setStatus("Streaming", "primary", "Receiving text updates on the same HTTP connection.");
      setBadge("result-badge", "Receiving", "primary");
    }
    chunkCount += 1;
    byId("chunk-count").textContent = chunkCount;
    const response = byId("response-scroll");
    const followingLatest = response.scrollHeight - response.scrollTop - response.clientHeight <= 32;
    output.append(document.createTextNode(update.data));
    if (followingLatest) response.scrollTop = response.scrollHeight;
    recordActivity("message", `Chunk #${chunkCount} received.`);
  };

  source.addEventListener("completed", () => {
    if (source !== eventSource) return;
    recordActivity("completed", "The server finished the stream normally.");
    finish("Completed", "success", "Received the completed event. The stream ended normally.");
  });

  source.onerror = () => {
    if (source !== eventSource) return;
    recordActivity("error", "Connection failed or closed without a completed event.");
    byId("error").textContent = "Completion was not confirmed. Any partial text is kept. Check the server logs; this client does not retry automatically.";
    byId("error").hidden = false;
    // Closing here prevents EventSource from reconnecting and starting another generation.
    finish(chunkCount > 0 ? "Interrupted" : "Failed", "danger", "The connection ended before completion was confirmed.");
  };
}

form.addEventListener("submit", startStream);
message.addEventListener("input", () => message.setCustomValidity(""));
cancelButton.addEventListener("click", () => {
  if (!eventSource) return;
  recordActivity("client cancel", "Closed the HTTP connection; no automatic reconnect.");
  finish("Cancelled", "warning", "Connection closed. Any text already received is kept.");
});
