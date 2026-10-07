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
const pollDelayMs = 1000;
const seconds = new Intl.NumberFormat(undefined, { minimumFractionDigits: 1, maximumFractionDigits: 1 });

let runId = 0;
let statusUrl = null;
let polling = false;
let requestInFlight = false;
let canResume = false;
let hasJob = false;
let pollCount = 0;
let startedAt = 0;
let stoppedAt = null;
let pollTimer = null;
let elapsedTimer = null;

const providerLabel = provider => provider === "FAKE" ? "Fake" : "OpenAI";
const elapsedText = () => `${seconds.format(((stoppedAt ?? performance.now()) - startedAt) / 1000)} s`;

function updateControls() {
  const busy = requestInFlight || polling;
  message.disabled = busy;
  providerSelect.disabled = busy;
  sendButton.disabled = busy;
  sendButton.textContent = requestInFlight && !hasJob
    ? "Submitting…" : hasJob ? "Start new request" : "Start background request";
  stopButton.hidden = !polling;
  resumeButton.hidden = !canResume || polling;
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
  resetAnswer(`${providerLabel(provider)} · polling job`,
    "Waiting for a completed answer. Polling does not deliver partial text.");
}

function beginRequest(method, path, detail) {
  const row = byId("activity-body").insertRow();
  row.insertCell().textContent = elapsedText();
  row.cells[0].className = "measurement text-body-secondary";
  const requestCell = row.insertCell();
  const title = document.createElement("span");
  title.className = "event-title";
  title.textContent = method === "POST" ? "POST /background" : "GET status URL";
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

function schedulePoll(run) {
  clearTimeout(pollTimer);
  pollTimer = setTimeout(() => poll(run), pollDelayMs);
}

async function submit(event) {
  event.preventDefault();
  if (requestInFlight || polling) return;
  const prompt = message.value.trim();
  if (!prompt) {
    message.setCustomValidity("Enter a prompt before starting a request.");
    message.reportValidity();
    return;
  }

  const provider = providerSelect.value;
  const run = ++runId;
  clearTimeout(pollTimer);
  clearInterval(elapsedTimer);
  statusUrl = null;
  polling = false;
  canResume = false;
  hasJob = false;
  pollCount = 0;
  startedAt = performance.now();
  stoppedAt = null;
  resetJobDisplay(provider);
  byId("elapsed").textContent = elapsedText();
  elapsedTimer = setInterval(() => {
    if (run === runId) byId("elapsed").textContent = elapsedText();
  }, 100);

  requestInFlight = true;
  setState("Submitting", "Waiting for 202 Accepted…", "primary");
  const entry = beginRequest("POST", "/background", "Waiting for acceptance");
  try {
    const query = new URLSearchParams({ message: prompt, provider });
    const response = await fetch(`/background?${query}`, { method: "POST" });
    if (run !== runId) return;
    recordResponse(entry, response);
    const job = await readResponse(response);
    const location = response.headers.get("Location");
    if (response.status !== 202 || !location || typeof job?.id !== "string") {
      throw new Error("The API did not return the expected job ID and Location.");
    }

    statusUrl = new URL(location, window.location.href);
    hasJob = true;
    canResume = true;
    polling = true;
    byId("job-id").textContent = job.id;
    byId("status-url").textContent = location;
    byId("accepted-time").textContent = elapsedText();
    byId("acceptance").hidden = false;
    entry.state.textContent = "Accepted, not completed";
    setState("Accepted", "First status check in 1 second.", "primary");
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
      if (polling) schedulePoll(run);
    }
  }
}

async function poll(run) {
  if (run !== runId || !polling || requestInFlight || !statusUrl) return;
  requestInFlight = true;
  pollCount++;
  byId("poll-count").textContent = String(pollCount);
  setState("Polling", `Status check #${pollCount} is in flight…`, "primary");
  const entry = beginRequest("GET", statusUrl.pathname, `Poll #${pollCount}`);
  try {
    const response = await fetch(statusUrl, { cache: "no-store" });
    if (run !== runId) return;
    recordResponse(entry, response);
    if (response.status === 404 || response.status === 410) {
      hasJob = false;
      canResume = false;
    }
    const job = await readResponse(response);
    if (job?.status === "Completed") {
      polling = false;
      canResume = false;
      hasJob = false;
      statusUrl = null;
      entry.state.textContent = "Completed";
      const text = job.text ?? "";
      output.textContent = text;
      output.hidden = text.length === 0;
      byId("result-placeholder").hidden = text.length > 0;
      byId("result-placeholder").textContent = "The job completed with an empty answer.";
      stopClock();
      setState("Completed", `Final result received after ${pollCount} checks. The API removed the job.`, "success");
    } else if (job?.status === "InProgress") {
      entry.state.textContent = "InProgress";
      setState("In progress", "HTTP 200 · InProgress. Next check in 1 second.", "primary");
    } else {
      throw new Error(`Unexpected job status: ${job?.status ?? "missing"}.`);
    }
  } catch (error) {
    if (run !== runId) return;
    polling = false;
    entry.state.textContent = "Status unavailable";
    showError(`${error.message} ${canResume ? "Resume to check the same job." : "The job is unavailable."}`);
    setState("Polling interrupted", "A failed check does not prove provider work failed.", "danger");
  } finally {
    if (run === runId) {
      requestInFlight = false;
      updateControls();
      if (polling) schedulePoll(run);
    }
  }
}

form.addEventListener("submit", submit);
message.addEventListener("input", () => message.setCustomValidity(""));
providerSelect.addEventListener("change", updateProvider);
stopButton.addEventListener("click", () => {
  polling = false;
  clearTimeout(pollTimer);
  setState("Polling stopped", "Provider work continues. Resume checks the same Location.", "secondary");
});
resumeButton.addEventListener("click", () => {
  if (!canResume || !statusUrl || requestInFlight) return;
  errorNotice.hidden = true;
  polling = true;
  setState("Resuming", "Checking the same Location in 1 second.", "primary");
  schedulePoll(runId);
});

updateProvider();
updateControls();
