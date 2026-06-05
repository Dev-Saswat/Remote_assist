const http = require("http");
const fs = require("fs");
const path = require("path");
const crypto = require("crypto");

const PORT = Number(process.env.PORT || 8080);
const PUBLIC_DIR = path.join(__dirname, "public");
const SESSION_TTL_MS = 5 * 60 * 60 * 1000;
const POLL_TIMEOUT_MS = 25000;
const MIME_TYPES = {
  ".html": "text/html; charset=utf-8",
  ".css": "text/css; charset=utf-8",
  ".js": "text/javascript; charset=utf-8",
  ".json": "application/json; charset=utf-8",
  ".exe": "application/vnd.microsoft.portable-executable",
  ".svg": "image/svg+xml"
};

const sessions = new Map();
const rooms = new Map();
const nativeRooms = new Map();

function json(res, status, payload) {
  const body = JSON.stringify(payload);
  res.writeHead(status, {
    "Content-Type": "application/json; charset=utf-8",
    "Content-Length": Buffer.byteLength(body)
  });
  res.end(body);
}

function notFound(res) {
  json(res, 404, { error: "Not found" });
}

function readBody(req) {
  return new Promise((resolve, reject) => {
    let body = "";
    req.on("data", chunk => {
      body += chunk;
      if (body.length > 1_000_000) {
        req.destroy();
        reject(new Error("Body too large"));
      }
    });
    req.on("end", () => {
      if (!body) {
        resolve({});
        return;
      }
      try {
        resolve(JSON.parse(body));
      } catch (error) {
        reject(error);
      }
    });
    req.on("error", reject);
  });
}

function createCode() {
  for (let attempt = 0; attempt < 100; attempt += 1) {
    const code = String(crypto.randomInt(100000, 999999));
    if (!sessions.has(code)) return code;
  }
  throw new Error("Could not allocate a session code");
}

function credentialKey(username, password) {
  const normalizedUsername = String(username || "").trim().toLowerCase();
  const rawPassword = String(password || "");
  if (!normalizedUsername || !rawPassword) return "";
  return crypto
    .createHash("sha256")
    .update(`${normalizedUsername}\n${rawPassword}`)
    .digest("hex");
}

function touch(session) {
  session.updatedAt = Date.now();
}

function cleanupSessions() {
  const now = Date.now();
  for (const [code, session] of sessions.entries()) {
    if (now - session.updatedAt > SESSION_TTL_MS) {
      for (const waiter of session.waiters) {
        clearTimeout(waiter.timeout);
        waiter.resolve([]);
      }
      if (session.roomKey && rooms.get(session.roomKey) === code) {
        rooms.delete(session.roomKey);
      }
      sessions.delete(code);
    }
  }

  for (const [roomKey, room] of nativeRooms.entries()) {
    if (now - room.updatedAt > SESSION_TTL_MS) {
      nativeRooms.delete(roomKey);
    }
  }
}

function compactMessages(session) {
  if (session.messages.length > 300) {
    session.messages.splice(0, session.messages.length - 300);
  }
}

function getSession(code) {
  return sessions.get(String(code || "").trim());
}

function publishMessage(session, message) {
  session.lastId += 1;
  session.messages.push({
    id: session.lastId,
    at: Date.now(),
    ...message
  });
  compactMessages(session);
  touch(session);

  const waiters = session.waiters.splice(0);
  for (const waiter of waiters) {
    clearTimeout(waiter.timeout);
    waiter.resolve(messagesAfter(session, waiter.since, waiter.clientId));
  }
}

function messagesAfter(session, since, clientId) {
  return session.messages.filter(message => {
    return message.id > since && message.from !== clientId;
  });
}

function waitForMessages(session, since, clientId) {
  const immediate = messagesAfter(session, since, clientId);
  if (immediate.length > 0) return Promise.resolve(immediate);

  return new Promise(resolve => {
    const waiter = { since, clientId, resolve, timeout: null };
    waiter.timeout = setTimeout(() => {
      const index = session.waiters.indexOf(waiter);
      if (index >= 0) session.waiters.splice(index, 1);
      resolve([]);
    }, POLL_TIMEOUT_MS);
    session.waiters.push(waiter);
  });
}

function nativeRoomForCredentials(username, password) {
  const roomKey = credentialKey(username, password);
  if (!roomKey) return { roomKey: "", room: null };
  return { roomKey, room: nativeRooms.get(roomKey) || null };
}

