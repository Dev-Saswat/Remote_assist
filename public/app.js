const state = {
  role: null,
  user: null,
  clientId: crypto.randomUUID(),
  code: "",
  lastMessageId: 0,
  polling: false,
  pc: null,
  dataChannel: null,
  localStream: null,
  pendingCandidates: [],
  lastNativeMoveAt: 0,
  nativeController: {
    active: false,
    polling: false,
    frameAt: 0,
    controllerId: ""
  },
  nativeControl: {
    enabled: false,
    token: "",
    endpoint: "http://127.0.0.1:17654"
  }
};

const els = {
  connectionStatus: document.querySelector("#connectionStatus"),
  loginPanel: document.querySelector("#loginPanel"),
  loginForm: document.querySelector("#loginForm"),
  username: document.querySelector("#username"),
  password: document.querySelector("#password"),
  loginHost: document.querySelector("#loginHost"),
  loginController: document.querySelector("#loginController"),
  rolePicker: document.querySelector("#rolePicker"),
  hostMode: document.querySelector("#hostMode"),
  viewerMode: document.querySelector("#viewerMode"),
  hostPanel: document.querySelector("#hostPanel"),
  viewerPanel: document.querySelector("#viewerPanel"),
  chatPanel: document.querySelector("#chatPanel"),
  sessionCode: document.querySelector("#sessionCode"),
  startHost: document.querySelector("#startHost"),
  stopHost: document.querySelector("#stopHost"),
  hostPreview: document.querySelector("#hostPreview"),
  hostEmpty: document.querySelector("#hostEmpty"),
  hostPointer: document.querySelector("#hostPointer"),
  hostClickMarker: document.querySelector("#hostClickMarker"),
  hostEvents: document.querySelector("#hostEvents"),
  controllerIdentity: document.querySelector("#controllerIdentity"),
  enableNative: document.querySelector("#enableNative"),
  disableNative: document.querySelector("#disableNative"),
  nativeStatus: document.querySelector("#nativeStatus"),
  roomName: document.querySelector("#roomName"),
  joinSession: document.querySelector("#joinSession"),
  leaveSession: document.querySelector("#leaveSession"),
  remoteVideo: document.querySelector("#remoteVideo"),
  remoteFrame: document.querySelector("#remoteFrame"),
  viewerEmpty: document.querySelector("#viewerEmpty"),
  viewerStage: document.querySelector("#viewerStage"),
  pointerMode: document.querySelector("#pointerMode"),
  keyboardMode: document.querySelector("#keyboardMode"),
  messages: document.querySelector("#messages"),
  chatForm: document.querySelector("#chatForm"),
  chatInput: document.querySelector("#chatInput")
};

const rtcConfig = {
  iceServers: [{ urls: "stun:stun.l.google.com:19302" }]
};

function setStatus(text) {
  els.connectionStatus.textContent = text;
}

function showRole(role) {
  state.role = role;
  els.loginPanel.classList.add("is-hidden");
  els.rolePicker.classList.add("is-hidden");
  els.chatPanel.classList.remove("is-hidden");
  els.hostPanel.classList.toggle("is-hidden", role !== "host");
  els.viewerPanel.classList.toggle("is-hidden", role !== "viewer");
  setStatus(role === "host" ? "Hosting" : "Joining");
}

async function postJson(url, body) {
  const response = await fetch(url, {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify(body)
  });
  const data = await response.json();
  if (!response.ok) throw new Error(data.error || "Request failed");
  return data;
}

async function tryPostJson(url, body) {
  const response = await fetch(url, {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify(body)
  });
  const data = await response.json();
  if (!response.ok) return { ok: false, error: data.error || "Request failed", data };
  return { ok: true, data };
}

function appendMessage(sender, text, self = false) {
  const item = document.createElement("div");
  item.className = `message${self ? " self" : ""}`;
  item.innerHTML = `<strong>${sender}</strong><span></span>`;
  item.querySelector("span").textContent = text;
  els.messages.appendChild(item);
  els.messages.scrollTop = els.messages.scrollHeight;
}

