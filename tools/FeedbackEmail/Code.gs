const MAX_REPORTS_PER_24_HOURS = 100;
const MAX_REPORTS_PER_REPORTER_PER_24_HOURS = 5;
const MAX_REPORT_LENGTH = 10000;
const MAX_ATTACHMENTS = 2;
const MAX_ATTACHMENT_BYTES_PER_FILE = 12500000;
const MAX_ATTACHMENT_BYTES = 25000000;
const REPORTER_STATE_PREFIX = "REPORTER_STATE_";
const REPORTER_STATE_RETENTION_MS = 30 * 24 * 60 * 60 * 1000;

function doPost(event) {
  const properties = PropertiesService.getScriptProperties();
  const recipient = (properties.getProperty("FEEDBACK_EMAIL") || "").trim();
  if (!recipient) return reply(false, "Feedback email is not configured on the server.");
  if (!event || !event.postData || typeof event.postData.contents !== "string") {
    return reply(false, "The report request was invalid.");
  }

  let payload;
  try {
    payload = JSON.parse(event.postData.contents);
  } catch (error) {
    return reply(false, "The report request was invalid.");
  }

  const requestedRecipient = payload && typeof payload.feedbackEmail === "string" ? payload.feedbackEmail.trim() : "";
  const reporterEmail = payload && typeof payload.reporterEmail === "string" ? payload.reporterEmail.trim() : "";
  const reporterId = payload && typeof payload.reporterId === "string" ? payload.reporterId.trim() : "";
  const report = payload && typeof payload.report === "string" ? payload.report.trim() : "";
  if (requestedRecipient.toLowerCase() !== recipient.toLowerCase()) {
    return reply(false, "The configured feedback recipient does not match.");
  }
  if (reporterEmail && !isValidEmail(reporterEmail)) return reply(false, "Enter a valid contact email address.");
  if (!/^steam:[0-9]{1,20}$|^install:[a-f0-9]{32}$/i.test(reporterId)) {
    return reply(false, "The player tracking ID was invalid.");
  }
  if (!report || report.length > MAX_REPORT_LENGTH) {
    return reply(false, `Reports must contain 1-${MAX_REPORT_LENGTH} characters.`);
  }

  let attachments;
  try {
    attachments = parseAttachments(payload.attachments);
  } catch (error) {
    return reply(false, error.message || "The attachments were invalid.");
  }

  const lock = LockService.getScriptLock();
  if (!lock.tryLock(5000)) return reply(false, "The feedback service is busy. Try again shortly.");
  try {
    const state = PropertiesService.getScriptProperties();
    const now = Date.now();
    pruneReporterStates(state, now);

    const blockedIds = (state.getProperty("BLOCKED_REPORTER_IDS") || "")
      .split(/[,\s]+/)
      .filter(Boolean);
    if (blockedIds.indexOf(reporterId) >= 0) {
      return reply(false, "This player is not allowed to submit bug reports.");
    }

    const reporterKey = REPORTER_STATE_PREFIX + reporterId;
    let reporterState = { lastSentAt: 0, count: 0, timestamps: [] };
    const storedReporterState = state.getProperty(reporterKey);
    if (storedReporterState) {
      try {
        reporterState = JSON.parse(storedReporterState);
      } catch (error) {
        return reply(false, "The player report-tracking state is invalid.");
      }
      if (!reporterState || typeof reporterState.lastSentAt !== "number" ||
          !Number.isFinite(reporterState.lastSentAt) || !Number.isInteger(reporterState.count) ||
          reporterState.count < 0) {
        return reply(false, "The player report-tracking state is invalid.");
      }
      if (!Object.prototype.hasOwnProperty.call(reporterState, "timestamps")) {
        reporterState.timestamps = reporterState.lastSentAt > now - 24 * 60 * 60 * 1000
          ? [reporterState.lastSentAt]
          : [];
      } else if (!Array.isArray(reporterState.timestamps)) {
        return reply(false, "The player report-tracking state is invalid.");
      }
      if (reporterState.timestamps.some(time => typeof time !== "number" || !Number.isFinite(time))) {
        return reply(false, "The player report-tracking state is invalid.");
      }
    }
    reporterState.timestamps = reporterState.timestamps
      .filter(time => time <= now && time > now - 24 * 60 * 60 * 1000);
    if (reporterState.timestamps.length >= MAX_REPORTS_PER_REPORTER_PER_24_HOURS) {
      return reply(false, `Each player can submit up to ${MAX_REPORTS_PER_REPORTER_PER_24_HOURS} reports per rolling 24 hours.`);
    }

    const storedTimes = state.getProperty("REPORT_TIMESTAMPS");
    let timestamps;
    if (storedTimes) {
      try {
        timestamps = JSON.parse(storedTimes);
      } catch (error) {
        return reply(false, "The feedback service rate-limit state is invalid.");
      }
      if (!Array.isArray(timestamps) || timestamps.some(time => typeof time !== "number" || !Number.isFinite(time))) {
        return reply(false, "The feedback service rate-limit state is invalid.");
      }
    } else {
      const legacyCount = Number(state.getProperty("REPORT_COUNT") || "0");
      timestamps = Number.isInteger(legacyCount) && legacyCount > 0
        ? Array(Math.min(legacyCount, MAX_REPORTS_PER_24_HOURS)).fill(now)
        : [];
    }
    timestamps = timestamps.filter(time => time <= now && time > now - 24 * 60 * 60 * 1000);
    if (timestamps.length >= MAX_REPORTS_PER_24_HOURS) {
      return reply(false, "The 24-hour report limit has been reached. Try again later.");
    }

    const nextCount = reporterState.count + 1;
    const body = (reporterEmail ? `Contact email: ${reporterEmail}\n` : "") + `Reporter ID: ${reporterId}\nReport count for this ID: ${nextCount}\n\n${report}`;
    const message = {
      to: recipient,
      subject: "You're Here Again bug report",
      body: body
    };
    if (reporterEmail) message.replyTo = reporterEmail;
    if (attachments.length > 0) message.attachments = attachments;
    MailApp.sendEmail(message);

    timestamps.push(now);
    state.setProperty("REPORT_TIMESTAMPS", JSON.stringify(timestamps));
    reporterState.timestamps.push(now);
    state.setProperty(reporterKey, JSON.stringify({
      lastSentAt: now,
      count: nextCount,
      timestamps: reporterState.timestamps
    }));
    state.deleteProperty("REPORT_COUNT_DAY");
    state.deleteProperty("REPORT_COUNT");
    return reply(true, "");
  } catch (error) {
    console.error(error);
    return reply(false, "The report could not be sent. Try again later.");
  } finally {
    lock.releaseLock();
  }
}

