"use strict";

const byId = id => document.getElementById(id);
const form = byId("prompt-form");
const message = byId("message");
const sendButton = byId("send-btn");
const stopButton = byId("stop-btn");
const resumeButton = byId("resume-btn");
const errorNotice = byId("error");
const output = byId("output");
const pollDelayMs = 1000;

let phase = "idle";
let polling = false;
let requestInFlight = false;
let canResume = false;
let statusUrl = null;
let pollTimer = null;
let elapsedTimer = null;
let startedAt = 0;
let pollCount = 0;

function elapsedText() {
  return `${((performance.now() - startedAt) / 1000).toFixed(1)}s`;
}

function updateControls() {
  sendButton.disabled = requestInFlight || polling;
  message.disabled = requestInFlight || polling;
  sendButton.textContent = phase === "submitting" ? "Submitting…"
    : polling ? "Request active" : statusUrl ? "Start new request" : "Start background request";
  stopButton.hidden = !polling;
  resumeButton.hidden = !canResume || polling;
  resumeButton.disabled = requestInFlight;
  byId("busy-spinner").classList.toggle("d-none", !requestInFlight && !polling);
}

function setState(nextPhase, label, description, color) {
  phase = nextPhase;
  byId("status-badge").textContent = label;
  byId("status-badge").className = `badge text-bg-${color}`;
  byId("status-message").textContent = description;
  updateControls();
}

function setStep(current) {
  document.querySelectorAll("[data-step]").forEach((element, index) => {
    element.classList.toggle("active", index === current);
    element.classList.toggle("list-group-item-success", index < current);
    if (index === current) element.setAttribute("aria-current", "step");
    else element.removeAttribute("aria-current");
  });
}

function beginRequest(method, path, label) {
  const activity = byId("activity-scroll");
  const followingLatest = activity.scrollHeight - activity.scrollTop - activity.clientHeight <= 32;
  byId("activity-empty")?.remove();
  const row = byId("activity-body").insertRow();
  row.insertCell().textContent = `+${elapsedText()}`;
  const requestCell = row.insertCell();
  requestCell.className = "font-monospace small text-break";
  requestCell.textContent = `${method} ${path}`;
  const http = document.createElement("span");
  http.className = "badge text-bg-secondary";
  http.textContent = "Pending";
  row.insertCell().append(http);
  const state = row.insertCell();
  state.textContent = label;
  if (followingLatest) activity.scrollTop = activity.scrollHeight;
  return { http, state };
}

function recordResponse(entry, response) {
  entry.http.textContent = `${response.status} ${response.statusText}`.trim();
  entry.http.className = `badge text-bg-${response.ok ? "primary" : "danger"}`;
}

async function readResponse(response) {
  if (!response.ok) {
    const problem = response.headers.get("Content-Type")?.includes("json")
      ? await response.json().catch(() => null) : null;
    throw new Error(problem?.detail || problem?.error || problem?.title || `HTTP ${response.status} ${response.statusText}`);
  }
  return response.json();
}

function reportFailure(entry, error, duringPolling) {
  polling = false;
  clearTimeout(pollTimer);
  if (entry.http.textContent === "Pending") {
    entry.http.textContent = "No response";
    entry.http.className = "badge text-bg-danger";
  }
  entry.state.textContent = duringPolling ? "Status unavailable" : "Acceptance not confirmed";
  const help = duringPolling
    ? canResume ? "Resume polling to check the same job. Provider work has not been cancelled."
      : "The job is no longer available. Restarting the API clears its jobs."
    : "Check the API and connection before submitting again; a lost response does not prove that no job was started.";
  errorNotice.textContent = `${error.message} ${help}`;
  errorNotice.hidden = false;
  setState("error", duringPolling ? "Polling interrupted" : "Request interrupted", help, "danger");
  if (!canResume) clearInterval(elapsedTimer);
}