function logHostEvent(text) {
  const item = document.createElement("div");
  item.className = "event-item";
  item.textContent = text;
  els.hostEvents.prepend(item);
}

function displayedVideoRect(video) {
  const rect = video.getBoundingClientRect();
  if (!video.videoWidth || !video.videoHeight) return rect;

  const videoRatio = video.videoWidth / video.videoHeight;
  const rectRatio = rect.width / rect.height;
  if (rectRatio > videoRatio) {
    const width = rect.height * videoRatio;
    return {
      left: rect.left + (rect.width - width) / 2,
      top: rect.top,
      width,
      height: rect.height
    };
  }

  const height = rect.width / videoRatio;
  return {
    left: rect.left,
    top: rect.top + (rect.height - height) / 2,
    width: rect.width,
    height
  };
}

function placeHostMarker(element, x, y) {
  const stage = els.hostPreview.parentElement.getBoundingClientRect();
  const video = displayedVideoRect(els.hostPreview);
  element.style.left = `${video.left - stage.left + x * video.width}px`;
  element.style.top = `${video.top - stage.top + y * video.height}px`;
  element.classList.remove("is-hidden");
}

function setNativeStatus(text, mode = "") {
  els.nativeStatus.textContent = text;
  els.nativeStatus.classList.toggle("is-on", mode === "on");
  els.nativeStatus.classList.toggle("is-error", mode === "error");
}

async function callNativeHelper(type, payload) {
  if (!state.nativeControl.enabled) return;
  try {
    const response = await fetch(`${state.nativeControl.endpoint}/input`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({
        token: state.nativeControl.token,
        type,
        ...payload
      })
    });
    const result = await response.json();
    if (!response.ok || !result.ok) throw new Error(result.error || "Native helper failed");
    if (type !== "move") {
      const suffix = result.x !== undefined ? ` at ${result.x}, ${result.y}` : "";
      logHostEvent(`Native ${type} executed${suffix}`);
    }
  } catch (error) {
    state.nativeControl.enabled = false;
    state.nativeControl.token = "";
    els.enableNative.disabled = false;
    els.disableNative.disabled = true;
    setNativeStatus(error.message || "Native helper error", "error");
  }
}

async function sendSignal(type, payload) {
  if (!state.code) return;
  await postJson(`/api/sessions/${state.code}/messages`, {
    from: state.clientId,
    type,
    payload
  });
}

function sendData(message) {
  if (state.nativeController.active) {
    sendNativeCommand(message);
    return;
  }
  if (state.dataChannel?.readyState === "open") {
    state.dataChannel.send(JSON.stringify(message));
  }
}

async function sendNativeCommand(message) {
  const command = nativeCommandFromMessage(message);
  if (!command) return;
  try {
    await postJson("/api/native/controller/commands", {
      username: state.user?.username || "",
      password: state.user?.password || "",
      controllerId: state.nativeController.controllerId,
      controllerName: state.user?.username || "controller",
      type: command.type,
      payload: command.payload
    });
  } catch (error) {
    setStatus(error.message || "Command failed");
  }
}

function nativeCommandFromMessage(message) {
  if (message.kind === "pointer") {
    return { type: "move", payload: { x: message.x, y: message.y } };
  }
  if (message.kind === "mouseDown" || message.kind === "mouseUp") {
    return { type: message.kind, payload: { x: message.x, y: message.y } };
  }
  if (message.kind === "key") {
    return {
      type: "key",
      payload: {
        key: message.key,
        code: message.code,
        ctrl: message.ctrl,
        alt: message.alt,
        shift: message.shift,
        meta: message.meta
      }
    };
  }
  return null;
}

