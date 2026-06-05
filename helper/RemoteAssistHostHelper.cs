using System;
using System.Drawing;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace RemoteAssistHostHelper
{
    public class HelperForm : Form
    {
        private const int Port = 17654;
        private readonly object pairLock = new object();
        private readonly Label statusLabel = new Label();
        private readonly Label pairedLabel = new Label();
        private readonly TextBox logBox = new TextBox();
        private TcpListener listener;
        private bool listenerRunning = false;
        private string pairToken = "";
        private string allowedOrigin = "";
        private bool paired = false;

        [DllImport("user32.dll")]
        private static extern bool SetCursorPos(int x, int y);

        [DllImport("user32.dll")]
        private static extern void mouse_event(uint flags, uint dx, uint dy, uint data, UIntPtr extraInfo);

        [DllImport("user32.dll")]
        private static extern void keybd_event(byte virtualKey, byte scanCode, uint flags, UIntPtr extraInfo);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint inputCount, INPUT[] inputs, int inputSize);

        public HelperForm()
        {
            Text = "Remote Assist Host Helper";
            Width = 520;
            Height = 390;
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;

            var title = new Label
            {
                Text = "Remote Assist Host Helper",
                Font = new Font("Segoe UI", 16, FontStyle.Bold),
                AutoSize = true,
                Left = 20,
                Top = 18
            };

            statusLabel.Text = "Starting local helper...";
            statusLabel.AutoSize = true;
            statusLabel.Left = 22;
            statusLabel.Top = 60;

            pairedLabel.Text = "Not paired";
            pairedLabel.AutoSize = true;
            pairedLabel.Left = 22;
            pairedLabel.Top = 86;

            var stopButton = new Button
            {
                Text = "Emergency Stop",
                Width = 150,
                Height = 36,
                Left = 22,
                Top = 120
            };
            stopButton.Click += (sender, args) => DisablePairing("Emergency stop pressed.");

            var help = new Label
            {
                Text = "Keep this window open while the host shares the screen. The browser will ask this helper for permission before remote clicks are accepted.",
                Left = 22,
                Top = 168,
                Width = 460,
                Height = 48
            };

            logBox.Left = 22;
            logBox.Top = 225;
            logBox.Width = 460;
            logBox.Height = 115;
            logBox.Multiline = true;
            logBox.ReadOnly = true;
            logBox.ScrollBars = ScrollBars.Vertical;

            Controls.Add(title);
            Controls.Add(statusLabel);
            Controls.Add(pairedLabel);
            Controls.Add(stopButton);
            Controls.Add(help);
            Controls.Add(logBox);

            FormClosing += (sender, args) =>
            {
                listenerRunning = false;
                if (listener != null) listener.Stop();
            };
            Shown += async (sender, args) => await StartListener();
        }

        private async Task StartListener()
        {
            try
            {
                listener = new TcpListener(IPAddress.Loopback, Port);
                listener.Start();
                listenerRunning = true;
                statusLabel.Text = "Running on http://127.0.0.1:" + Port;
                AddLog("Helper started.");

                while (listenerRunning)
                {
                    var client = await listener.AcceptTcpClientAsync();
                    Task.Run(() => HandleClient(client));
                }
            }
            catch (Exception ex)
            {
                if (listenerRunning)
                {
                    AddLog("Listener error: " + ex.Message);
                }
                statusLabel.Text = "Stopped";
            }
        }

        private void HandleClient(TcpClient client)
        {
            try
            {
                using (client)
                {
                    var context = ReadRequest(client);
                    if (context == null) return;
                    HandleRequest(context);
                }
            }
            catch (Exception ex)
            {
                AddLog("Request error: " + ex.Message);
            }
        }

        private void HandleRequest(RequestContext context)
        {
            try
            {
                var method = context.Method;
                var path = context.Path;

                if (method == "OPTIONS")
                {
                    SendJson(context, 200, "{\"ok\":true}");
                    return;
                }

                if (method == "GET" && path == "/health")
                {
                    var bounds = Screen.PrimaryScreen.Bounds;
                    SendJson(context, 200, "{\"ok\":true,\"paired\":" + paired.ToString().ToLowerInvariant() + ",\"screen\":{\"left\":" + bounds.Left + ",\"top\":" + bounds.Top + ",\"width\":" + bounds.Width + ",\"height\":" + bounds.Height + "}}");
                    return;
                }

                if (method == "POST" && path == "/pair")
                {
                    HandlePair(context);
                    return;
                }

                if (method == "POST" && path == "/input")
                {
                    HandleInput(context);
                    return;
                }

                SendJson(context, 404, "{\"ok\":false,\"error\":\"Not found\"}");
            }
            catch (Exception ex)
            {
                SendJson(context, 500, "{\"ok\":false,\"error\":\"" + JsonEscape(ex.Message) + "\"}");
            }
        }

        private void HandlePair(RequestContext context)
        {
            var origin = context.Header("Origin");
            if (string.IsNullOrEmpty(origin)) origin = "unknown browser";
            var allowed = false;

            Invoke(new Action(() =>
            {
                var result = MessageBox.Show(
                    this,
                    "Allow remote control requests from:\n\n" + origin + "\n\nOnly approve if you started this support session.",
                    "Allow Remote Assist Control?",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question
                );
                allowed = result == DialogResult.Yes;
            }));

            if (!allowed)
            {
                AddLog("Pairing rejected: " + origin);
                SendJson(context, 403, "{\"ok\":false,\"error\":\"Pairing rejected\"}");
                return;
            }

            lock (pairLock)
            {
                allowedOrigin = origin;
                pairToken = CreateToken();
                paired = true;
            }

            Invoke(new Action(() => pairedLabel.Text = "Paired with " + origin));
            AddLog("Paired with " + origin);
            var bounds = Screen.PrimaryScreen.Bounds;
            SendJson(context, 200, "{\"ok\":true,\"token\":\"" + pairToken + "\",\"screen\":{\"left\":" + bounds.Left + ",\"top\":" + bounds.Top + ",\"width\":" + bounds.Width + ",\"height\":" + bounds.Height + "}}");
        }

        private void HandleInput(RequestContext context)
        {
            var origin = context.Header("Origin");
            var body = context.Body;
            var token = ExtractJsonString(body, "token");
            var type = ExtractJsonString(body, "type");

            lock (pairLock)
            {
                if (!paired || origin != allowedOrigin || token != pairToken)
                {
                    SendJson(context, 403, "{\"ok\":false,\"error\":\"Not paired\"}");
                    return;
                }
            }

            if (type == "move" || type == "click" || type == "mouseDown" || type == "mouseUp")
            {
                HandleMouseInput(context, body, type);
                return;
            }

            if (type == "key")
            {
                HandleKeyboardInput(context, body);
                return;
            }

            SendJson(context, 400, "{\"ok\":false,\"error\":\"Unsupported input type\"}");
        }

        private void HandleMouseInput(RequestContext context, string body, string type)
        {
            var x = Clamp(ExtractJsonDouble(body, "x"));
            var y = Clamp(ExtractJsonDouble(body, "y"));
            var bounds = Screen.PrimaryScreen.Bounds;
            var screenX = bounds.Left + (int)Math.Round(x * (bounds.Width - 1));
            var screenY = bounds.Top + (int)Math.Round(y * (bounds.Height - 1));

            SetCursorPos(screenX, screenY);

            if (type == "click")
            {
                Thread.Sleep(25);
                mouse_event(0x0002, 0, 0, 0, UIntPtr.Zero);
                Thread.Sleep(45);
                mouse_event(0x0004, 0, 0, 0, UIntPtr.Zero);
                AddLog("Click at " + screenX + ", " + screenY);
            }
            else if (type == "mouseDown")
            {
                mouse_event(0x0002, 0, 0, 0, UIntPtr.Zero);
                AddLog("Mouse down at " + screenX + ", " + screenY);
            }
            else if (type == "mouseUp")
            {
                mouse_event(0x0004, 0, 0, 0, UIntPtr.Zero);
                AddLog("Mouse up at " + screenX + ", " + screenY);
            }

            SendJson(context, 200, "{\"ok\":true,\"x\":" + screenX + ",\"y\":" + screenY + "}");
        }

        private void HandleKeyboardInput(RequestContext context, string body)
        {
            var key = ExtractJsonString(body, "key");
            var code = ExtractJsonString(body, "code");
            var ctrl = ExtractJsonBool(body, "ctrl");
            var alt = ExtractJsonBool(body, "alt");
            var shift = ExtractJsonBool(body, "shift");
            var meta = ExtractJsonBool(body, "meta");

            if (IsPrintableKey(key) && !ctrl && !alt && !meta)
            {
                SendUnicodeText(key);
                AddLog("Text: " + key);
                SendJson(context, 200, "{\"ok\":true}");
                return;
            }

            var virtualKey = ResolveVirtualKey(key, code);
            if (virtualKey == 0)
            {
                AddLog("Ignored unsupported key: " + key + " / " + code);
                SendJson(context, 200, "{\"ok\":true,\"ignored\":true}");
                return;
            }

            if (ctrl && virtualKey != 0x11) PressKeyDown(0x11);
            if (alt && virtualKey != 0x12) PressKeyDown(0x12);
            if (shift && virtualKey != 0x10) PressKeyDown(0x10);
            if (meta && virtualKey != 0x5B && virtualKey != 0x5C) PressKeyDown(0x5B);

            PressKeyDown(virtualKey);
            Thread.Sleep(20);
            PressKeyUp(virtualKey);

            if (meta && virtualKey != 0x5B && virtualKey != 0x5C) PressKeyUp(0x5B);
            if (shift && virtualKey != 0x10) PressKeyUp(0x10);
            if (alt && virtualKey != 0x12) PressKeyUp(0x12);
            if (ctrl && virtualKey != 0x11) PressKeyUp(0x11);

            AddLog("Key: " + key);
            SendJson(context, 200, "{\"ok\":true}");
        }

        private void DisablePairing(string reason)
        {
            lock (pairLock)
            {
                paired = false;
                pairToken = "";
                allowedOrigin = "";
            }
            pairedLabel.Text = "Not paired";
            AddLog(reason);
        }

        private static RequestContext ReadRequest(TcpClient client)
        {
            var stream = client.GetStream();
            var reader = new StreamReader(stream, Encoding.UTF8);
            var requestLine = reader.ReadLine();
            if (string.IsNullOrEmpty(requestLine)) return null;

            var parts = requestLine.Split(' ');
            if (parts.Length < 2) return null;

            var context = new RequestContext
            {
                Stream = stream,
                Method = parts[0],
                Path = parts[1].Split('?')[0]
            };

            string line;
            while (!string.IsNullOrEmpty(line = reader.ReadLine()))
            {
                var separator = line.IndexOf(':');
                if (separator <= 0) continue;
                var key = line.Substring(0, separator).Trim();
                var value = line.Substring(separator + 1).Trim();
                context.Headers[key.ToLowerInvariant()] = value;
            }

            var contentLengthHeader = context.Header("Content-Length");
            int contentLength;
            if (int.TryParse(contentLengthHeader, out contentLength) && contentLength > 0)
            {
                var buffer = new char[contentLength];
                var total = 0;
                while (total < contentLength)
                {
                    var read = reader.Read(buffer, total, contentLength - total);
                    if (read <= 0) break;
                    total += read;
                }
                context.Body = new string(buffer, 0, total);
            }

            return context;
        }

        private void SendJson(RequestContext context, int status, string json)
        {
            var origin = context.Header("Origin");
            var bytes = Encoding.UTF8.GetBytes(json);
            var response = new StringBuilder();
            response.Append("HTTP/1.1 ").Append(status).Append(" ").Append(StatusText(status)).Append("\r\n");
            response.Append("Content-Type: application/json; charset=utf-8\r\n");
            response.Append("Content-Length: ").Append(bytes.Length).Append("\r\n");
            response.Append("Access-Control-Allow-Origin: ").Append(string.IsNullOrEmpty(origin) ? "http://localhost:8080" : origin).Append("\r\n");
            response.Append("Access-Control-Allow-Methods: GET, POST, OPTIONS\r\n");
            response.Append("Access-Control-Allow-Headers: Content-Type\r\n");
            response.Append("Access-Control-Allow-Private-Network: true\r\n");
            response.Append("Connection: close\r\n\r\n");
            var headerBytes = Encoding.UTF8.GetBytes(response.ToString());
            context.Stream.Write(headerBytes, 0, headerBytes.Length);
            context.Stream.Write(bytes, 0, bytes.Length);
        }

        private static string StatusText(int status)
        {
            switch (status)
            {
                case 200: return "OK";
                case 400: return "Bad Request";
                case 403: return "Forbidden";
                case 404: return "Not Found";
                case 500: return "Server Error";
                default: return "OK";
            }
        }

        private void AddLog(string message)
        {
            if (InvokeRequired)
            {
                BeginInvoke(new Action(() => AddLog(message)));
                return;
            }
            logBox.AppendText(DateTime.Now.ToString("HH:mm:ss") + "  " + message + Environment.NewLine);
        }

        private static string CreateToken()
        {
            var bytes = new byte[24];
            using (var rng = RandomNumberGenerator.Create())
            {
                rng.GetBytes(bytes);
            }
            return Convert.ToBase64String(bytes).Replace("+", "-").Replace("/", "_").TrimEnd('=');
        }

        private static string ExtractJsonString(string json, string key)
        {
            var pattern = "\"" + key + "\"";
            var index = json.IndexOf(pattern, StringComparison.OrdinalIgnoreCase);
            if (index < 0) return "";
            index = json.IndexOf(':', index);
            if (index < 0) return "";
            index++;
            while (index < json.Length && char.IsWhiteSpace(json[index])) index++;
            if (index >= json.Length || json[index] != '"') return "";
            index++;
            var builder = new StringBuilder();
            while (index < json.Length)
            {
                var current = json[index++];
                if (current == '"') break;
                if (current != '\\')
                {
                    builder.Append(current);
                    continue;
                }
                if (index >= json.Length) break;
                var escaped = json[index++];
                switch (escaped)
                {
                    case '"': builder.Append('"'); break;
                    case '\\': builder.Append('\\'); break;
                    case '/': builder.Append('/'); break;
                    case 'b': builder.Append('\b'); break;
                    case 'f': builder.Append('\f'); break;
                    case 'n': builder.Append('\n'); break;
                    case 'r': builder.Append('\r'); break;
                    case 't': builder.Append('\t'); break;
                    case 'u':
                        if (index + 4 <= json.Length)
                        {
                            var hex = json.Substring(index, 4);
                            int value;
                            if (int.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out value))
                            {
                                builder.Append((char)value);
                                index += 4;
                            }
                        }
                        break;
                    default:
                        builder.Append(escaped);
                        break;
                }
            }
            return builder.ToString();
        }

        private static double ExtractJsonDouble(string json, string key)
        {
            var pattern = "\"" + key + "\"";
            var index = json.IndexOf(pattern, StringComparison.OrdinalIgnoreCase);
            if (index < 0) return 0;
            index = json.IndexOf(':', index);
            if (index < 0) return 0;
            index++;
            var end = index;
            while (end < json.Length && "-0123456789.".IndexOf(json[end]) >= 0) end++;
            double value;
            return double.TryParse(json.Substring(index, end - index), out value) ? value : 0;
        }

        private static bool ExtractJsonBool(string json, string key)
        {
            var pattern = "\"" + key + "\"";
            var index = json.IndexOf(pattern, StringComparison.OrdinalIgnoreCase);
            if (index < 0) return false;
            index = json.IndexOf(':', index);
            if (index < 0) return false;
            index++;
            while (index < json.Length && char.IsWhiteSpace(json[index])) index++;
            return json.Substring(index).StartsWith("true", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsPrintableKey(string key)
        {
            return !string.IsNullOrEmpty(key) && key != "Dead" && key.Length <= 2 && key[0] >= ' ';
        }

        private static void SendUnicodeText(string text)
        {
            foreach (var character in text)
            {
                var inputs = new INPUT[2];
                inputs[0].type = 1;
                inputs[0].U.ki.wVk = 0;
                inputs[0].U.ki.wScan = character;
                inputs[0].U.ki.dwFlags = 0x0004;
                inputs[1].type = 1;
                inputs[1].U.ki.wVk = 0;
                inputs[1].U.ki.wScan = character;
                inputs[1].U.ki.dwFlags = 0x0004 | 0x0002;
                SendInput(2, inputs, Marshal.SizeOf(typeof(INPUT)));
            }
        }

        private static void PressKeyDown(int virtualKey)
        {
            keybd_event((byte)virtualKey, 0, 0, UIntPtr.Zero);
        }

        private static void PressKeyUp(int virtualKey)
        {
            keybd_event((byte)virtualKey, 0, 0x0002, UIntPtr.Zero);
        }

        private static int ResolveVirtualKey(string key, string code)
        {
            if (string.IsNullOrEmpty(key)) return 0;
            switch (code)
            {
                case "ShiftLeft":
                case "ShiftRight": return 0x10;
                case "ControlLeft":
                case "ControlRight": return 0x11;
                case "AltLeft":
                case "AltRight": return 0x12;
                case "MetaLeft": return 0x5B;
                case "MetaRight": return 0x5C;
                case "ContextMenu": return 0x5D;
                case "Numpad0": return 0x60;
                case "Numpad1": return 0x61;
                case "Numpad2": return 0x62;
                case "Numpad3": return 0x63;
                case "Numpad4": return 0x64;
                case "Numpad5": return 0x65;
                case "Numpad6": return 0x66;
                case "Numpad7": return 0x67;
                case "Numpad8": return 0x68;
                case "Numpad9": return 0x69;
                case "NumpadMultiply": return 0x6A;
                case "NumpadAdd": return 0x6B;
                case "NumpadSubtract": return 0x6D;
                case "NumpadDecimal": return 0x6E;
                case "NumpadDivide": return 0x6F;
                case "NumpadEnter": return 0x0D;
            }
            if (key.Length == 1)
            {
                var c = char.ToUpperInvariant(key[0]);
                if (c >= 'A' && c <= 'Z') return c;
                if (c >= '0' && c <= '9') return c;
                switch (c)
                {
                    case ' ': return 0x20;
                    case '.': return 0xBE;
                    case ',': return 0xBC;
                    case ';': return 0xBA;
                    case '/': return 0xBF;
                    case '\\': return 0xDC;
                    case '-': return 0xBD;
                    case '=': return 0xBB;
                    case '\'': return 0xDE;
                    case '[': return 0xDB;
                    case ']': return 0xDD;
                    case '`': return 0xC0;
                }
            }

            switch (key)
            {
                case "Backspace": return 0x08;
                case "Tab": return 0x09;
                case "Enter": return 0x0D;
                case "Shift": return 0x10;
                case "Control": return 0x11;
                case "Alt": return 0x12;
                case "CapsLock": return 0x14;
                case "NumLock": return 0x90;
                case "ScrollLock": return 0x91;
                case "PrintScreen": return 0x2C;
                case "Pause": return 0x13;
                case "ContextMenu": return 0x5D;
                case "Escape": return 0x1B;
                case " ": return 0x20;
                case "PageUp": return 0x21;
                case "PageDown": return 0x22;
                case "End": return 0x23;
                case "Home": return 0x24;
                case "ArrowLeft": return 0x25;
                case "ArrowUp": return 0x26;
                case "ArrowRight": return 0x27;
                case "ArrowDown": return 0x28;
                case "Delete": return 0x2E;
                case "Insert": return 0x2D;
                case "F1": return 0x70;
                case "F2": return 0x71;
                case "F3": return 0x72;
                case "F4": return 0x73;
                case "F5": return 0x74;
                case "F6": return 0x75;
                case "F7": return 0x76;
                case "F8": return 0x77;
                case "F9": return 0x78;
                case "F10": return 0x79;
                case "F11": return 0x7A;
                case "F12": return 0x7B;
                case "F13": return 0x7C;
                case "F14": return 0x7D;
                case "F15": return 0x7E;
                case "F16": return 0x7F;
                case "F17": return 0x80;
                case "F18": return 0x81;
                case "F19": return 0x82;
                case "F20": return 0x83;
                case "F21": return 0x84;
                case "F22": return 0x85;
                case "F23": return 0x86;
                case "F24": return 0x87;
                case "!": return 0x31;
                case "@": return 0x32;
                case "#": return 0x33;
                case "$": return 0x34;
                case "%": return 0x35;
                case "^": return 0x36;
                case "&": return 0x37;
                case "*": return 0x38;
                case "(": return 0x39;
                case ")": return 0x30;
                case ":": return 0xBA;
                case "?": return 0xBF;
                case "_": return 0xBD;
                case "+": return 0xBB;
                case "\"": return 0xDE;
                case "{": return 0xDB;
                case "}": return 0xDD;
                case "|": return 0xDC;
                case "~": return 0xC0;
                default: return 0;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct INPUT
        {
            public uint type;
            public InputUnion U;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct InputUnion
        {
            [FieldOffset(0)]
            public KEYBDINPUT ki;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct KEYBDINPUT
        {
            public ushort wVk;
            public ushort wScan;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        private static double Clamp(double value)
        {
            if (value < 0) return 0;
            if (value > 1) return 1;
            return value;
        }

        private static string JsonEscape(string value)
        {
            return value.Replace("\\", "\\\\").Replace("\"", "\\\"");
        }

        private class RequestContext
        {
            public NetworkStream Stream;
            public string Method = "";
            public string Path = "";
            public string Body = "";
            public readonly System.Collections.Generic.Dictionary<string, string> Headers = new System.Collections.Generic.Dictionary<string, string>();

            public string Header(string key)
            {
                string value;
                return Headers.TryGetValue(key.ToLowerInvariant(), out value) ? value : "";
            }
        }

        [STAThread]
        public static void Main()
        {
            try
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new HelperForm());
            }
            catch (Exception ex)
            {
                File.WriteAllText("RemoteAssistHostHelper.error.log", ex.ToString());
                MessageBox.Show(ex.Message, "Remote Assist Helper Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }
}