function createNativeRoom(roomKey, body) {
  const now = Date.now();
  const existing = nativeRooms.get(roomKey);
  const room = existing || {
    roomKey,
    commands: [],
    lastCommandId: 0,
    frame: "",
    frameAt: 0,
    controllerName: "",
    createdAt: now
  };
  room.hostId = String(body.hostId || room.hostId || crypto.randomUUID());
  room.username = String(body.username || room.username || "");
  room.updatedAt = now;
  nativeRooms.set(roomKey, room);
  return room;
}

function compactNativeCommands(room) {
  if (room.commands.length > 500) {
    room.commands.splice(0, room.commands.length - 500);
  }
}

function serveStatic(req, res) {
  const url = new URL(req.url, `http://${req.headers.host}`);
  if (url.pathname === "/downloads/RemoteAssistHost.exe") {
    const hostPath = path.join(__dirname, "dist", "RemoteAssistHost.exe");
    fs.readFile(hostPath, (error, contents) => {
      if (error) {
        notFound(res);
        return;
      }
      res.writeHead(200, {
        "Content-Type": MIME_TYPES[".exe"],
        "Content-Disposition": "attachment; filename=\"RemoteAssistHost.exe\""
      });
      res.end(contents);
    });
    return;
  }

  if (url.pathname === "/downloads/RemoteAssistHostHelper.exe") {
    const helperPath = path.join(__dirname, "dist", "RemoteAssistHostHelper.exe");
    fs.readFile(helperPath, (error, contents) => {
      if (error) {
        notFound(res);
        return;
      }
      res.writeHead(200, {
        "Content-Type": MIME_TYPES[".exe"],
        "Content-Disposition": "attachment; filename=\"RemoteAssistHostHelper.exe\""
      });
      res.end(contents);
    });
    return;
  }

  const requestedPath = url.pathname === "/" ? "/index.html" : url.pathname;
  const safePath = path.normalize(decodeURIComponent(requestedPath)).replace(/^(\.\.[/\\])+/, "");
  const filePath = path.join(PUBLIC_DIR, safePath);

  if (!filePath.startsWith(PUBLIC_DIR)) {
    notFound(res);
    return;
  }

  fs.readFile(filePath, (error, contents) => {
    if (error) {
      notFound(res);
      return;
    }
    const ext = path.extname(filePath).toLowerCase();
    res.writeHead(200, { "Content-Type": MIME_TYPES[ext] || "application/octet-stream" });
    res.end(contents);
  });
}