function wireDataChannel(channel) {
  state.dataChannel = channel;
  channel.onopen = () => setStatus("Connected");
  channel.onclose = () => setStatus("Disconnected");
  channel.onmessage = event => {
    const message = JSON.parse(event.data);
    if (message.kind === "chat") {
      appendMessage(state.role === "host" ? "Controller" : "Host", message.text);
    }
    if (state.role === "host" && message.kind === "pointer") {
      placeHostMarker(els.hostPointer, message.x, message.y);
      const now = Date.now();
      if (now - state.lastNativeMoveAt > 60) {
        state.lastNativeMoveAt = now;
        callNativeHelper("move", { x: message.x, y: message.y });
      }
    }
    if (state.role === "host" && message.kind === "mouseDown") {
      placeHostMarker(els.hostPointer, message.x, message.y);
      callNativeHelper("mouseDown", { x: message.x, y: message.y });
    }
    if (state.role === "host" && message.kind === "mouseUp") {
      placeHostMarker(els.hostPointer, message.x, message.y);
      placeHostMarker(els.hostClickMarker, message.x, message.y);
      els.hostClickMarker.classList.remove("click-flash");
      void els.hostClickMarker.offsetWidth;
      els.hostClickMarker.classList.add("click-flash");
      logHostEvent(`Mouse release guidance at ${Math.round(message.x * 100)}%, ${Math.round(message.y * 100)}%`);
      callNativeHelper("mouseUp", { x: message.x, y: message.y });
    }
    if (state.role === "host" && message.kind === "key") {
      logHostEvent(`Keyboard guidance: ${message.label}`);
      callNativeHelper("key", {
        key: message.key,
        ctrl: message.ctrl,
        alt: message.alt,
        shift: message.shift,
        meta: message.meta
      });
    }
  };
}

function createPeerConnection() {
  const pc = new RTCPeerConnection(rtcConfig);
  state.pc = pc;

  pc.onicecandidate = event => {
    if (event.candidate) {
      sendSignal("candidate", event.candidate).catch(console.error);
    }
  };

  pc.onconnectionstatechange = () => {
    const current = pc.connectionState;
    if (current === "connected") setStatus("Connected");
    if (["failed", "disconnected", "closed"].includes(current)) setStatus("Disconnected");
  };

  return pc;
}

async function startPolling() {
  if (state.polling) return;
  state.polling = true;

  while (state.polling && state.code) {
    try {
      const response = await fetch(`/api/sessions/${state.code}/messages?since=${state.lastMessageId}&clientId=${state.clientId}`);
      const data = await response.json();
      if (!response.ok) throw new Error(data.error || "Polling failed");
      for (const message of data.messages) {
        state.lastMessageId = Math.max(state.lastMessageId, message.id);
        await handleSignal(message);
      }
    } catch (error) {
      setStatus(error.message);
      await new Promise(resolve => setTimeout(resolve, 1200));
    }
  }
}

async function handleSignal(message) {
  const pc = state.pc;
  if (!pc) return;

  if (message.type === "offer" && state.role === "host") {
    const controllerName = message.payload?.controller?.username || "Signed-in controller";
    els.controllerIdentity.textContent = controllerName;
    logHostEvent(`Controller connected: ${controllerName}`);
    await pc.setRemoteDescription(descriptionPayload(message.payload));
    await flushCandidates();
    const answer = await pc.createAnswer();
    await pc.setLocalDescription(answer);
    await sendSignal("answer", pc.localDescription);
  }

  if (message.type === "answer" && state.role === "viewer") {
    await pc.setRemoteDescription(descriptionPayload(message.payload));
    await flushCandidates();
  }

  if (message.type === "candidate") {
    await addCandidate(message.payload);
  }
}

function descriptionPayload(payload) {
  return payload?.description || payload;
}

async function startHost() {
  try {
    resetConnectionState();
    setStatus("Creating code");
    const session = await postJson("/api/sessions", {
      clientId: state.clientId,
      username: state.user?.username || "",
      password: state.user?.password || ""
    });
    state.code = session.code;
    els.sessionCode.textContent = session.code;

    const pc = createPeerConnection();
    pc.ondatachannel = event => wireDataChannel(event.channel);

    state.localStream = await navigator.mediaDevices.getDisplayMedia({
      video: { frameRate: 24 },
      audio: false
    });
    state.localStream.getTracks().forEach(track => pc.addTrack(track, state.localStream));
    state.localStream.getVideoTracks()[0].addEventListener("ended", stopSession);
    els.hostPreview.srcObject = state.localStream;
    els.hostEmpty.classList.add("is-hidden");
    els.startHost.disabled = true;
    els.stopHost.disabled = false;
    setStatus("Waiting");
    startPolling();
  } catch (error) {
    const message = error.message || "Sharing failed";
    await stopSession();
    setStatus(message);
  }
}