async function submit(event) {
  event.preventDefault();
  if (requestInFlight || polling) return;
  message.setCustomValidity("");
  const prompt = message.value.trim();
  if (!prompt) {
    message.setCustomValidity("Enter a prompt before starting a request.");
    message.reportValidity();
    return;
  }

  clearTimeout(pollTimer);
  clearInterval(elapsedTimer);
  statusUrl = null;
  canResume = false;
  pollCount = 0;
  startedAt = performance.now();
  byId("elapsed").textContent = "0.0s";
  elapsedTimer = setInterval(() => { byId("elapsed").textContent = elapsedText(); }, 1000);
  byId("poll-count").textContent = "0";
  byId("accepted-time").textContent = "—";
  byId("job-id").textContent = "—";
  byId("status-url").textContent = "—";
  byId("acceptance").hidden = true;
  byId("activity-body").replaceChildren();
  byId("result-placeholder").hidden = false;
  byId("result-badge").textContent = "Not ready";
  byId("result-badge").className = "badge text-bg-secondary";
  output.textContent = "";
  output.hidden = true;
  errorNotice.hidden = true;
  requestInFlight = true;
  setStep(0);
  setState("submitting", "Submitting", "Waiting for the API to accept the request…", "primary");
  const entry = beginRequest("POST", "/background", "Waiting for acceptance");

  try {
    const response = await fetch(`/background?message=${encodeURIComponent(prompt)}`, { method: "POST" });
    recordResponse(entry, response);
    const job = await readResponse(response);
    if (response.status !== 202) throw new Error(`Expected 202 Accepted; received ${response.status}.`);

    const location = response.headers.get("Location");
    if (!location || !job.id) throw new Error("The acceptance response is missing its job ID or Location.");
    const url = new URL(location, window.location.href);
    if (url.origin !== window.location.origin) throw new Error("The status URL must belong to this API.");
    statusUrl = url;
    canResume = true;
    byId("job-id").textContent = job.id;
    byId("status-url").textContent = location;
    byId("accepted-time").textContent = elapsedText();
    byId("acceptance").hidden = false;
    entry.state.textContent = "Accepted (not the final result)";
    polling = true;
    setStep(1);
    setState("accepted", "Accepted", "202 Accepted. First status check in 1 second.", "primary");
    pollTimer = setTimeout(poll, pollDelayMs);
  } catch (error) {
    reportFailure(entry, error, false);
  } finally {
    requestInFlight = false;
    byId("elapsed").textContent = elapsedText();
    updateControls();
  }
}

async function poll() {
  if (!polling || requestInFlight) return;
  requestInFlight = true;
  pollCount++;
  byId("poll-count").textContent = pollCount;
  setStep(2);
  setState("polling", "Polling", `Status check #${pollCount} is in flight…`, "primary");
  const entry = beginRequest("GET", statusUrl.pathname + statusUrl.search, `Poll #${pollCount}`);

  try {
    const response = await fetch(statusUrl, { cache: "no-store" });
    recordResponse(entry, response);
    if (response.status === 404 || response.status === 410) canResume = false;
    const job = await readResponse(response);
    entry.state.textContent = `Poll #${pollCount} · ${job.status}`;

    if (job.status === "Completed") {
      polling = false;
      canResume = false;
      clearInterval(elapsedTimer);
      setStep(3);
      setState("completed", "Completed", `The answer is ready after ${pollCount} status check${pollCount === 1 ? "" : "s"}.`, "success");
      byId("result-badge").textContent = "Completed";
      byId("result-badge").className = "badge text-bg-success";
      byId("result-placeholder").hidden = true;
      output.textContent = job.text || "The job completed with an empty answer.";
      output.hidden = false;
      output.focus({ preventScroll: true });
    } else if (job.status === "InProgress") {
      if (polling) {
        setState("polling", "Polling", `Poll #${pollCount}: HTTP ${response.status} · InProgress. Next check in 1 second.`, "primary");
        pollTimer = setTimeout(poll, pollDelayMs);
      } else {
        setState("paused", "Polling stopped", `Poll #${pollCount} finished: InProgress. Resume this job or start a separate request.`, "secondary");
      }
    } else {
      throw new Error(`Unexpected job status: ${job.status ?? "missing"}.`);
    }
  } catch (error) {
    reportFailure(entry, error, true);
  } finally {
    requestInFlight = false;
    byId("elapsed").textContent = elapsedText();
    updateControls();
  }
}

form.addEventListener("submit", submit);
message.addEventListener("input", () => message.setCustomValidity(""));
stopButton.addEventListener("click", () => {
  polling = false;
  clearTimeout(pollTimer);
  setState("paused", "Polling stopped", requestInFlight
    ? "An in-flight check may still finish. Provider work has not been cancelled."
    : "Provider work continues. Resume this job or start a separate request.", "secondary");
});
resumeButton.addEventListener("click", () => {
  if (requestInFlight || !canResume) return;
  errorNotice.hidden = true;
  polling = true;
  poll();
});