async function handleApi(req, res) {
  const url = new URL(req.url, `http://${req.headers.host}`);
  const parts = url.pathname.split("/").filter(Boolean);

  try {
    if (req.method === "POST" && url.pathname === "/api/native/host/start") {
      const body = await readBody(req);
      const roomKey = credentialKey(body.username, body.password);
      if (!roomKey) {
        json(res, 400, { error: "Username and password are required" });
        return;
      }
      const room = createNativeRoom(roomKey, body);
      json(res, 201, {
        ok: true,
        hostId: room.hostId,
        controllerName: room.controllerName,
        ttlMinutes: Math.round(SESSION_TTL_MS / 60000)
      });
      return;
    }

    if (req.method === "POST" && url.pathname === "/api/native/host/stop") {
      const body = await readBody(req);
      const { roomKey, room } = nativeRoomForCredentials(body.username, body.password);
      if (room && room.hostId === String(body.hostId || "")) {
        nativeRooms.delete(roomKey);
      }
      json(res, 200, { ok: true });
      return;
    }

    if (req.method === "POST" && url.pathname === "/api/native/host/frame") {
      const body = await readBody(req);
      const { room } = nativeRoomForCredentials(body.username, body.password);
      if (!room || room.hostId !== String(body.hostId || "")) {
        json(res, 404, { error: "Native host room not found" });
        return;
      }
      room.frame = String(body.frame || "");
      room.frameAt = Date.now();
      room.updatedAt = Date.now();
      json(res, 200, { ok: true, controllerName: room.controllerName });
      return;
    }

    if (req.method === "POST" && url.pathname === "/api/native/host/commands") {
      const body = await readBody(req);
      const { room } = nativeRoomForCredentials(body.username, body.password);
      if (!room || room.hostId !== String(body.hostId || "")) {
        json(res, 404, { error: "Native host room not found" });
        return;
      }
      const since = Number(body.since || 0);
      room.updatedAt = Date.now();
      json(res, 200, {
        commands: room.commands.filter(command => command.id > since),
        controllerName: room.controllerName
      });
      return;
    }

    if (req.method === "POST" && url.pathname === "/api/native/controller/connect") {
      const body = await readBody(req);
      const { room } = nativeRoomForCredentials(body.username, body.password);
      if (!room) {
        json(res, 404, { error: "No portable host is running for this login" });
        return;
      }
      room.controllerName = String(body.controllerName || body.username || "controller");
      room.controllerId = String(body.controllerId || room.controllerId || crypto.randomUUID());
      room.updatedAt = Date.now();
      json(res, 200, {
        ok: true,
        mode: "native",
        controllerId: room.controllerId,
        controllerName: room.controllerName,
        hasFrame: Boolean(room.frame),
        frameAt: room.frameAt
      });
      return;
    }

    if (req.method === "POST" && url.pathname === "/api/native/controller/frame") {
      const body = await readBody(req);
      const { room } = nativeRoomForCredentials(body.username, body.password);
      if (!room) {
        json(res, 404, { error: "No portable host is running for this login" });
        return;
      }
      room.updatedAt = Date.now();
      json(res, 200, {
        ok: true,
        frame: room.frame,
        frameAt: room.frameAt,
        controllerName: room.controllerName
      });
      return;
    }

    if (req.method === "POST" && url.pathname === "/api/native/controller/commands") {
      const body = await readBody(req);
      const { room } = nativeRoomForCredentials(body.username, body.password);
      if (!room) {
        json(res, 404, { error: "No portable host is running for this login" });
        return;
      }
      room.lastCommandId += 1;
      room.commands.push({
        id: room.lastCommandId,
        at: Date.now(),
        controllerName: String(body.controllerName || body.username || "controller"),
        type: String(body.type || ""),
        payload: body.payload || {}
      });
      compactNativeCommands(room);
      room.updatedAt = Date.now();
      json(res, 201, { ok: true, id: room.lastCommandId });
      return;
    }

    if (req.method === "POST" && url.pathname === "/api/sessions") {
      const body = await readBody(req);
      const code = createCode();
      const hostId = String(body.clientId || "");
      const roomKey = credentialKey(body.username, body.password);
      sessions.set(code, {
        code,
        hostId,
        roomKey,
        createdAt: Date.now(),
        updatedAt: Date.now(),
        lastId: 0,
        messages: [],
        waiters: []
      });
      if (roomKey) {
        rooms.set(roomKey, code);
      }
      json(res, 201, { code, ttlMinutes: Math.round(SESSION_TTL_MS / 60000) });
      return;
    }

    if (req.method === "POST" && url.pathname === "/api/rooms/connect") {
      const body = await readBody(req);
      const roomKey = credentialKey(body.username, body.password);
      const code = rooms.get(roomKey);
      const session = getSession(code);
      if (!roomKey || !session) {
        json(res, 404, { error: "No active host found for this login" });
        return;
      }
      touch(session);
      json(res, 200, { code, ttlMinutes: Math.round(SESSION_TTL_MS / 60000) });
      return;
    }

    if (parts[0] === "api" && parts[1] === "sessions" && parts[2]) {
      const session = getSession(parts[2]);
      if (!session) {
        json(res, 404, { error: "Session expired or not found" });
        return;
      }

      if (req.method === "GET" && parts[3] === "messages") {
        const since = Number(url.searchParams.get("since") || 0);
        const clientId = String(url.searchParams.get("clientId") || "");
        touch(session);
        const messages = await waitForMessages(session, since, clientId);
        json(res, 200, { messages });
        return;
      }

      if (req.method === "POST" && parts[3] === "messages") {
        const body = await readBody(req);
        if (!body.from || !body.type) {
          json(res, 400, { error: "Messages require from and type" });
          return;
        }
        publishMessage(session, {
          from: String(body.from),
          type: String(body.type),
          payload: body.payload || {}
        });
        json(res, 201, { ok: true, id: session.lastId });
        return;
      }

      if (req.method === "DELETE") {
        for (const waiter of session.waiters) {
          clearTimeout(waiter.timeout);
          waiter.resolve([]);
        }
        if (session.roomKey && rooms.get(session.roomKey) === session.code) {
          rooms.delete(session.roomKey);
        }
        sessions.delete(session.code);
        json(res, 200, { ok: true });
        return;
      }
    }

    notFound(res);
  } catch (error) {
    json(res, 500, { error: error.message || "Server error" });
  }
}

const server = http.createServer((req, res) => {
  if (req.url.startsWith("/api/")) {
    handleApi(req, res);
    return;
  }
  serveStatic(req, res);
});

setInterval(cleanupSessions, 60_000).unref();

server.listen(PORT, () => {
  console.log(`Remote Assist MVP running at http://localhost:${PORT}`);
});