async function joinSession() {
  try {
    resetConnectionState();
    setStatus("Finding host");
    const browserRoom = await tryPostJson("/api/rooms/connect", {
      username: state.user?.username || "",
      password: state.user?.password || ""
    });

    if (!browserRoom.ok) {
      await joinNativeHost();
      return;
    }

    const session = browserRoom.data;
    state.code = session.code;

    const pc = createPeerConnection();
    pc.addTransceiver("video", { direction: "recvonly" });
    wireDataChannel(pc.createDataChannel("assist"));
    pc.ontrack = event => {
      els.remoteVideo.srcObject = event.streams[0];
      els.viewerEmpty.classList.add("is-hidden");
    };

    const offer = await pc.createOffer();
    await pc.setLocalDescription(offer);
    await sendSignal("offer", {
      description: pc.localDescription,
      controller: {
        username: state.user?.username || "controller"
      }
    });
    els.joinSession.disabled = true;
    els.leaveSession.disabled = false;
    setStatus("Waiting");
    startPolling();
  } catch (error) {
    const message = error.message || "Join failed";
    await stopSession();
    setStatus(message);
  }
}

async function joinNativeHost() {
  const nativeRoom = await postJson("/api/native/controller/connect", {
    username: state.user?.username || "",
    password: state.user?.password || "",
    controllerName: state.user?.username || "controller",
    controllerId: state.clientId
  });
  state.nativeController.active = true;
  state.nativeController.polling = true;
  state.nativeController.controllerId = nativeRoom.controllerId || state.clientId;
  els.joinSession.disabled = true;
  els.leaveSession.disabled = false;
  els.remoteVideo.classList.add("is-hidden");
  els.remoteFrame.classList.remove("is-hidden");
  els.viewerEmpty.classList.add("is-hidden");
  setStatus("Connected");
  pollNativeFrames();
}

async function pollNativeFrames() {
  while (state.nativeController.polling) {
    try {
      const frame = await postJson("/api/native/controller/frame", {
        username: state.user?.username || "",
        password: state.user?.password || "",
        controllerId: state.nativeController.controllerId
      });
      if (frame.frame && frame.frameAt !== state.nativeController.frameAt) {
        state.nativeController.frameAt = frame.frameAt;
        els.remoteFrame.src = `data:image/jpeg;base64,${frame.frame}`;
      }
    } catch (error) {
      setStatus(error.message || "Frame error");
    }
    await new Promise(resolve => setTimeout(resolve, 250));
  }
}

async function addCandidate(candidate) {
  if (!state.pc?.remoteDescription) {
    state.pendingCandidates.push(candidate);
    return;
  }
  try {
    await state.pc.addIceCandidate(candidate);
  } catch (error) {
    console.warn("Could not add ICE candidate", error);
  }
}

async function flushCandidates() {
  const queued = state.pendingCandidates.splice(0);
  for (const candidate of queued) {
    await addCandidate(candidate);
  }
}

function resetConnectionState() {
  state.lastMessageId = 0;
  state.pendingCandidates = [];
  state.polling = false;
  state.pc?.close();
  state.pc = null;
  state.dataChannel = null;
}

async function stopSession() {
  state.polling = false;
  state.nativeController.polling = false;
  state.nativeController.active = false;
  state.localStream?.getTracks().forEach(track => track.stop());
  state.pc?.close();
  state.pc = null;
  state.dataChannel = null;
  state.pendingCandidates = [];
  if (state.code && state.role === "host") {
    fetch(`/api/sessions/${state.code}`, { method: "DELETE" }).catch(console.error);
  }
  setStatus("Stopped");
  els.startHost.disabled = false;
  els.stopHost.disabled = true;
  els.joinSession.disabled = false;
  els.leaveSession.disabled = true;
  els.remoteFrame.classList.add("is-hidden");
  els.remoteVideo.classList.remove("is-hidden");
}

