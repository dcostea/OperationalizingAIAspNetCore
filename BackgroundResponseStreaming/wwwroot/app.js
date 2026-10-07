"use strict";

const byId = id => document.getElementById(id);
const form = byId("prompt-form");
const message = byId("message");
const providerSelect = byId("provider-select");
const sendButton = byId("send-btn");
const stopButton = byId("stop-btn");
const resumeButton = byId("resume-btn");
const output = byId("output");
const errorNotice = byId("error");
const seconds = new Intl.NumberFormat(undefined, { minimumFractionDigits: 1, maximumFractionDigits: 1 });

let runId = 0;
let statusUrl = null;
let requestInFlight = false;
let canResume = false;
let hasJob = false;
let chunkCount = 0;
let startedAt = 0;
let stoppedAt = null;
let elapsedTimer = null;
let eventSource = null;
let streamEntry = null;

const providerLabel = provider => provider === "FAKE" ? "Fake" : "OpenAI";
const elapsedText = () => `${seconds.format(((stoppedAt ?? performance.now()) - startedAt) / 1000)} s`;

function updateControls() {
  const listening = eventSource !== null;
  const busy = requestInFlight || listening;
  message.disabled = busy;
  providerSelect.disabled = busy;
  sendButton.disabled = busy;
  sendButton.textContent = requestInFlight && !hasJob
    ? "Submitting…" : hasJob ? "Start new request" : "Start background request";
  stopButton.hidden = !listening;
  resumeButton.hidden = !canResume || listening;
}

function setState(label, description, color) {
  byId("status-badge").textContent = label;
  byId("status-badge").className = `badge text-bg-${color}`;
  byId("status-message").textContent = description;
  updateControls();
}

function updateProvider() {
  const fake = providerSelect.value === "FAKE";
  byId("provider-help").className = fake ? "field-help" : "field-help text-warning-emphasis";
  byId("provider-help").textContent = fake
    ? "Simulated local completion. No provider cost."
    : "Real OpenAI calls incur cost. Completion time varies.";
}

function resetAnswer(source, placeholder) {
  byId("result-provider").textContent = source;
  byId("result-placeholder").textContent = placeholder;
  byId("result-placeholder").hidden = false;
  output.textContent = "";
  output.hidden = true;
  errorNotice.hidden = true;
  byId("response-scroll").scrollTop = 0;
}

function resetJobDisplay(provider) {
  byId("job-id").textContent = "—";
  byId("status-url").textContent = "—";
  byId("acceptance").hidden = true;
  byId("accepted-time").textContent = "—";
  byId("poll-count").textContent = "0";
  byId("activity-body").replaceChildren();
  byId("activity-scroll").scrollTop = 0;
  resetAnswer(`${providerLabel(provider)} · streaming job`, "Waiting for background text updates…");
}

function beginRequest(method, path, detail) {
  const row = byId("activity-body").insertRow();
  row.insertCell().textContent = elapsedText();
  row.cells[0].className = "measurement text-body-secondary";
  const requestCell = row.insertCell();
  const title = document.createElement("span");
  title.className = "event-title";
  title.textContent = method === "POST" ? "POST /background" : "GET stream URL";
  title.title = `${method} ${path}`;
  const state = document.createElement("span");
  state.className = "event-detail";
  state.textContent = detail;
  requestCell.append(title, state);
  const http = document.createElement("span");
  http.className = "http-status text-body-secondary";
  http.textContent = "…";
  row.insertCell().append(http);
  byId("activity-scroll").scrollTop = byId("activity-scroll").scrollHeight;
  return { http, state };
}

function recordResponse(entry, response) {
  entry.http.textContent = String(response.status);
  entry.http.className = `http-status ${response.ok ? "text-primary" : "text-danger"}`;
}

async function readResponse(response) {
  if (response.ok) return response.json();
  const problem = response.headers.get("Content-Type")?.includes("json")
    ? await response.json().catch(() => null) : null;
  throw new Error(problem?.detail || problem?.title || `HTTP ${response.status} ${response.statusText}`);
}

function showError(text) {
  errorNotice.textContent = text;
  errorNotice.hidden = false;
}

function stopClock() {
  stoppedAt = performance.now();
  clearInterval(elapsedTimer);
  elapsedTimer = null;
  byId("elapsed").textContent = elapsedText();
}

function closeListener() {
  const source = eventSource;
  eventSource = null;
  if (source) source.close();
}

