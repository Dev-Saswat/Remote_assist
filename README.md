# Remote Assist MVP

A consent-based portable remote assistance app inspired by tools like UltraViewer. The host runs a portable Windows executable, logs in, clicks Start, and waits for a controller using the same credentials. The controller opens the web app, logs in with the same credentials, views the host screen, and controls the host PC.

## What it includes

- Host and controller roles
- Simple demo login flow
- Private credential-based rooms
- 6-digit temporary session codes as a fallback/debug detail
- Portable host executable with login, screen capture, and input execution
- Browser screen sharing fallback with `getDisplayMedia`
- Peer-to-peer WebRTC video
- Long-polling signaling server in plain Node.js
- WebRTC data channel for chat and remote input events
- Portable Windows helper for real host-PC mouse and keyboard input
- Host emergency stop

## Run it

```bash
npm start
```

Open:

```text
http://localhost:8080
```

For a quick demo, open two browser windows:

1. Run `dist\RemoteAssistHost.exe`.
2. In the host app, enter server URL `http://localhost:8080`, username, and password.
3. Click **Start Host**.
4. Open `http://localhost:8080` in the controller browser.
5. Sign in with the same username/password using **Controller login**.
6. Click **Connect to host**.

## Build the portable Windows helper

Build once:

```powershell
npm run build:helper
```

This creates:

```text
dist\RemoteAssistHost.exe
dist\RemoteAssistHostHelper.exe
```

## Enable real host-PC control on Windows

The browser can show pointer guidance by itself, but real Windows mouse and keyboard input require the local native helper.

On the host PC, run:

```text
dist\RemoteAssistHost.exe
```

When deployed, the host can also use the **Download host app** button, then run the downloaded `RemoteAssistHost.exe`.

In the host app:

1. Enter server URL, username, and password.
2. Click **Start Host**.
3. The controller signs in with the same username/password and clicks **Connect to host**.
4. When the controller moves/clicks/drags/types, the host app performs the input on Windows.

The host app shows a visible window and includes an **Emergency Stop** button.

## Target product architecture

For the final polished version:

- Host runs `RemoteAssistHost.exe` and starts the room.
- Controller uses a controller app or web controller and must log in with matching room credentials.
- Server records which controller account joined each session.
- Host screen is captured by the portable host app and relayed through the server.
- Controller input is sent through the server to the host app.
- Host app executes input only while running and visible.
- Emergency stop immediately disables remote input.

## Important browser limitation

Browsers do not allow a web page to secretly move the mouse, press keys, or control the operating system. That is intentional and important for user safety.

Without the helper, this MVP sends remote input as visible guidance events. For a production-style project, extend the native helper so it:

- requires explicit install and user consent,
- only accepts commands for an active session,
- shows a visible connected state,
- supports emergency stop,
- logs session activity,
- validates the controller through a secure pairing flow.

## Suggested final year project modules

- Authentication and user accounts
- Credential room matching
- Session code generation and expiry
- WebRTC signaling
- Screen streaming
- Chat and event channel
- Consent and security controls
- Session history and audit logs
- Optional native input helper for controlled lab machines

## Project structure

```text
server.js          Node.js static file and signaling server
helper/            Portable Windows host/helper source
dist/              Built portable executables
public/index.html Main application UI
public/styles.css Responsive styling
public/app.js     WebRTC and UI logic
```