function isValidEmail(email) {
  return email.length <= 254 && /^[^\s@]+@[^\s@]+\.[^\s@]+$/.test(email);
}

function parseAttachments(input) {
  if (input == null) return [];
  if (!Array.isArray(input) || input.length > MAX_ATTACHMENTS) {
    throw new Error(`A report can include at most ${MAX_ATTACHMENTS} attachments.`);
  }

  const contentTypes = {
    ".txt": "text/plain",
    ".log": "text/plain",
    ".png": "image/png",
    ".jpg": "image/jpeg",
    ".jpeg": "image/jpeg"
  };
  const attachments = [];
  let totalBytes = 0;
  let totalEncodedLength = 0;
  const maxEncodedLength = Math.ceil(MAX_ATTACHMENT_BYTES / 3) * 4 + 4;
  const maxFileEncodedLength = Math.ceil(MAX_ATTACHMENT_BYTES_PER_FILE / 3) * 4 + 4;
  for (const inputFile of input) {
    if (!inputFile || typeof inputFile.name !== "string" || typeof inputFile.data !== "string") {
      throw new Error("An attachment was invalid.");
    }
    const name = inputFile.name.split(/[\\/]/).pop()
      .replace(/[\u0000-\u001f\u007f<>:"|?*]/g, "_")
      .trim()
      .slice(0, 120);
    const extension = name.slice(name.lastIndexOf(".")).toLowerCase();
    const contentType = contentTypes[extension];
    if (!name || !contentType) {
      throw new Error("Only .txt, .log, .png, .jpg, and .jpeg attachments are supported.");
    }
    if (!inputFile.data || inputFile.data.length > maxFileEncodedLength) {
      throw new Error("Each attachment can be at most 12.5 MB.");
    }
    totalEncodedLength += inputFile.data.length;
    if (totalEncodedLength > maxEncodedLength) throw new Error("Attachments can total at most 25 MB.");
    const bytes = Utilities.base64Decode(inputFile.data);
    if (!bytes || bytes.length === 0) throw new Error(`${name} is empty.`);
    if (bytes.length > MAX_ATTACHMENT_BYTES_PER_FILE) throw new Error("Each attachment can be at most 12.5 MB.");
    totalBytes += bytes.length;
    if (totalBytes > MAX_ATTACHMENT_BYTES) throw new Error("Attachments can total at most 25 MB.");
    attachments.push(Utilities.newBlob(bytes, contentType, name));
  }
  return attachments;
}

function pruneReporterStates(properties, now) {
  const lastPruned = Number(properties.getProperty("REPORTER_STATE_LAST_PRUNED") || "0");
  if (Number.isFinite(lastPruned) && now - lastPruned < 6 * 60 * 60 * 1000) return;

  const allProperties = properties.getProperties();
  for (const key of Object.keys(allProperties)) {
    if (!key.startsWith(REPORTER_STATE_PREFIX)) continue;
    let userState;
    try {
      userState = JSON.parse(allProperties[key]);
    } catch (error) {
      continue;
    }
    if (userState && typeof userState.lastSentAt === "number" &&
        Number.isFinite(userState.lastSentAt) && userState.lastSentAt < now - REPORTER_STATE_RETENTION_MS) {
      properties.deleteProperty(key);
    }
  }
  properties.setProperty("REPORTER_STATE_LAST_PRUNED", String(now));
}

function reply(ok, error) {
  return ContentService.createTextOutput(JSON.stringify({ ok: ok, error: error }))
    .setMimeType(ContentService.MimeType.JSON);
}