async function submit(event) {
  event.preventDefault();
  if (requestInFlight || eventSource) return;
  const prompt = message.value.trim();
  if (!prompt) {
    message.setCustomValidity("Enter a prompt before starting a request.");
    message.reportValidity();
    return;
  }

  const provider = providerSelect.value;
  const run = ++runId;
  closeListener();
  clearInterval(elapsedTimer);
  statusUrl = null;
  canResume = false;
  hasJob = false;
  chunkCount = 0;
  startedAt = performance.now();
  stoppedAt = null;
  resetJobDisplay(provider);
  byId("elapsed").textContent = elapsedText();
  elapsedTimer = setInterval(() => {
    if (run === runId) byId("elapsed").textContent = elapsedText();
  }, 100);

  requestInFlight = true;
  setState("Submitting", "Waiting for 202 Accepted…", "primary");
  const entry = beginRequest("POST", "/background", "Creating a streaming background response");
  try {
    const query = new URLSearchParams({ message: prompt, provider });
    const response = await fetch(`/background?${query}`, { method: "POST" });
    if (run !== runId) return;
    recordResponse(entry, response);
    const job = await readResponse(response);
    const location = response.headers.get("Location");
    if (response.status !== 202 || !location || typeof job?.id !== "string") {
      throw new Error("The API did not return the expected job ID and SSE Location.");
    }

    statusUrl = new URL(location, window.location.href);
    hasJob = true;
    canResume = true;
    byId("job-id").textContent = job.id;
    byId("status-url").textContent = location;
    byId("accepted-time").textContent = elapsedText();
    byId("acceptance").hidden = false;
    entry.state.textContent = "Accepted, not completed";
    setState("Accepted", "Opening the returned SSE Location…", "primary");
  } catch (error) {
    if (run !== runId) return;
    entry.state.textContent = "Acceptance not confirmed";
    showError(`${error.message} The page does not retry submissions automatically.`);
    stopClock();
    setState("Request interrupted", "Acceptance was not confirmed.", "danger");
  } finally {
    if (run === runId) {
      requestInFlight = false;
      updateControls();
      if (canResume) listen(run);
    }
  }
}

function listen(run) {
  if (run !== runId || eventSource || requestInFlight || !statusUrl || !canResume) return;
  errorNotice.hidden = true;
  const entry = beginRequest("GET", statusUrl.pathname, "Connecting to the same job");
  streamEntry = entry;
  const source = new EventSource(statusUrl);
  eventSource = source;
  setState("Connecting", "Opening the background stream; no new submission.", "primary");
  const isCurrent = () => run === runId && eventSource === source;

  source.onopen = () => {
    if (!isCurrent()) return;
    entry.http.textContent = "200";
    entry.http.className = "http-status text-primary";
    entry.state.textContent = "Listening";
    setState("Listening", "Background text will appear as it arrives.", "primary");
  };
  source.addEventListener("snapshot", update => {
    if (!isCurrent()) return;
    output.textContent = update.data;
    output.hidden = update.data.length === 0;
    byId("result-placeholder").hidden = update.data.length > 0;
    entry.state.textContent = "Saved text restored; listening for updates";
  });
  source.onmessage = update => {
    if (!isCurrent() || update.data.length === 0) return;
    output.append(document.createTextNode(update.data));
    output.hidden = false;
    byId("result-placeholder").hidden = true;
    chunkCount++;
    byId("poll-count").textContent = String(chunkCount);
    setState("Streaming", "Partial text received. Waiting for confirmed completion.", "primary");
  };
  source.addEventListener("completed", () => {
    if (!isCurrent()) return;
    entry.state.textContent = "Completed";
    closeListener();
    canResume = false;
    hasJob = false;
    statusUrl = null;
    byId("result-placeholder").textContent = "The job completed with an empty answer.";
    stopClock();
    setState("Completed", "The provider stream finished normally. The API removed the completed job.", "success");
  });
  source.onerror = () => {
    if (!isCurrent()) return;
    entry.state.textContent = "Stream interrupted; completion not confirmed";
    if (entry.http.textContent === "…") entry.http.textContent = "—";
    closeListener();
    showError("The stream ended without confirmed completion. Partial text is kept.");
    setState("Stream interrupted", "Resume checks the same job; no automatic retry.", "danger");
  };
}

form.addEventListener("submit", submit);
message.addEventListener("input", () => message.setCustomValidity(""));
providerSelect.addEventListener("change", updateProvider);
stopButton.addEventListener("click", () => {
  if (!eventSource) return;
  closeListener();
  if (streamEntry) streamEntry.state.textContent = "Listening stopped by caller";
  setState("Listening stopped", "Partial text is kept. Resume uses the retained checkpoint.", "secondary");
});
resumeButton.addEventListener("click", () => {
  if (!canResume || !statusUrl || requestInFlight || eventSource) return;
  listen(runId);
});

updateProvider();
updateControls();