function keyLabel(event) {
  const parts = [];
  if (event.ctrlKey) parts.push("Ctrl");
  if (event.altKey) parts.push("Alt");
  if (event.shiftKey) parts.push("Shift");
  if (event.metaKey) parts.push("Meta");
  if (!["Control", "Alt", "Shift", "Meta"].includes(event.key)) parts.push(event.key);
  return parts.join(" + ");
}

els.hostMode.addEventListener("click", () => showRole("host"));
els.viewerMode.addEventListener("click", () => showRole("viewer"));
els.loginHost.addEventListener("click", () => {
  els.loginForm.dataset.role = "host";
});
els.loginController.addEventListener("click", () => {
  els.loginForm.dataset.role = "viewer";
});
els.loginForm.addEventListener("submit", loginUser);
els.startHost.addEventListener("click", startHost);
els.stopHost.addEventListener("click", stopSession);
els.joinSession.addEventListener("click", joinSession);
els.leaveSession.addEventListener("click", stopSession);
els.enableNative.addEventListener("click", enableNativeControl);
els.disableNative.addEventListener("click", disableNativeControl);

els.viewerStage.addEventListener("mousemove", event => {
  if (!els.pointerMode.checked || state.role !== "viewer") return;
  sendData({ kind: "pointer", ...viewerPoint(event) });
});

els.viewerStage.addEventListener("mousedown", event => {
  if (!els.pointerMode.checked || state.role !== "viewer") return;
  event.preventDefault();
  sendData({ kind: "mouseDown", ...viewerPoint(event) });
});

els.viewerStage.addEventListener("mouseup", event => {
  if (!els.pointerMode.checked || state.role !== "viewer") return;
  event.preventDefault();
  sendData({ kind: "mouseUp", ...viewerPoint(event) });
});

function viewerPoint(event) {
  const rect = displayedVideoRect(els.remoteVideo);
  return {
    x: Math.min(1, Math.max(0, (event.clientX - rect.left) / rect.width)),
    y: Math.min(1, Math.max(0, (event.clientY - rect.top) / rect.height))
  };
}

async function enableNativeControl() {
  try {
    setNativeStatus("Waiting for helper approval...");
    const response = await fetch(`${state.nativeControl.endpoint}/pair`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({
        username: state.user?.username || "host",
        sessionCode: state.code || ""
      })
    });
    const result = await response.json();
    if (!response.ok || !result.ok) throw new Error(result.error || "Native helper not reachable");
    state.nativeControl.token = result.token;
    state.nativeControl.enabled = true;
    els.enableNative.disabled = true;
    els.disableNative.disabled = false;
    setNativeStatus(`Native control on: ${result.screen.width} x ${result.screen.height}`, "on");
  } catch (error) {
    state.nativeControl.enabled = false;
    setNativeStatus(error.message || "Native helper not reachable", "error");
  }
}

function disableNativeControl() {
  state.nativeControl.enabled = false;
  state.nativeControl.token = "";
  els.enableNative.disabled = false;
  els.disableNative.disabled = true;
  setNativeStatus("Native control off");
}

function loginUser(event) {
  event.preventDefault();
  const username = els.username.value.trim();
  const password = els.password.value.trim();
  const role = els.loginForm.dataset.role || "host";

  if (!username || !password) {
    setStatus("Enter login");
    return;
  }

  state.user = {
    username,
    password,
    role,
    signedInAt: Date.now()
  };
  if (els.roomName) {
    els.roomName.textContent = username;
  }
  setStatus(`Signed in: ${username}`);
  showRole(role);
}

window.addEventListener("keydown", event => {
  if (state.role !== "viewer" || !els.keyboardMode.checked) return;
  const label = keyLabel(event);
  if (!label) return;
  event.preventDefault();
  sendData({
    kind: "key",
    label,
    key: event.key,
    code: event.code,
    ctrl: event.ctrlKey,
    alt: event.altKey,
    shift: event.shiftKey,
    meta: event.metaKey
  });
});

els.chatForm.addEventListener("submit", event => {
  event.preventDefault();
  const text = els.chatInput.value.trim();
  if (!text) return;
  appendMessage("You", text, true);
  sendData({ kind: "chat", text });
  els.chatInput.value = "";
});
