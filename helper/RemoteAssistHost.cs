using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace RemoteAssistHost
{
    public class HostForm : Form
    {
        private readonly TextBox serverUrlBox = new TextBox();
        private readonly TextBox usernameBox = new TextBox();
        private readonly TextBox passwordBox = new TextBox();
        private readonly Label statusLabel = new Label();
        private readonly Label controllerLabel = new Label();
        private readonly TextBox logBox = new TextBox();
        private readonly Button startButton = new Button();
        private readonly Button stopButton = new Button();
        private readonly Button emergencyButton = new Button();
        private readonly string hostId = CreateToken();
        private CancellationTokenSource runToken;
        private int lastCommandId = 0;

        [DllImport("user32.dll")]
        private static extern bool SetCursorPos(int x, int y);

        [DllImport("user32.dll")]
        private static extern void mouse_event(uint flags, uint dx, uint dy, uint data, UIntPtr extraInfo);

        [DllImport("user32.dll")]
        private static extern void keybd_event(byte virtualKey, byte scanCode, uint flags, UIntPtr extraInfo);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint inputCount, INPUT[] inputs, int inputSize);

        public HostForm()
        {
            Text = "Remote Assist Portable Host";
            Width = 560;
            Height = 470;
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;

            var title = new Label
            {
                Text = "Remote Assist Portable Host",
                Font = new Font("Segoe UI", 16, FontStyle.Bold),
                AutoSize = true,
                Left = 20,
                Top = 16
            };

            AddLabel("Server URL", 22, 62);
            serverUrlBox.Left = 140;
            serverUrlBox.Top = 58;
            serverUrlBox.Width = 370;
            serverUrlBox.Text = "http://localhost:8080";

            AddLabel("Username", 22, 98);
            usernameBox.Left = 140;
            usernameBox.Top = 94;
            usernameBox.Width = 370;

            AddLabel("Password", 22, 134);
            passwordBox.Left = 140;
            passwordBox.Top = 130;
            passwordBox.Width = 370;
            passwordBox.PasswordChar = '*';

            startButton.Text = "Start Host";
            startButton.Left = 140;
            startButton.Top = 170;
            startButton.Width = 120;
            startButton.Height = 34;
            startButton.Click += async (sender, args) => await StartHost();

            stopButton.Text = "Stop";
            stopButton.Left = 270;
            stopButton.Top = 170;
            stopButton.Width = 90;
            stopButton.Height = 34;
            stopButton.Enabled = false;
            stopButton.Click += async (sender, args) => await StopHost();

            emergencyButton.Text = "Emergency Stop";
            emergencyButton.Left = 370;
            emergencyButton.Top = 170;
            emergencyButton.Width = 140;
            emergencyButton.Height = 34;
            emergencyButton.BackColor = Color.FromArgb(255, 235, 232);
            emergencyButton.Click += async (sender, args) => await StopHost();

            statusLabel.Text = "Idle";
            statusLabel.AutoSize = true;
            statusLabel.Left = 22;
            statusLabel.Top = 224;

            controllerLabel.Text = "Controller: waiting";
            controllerLabel.AutoSize = true;
            controllerLabel.Left = 22;
            controllerLabel.Top = 250;

            logBox.Left = 22;
            logBox.Top = 285;
            logBox.Width = 488;
            logBox.Height = 125;
            logBox.Multiline = true;
            logBox.ReadOnly = true;
            logBox.ScrollBars = ScrollBars.Vertical;

            Controls.Add(title);
            Controls.Add(serverUrlBox);
            Controls.Add(usernameBox);
            Controls.Add(passwordBox);
            Controls.Add(startButton);
            Controls.Add(stopButton);
            Controls.Add(emergencyButton);
            Controls.Add(statusLabel);
            Controls.Add(controllerLabel);
            Controls.Add(logBox);

            FormClosing += async (sender, args) => await StopHost();
        }

        private void AddLabel(string text, int left, int top)
        {
            Controls.Add(new Label
            {
                Text = text,
                Left = left,
                Top = top + 4,
                Width = 110
            });
        }

        private async Task StartHost()
        {
            if (runToken != null) return;
            if (string.IsNullOrWhiteSpace(usernameBox.Text) || string.IsNullOrWhiteSpace(passwordBox.Text))
            {
                SetStatus("Enter username and password.");
                return;
            }

            startButton.Enabled = false;
            stopButton.Enabled = true;
            runToken = new CancellationTokenSource();
            lastCommandId = 0;

            try
            {
                await PostJson("/api/native/host/start", "{}");
                SetStatus("Running. Waiting for controller.");
                AddLog("Host room started.");
                Task.Run(() => FrameLoop(runToken.Token));
                Task.Run(() => CommandLoop(runToken.Token));
            }
            catch (Exception ex)
            {
                AddLog("Start failed: " + ex.Message);
                CancelHostLocally();
            }
        }

        private async Task StopHost()
        {
            var token = runToken;
            CancelHostLocally();
            try
            {
                await PostJson("/api/native/host/stop", "{}");
            }
            catch
            {
            }
        }

        private void CancelHostLocally()
        {
            var token = runToken;
            runToken = null;
            if (token != null)
            {
                token.Cancel();
                token.Dispose();
            }
            startButton.Enabled = true;
            stopButton.Enabled = false;
            SetStatus("Stopped");
            controllerLabel.Text = "Controller: waiting";
        }

        private async Task FrameLoop(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    var frame = CapturePrimaryScreenJpeg();
                    var response = await PostJson("/api/native/host/frame", "\"frame\":\"" + frame + "\"");
                    var controller = ExtractJsonString(response, "controllerName");
                    if (!string.IsNullOrEmpty(controller))
                    {
                        BeginInvoke(new Action(() => controllerLabel.Text = "Controller: " + controller));
                    }
                }
                catch (Exception ex)
                {
                    AddLog("Frame error: " + ex.Message);
                }
                await Task.Delay(250, token).ContinueWith(task => { });
            }
        }

        private async Task CommandLoop(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    var response = await PostJson("/api/native/host/commands", "\"since\":" + lastCommandId);
                    ExecuteCommands(response);
                }
                catch (Exception ex)
                {
                    AddLog("Command error: " + ex.Message);
                }
                await Task.Delay(80, token).ContinueWith(task => { });
            }
        }

        private void ExecuteCommands(string json)
        {
            var searchFrom = 0;
            while (true)
            {
                var idIndex = json.IndexOf("\"id\":", searchFrom, StringComparison.OrdinalIgnoreCase);
                if (idIndex < 0) break;
                var idStart = idIndex + 5;
                var idEnd = idStart;
                while (idEnd < json.Length && char.IsDigit(json[idEnd])) idEnd++;
                int id;
                if (!int.TryParse(json.Substring(idStart, idEnd - idStart), out id)) break;

                var objectEnd = json.IndexOf("\"payload\":", idEnd, StringComparison.OrdinalIgnoreCase);
                if (objectEnd < 0) break;
                var nextId = json.IndexOf("\"id\":", objectEnd + 10, StringComparison.OrdinalIgnoreCase);
                var commandJson = nextId > 0 ? json.Substring(idIndex, nextId - idIndex) : json.Substring(idIndex);

                var type = ExtractJsonString(commandJson, "type");
                if (type == "move" || type == "mouseDown" || type == "mouseUp" || type == "click")
                {
                    ExecuteMouse(commandJson, type);
                }
                else if (type == "key")
                {
                    ExecuteKey(commandJson);
                }

                lastCommandId = Math.Max(lastCommandId, id);
                searchFrom = nextId > 0 ? nextId : json.Length;
            }
        }

        private void ExecuteMouse(string body, string type)
        {
            var x = Clamp(ExtractJsonDouble(body, "x"));
            var y = Clamp(ExtractJsonDouble(body, "y"));
            var bounds = Screen.PrimaryScreen.Bounds;
            var screenX = bounds.Left + (int)Math.Round(x * (bounds.Width - 1));
            var screenY = bounds.Top + (int)Math.Round(y * (bounds.Height - 1));
            SetCursorPos(screenX, screenY);

            if (type == "mouseDown")
            {
                mouse_event(0x0002, 0, 0, 0, UIntPtr.Zero);
            }
            else if (type == "mouseUp")
            {
                mouse_event(0x0004, 0, 0, 0, UIntPtr.Zero);
            }
            else if (type == "click")
            {
                mouse_event(0x0002, 0, 0, 0, UIntPtr.Zero);
                Thread.Sleep(45);
                mouse_event(0x0004, 0, 0, 0, UIntPtr.Zero);
            }
        }

        private void ExecuteKey(string body)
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
                return;
            }

            var virtualKey = ResolveVirtualKey(key, code);
            if (virtualKey == 0) return;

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
        }

        private string CapturePrimaryScreenJpeg()
        {
            var bounds = Screen.PrimaryScreen.Bounds;
            using (var bitmap = new Bitmap(bounds.Width, bounds.Height))
            using (var graphics = Graphics.FromImage(bitmap))
            using (var output = new MemoryStream())
            {
                graphics.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, bounds.Size);
                var codec = GetJpegCodec();
                var parameters = new EncoderParameters(1);
                parameters.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 45L);
                bitmap.Save(output, codec, parameters);
                return Convert.ToBase64String(output.ToArray());
            }
        }

        private static ImageCodecInfo GetJpegCodec()
        {
            foreach (var codec in ImageCodecInfo.GetImageEncoders())
            {
                if (codec.MimeType == "image/jpeg") return codec;
            }
            return null;
        }

        private async Task<string> PostJson(string path, string extraFields)
        {
            var baseUrl = serverUrlBox.Text.Trim().TrimEnd('/');
            var url = baseUrl + path;
            var json = "{\"username\":\"" + JsonEscape(usernameBox.Text.Trim()) + "\",\"password\":\"" + JsonEscape(passwordBox.Text) + "\",\"hostId\":\"" + hostId + "\"";
            if (!string.IsNullOrEmpty(extraFields) && extraFields != "{}")
            {
                json += "," + extraFields;
            }
            json += "}";

            var request = (HttpWebRequest)WebRequest.Create(url);
            request.Method = "POST";
            request.ContentType = "application/json";
            request.Timeout = 15000;
            var bytes = Encoding.UTF8.GetBytes(json);
            using (var stream = await request.GetRequestStreamAsync())
            {
                await stream.WriteAsync(bytes, 0, bytes.Length);
            }
            using (var response = (HttpWebResponse)await request.GetResponseAsync())
            using (var reader = new StreamReader(response.GetResponseStream()))
            {
                return await reader.ReadToEndAsync();
            }
        }

        private void SetStatus(string text)
        {
            if (InvokeRequired)
            {
                BeginInvoke(new Action(() => SetStatus(text)));
                return;
            }
            statusLabel.Text = text;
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

        private static string JsonEscape(string value)
        {
            return value.Replace("\\", "\\\\").Replace("\"", "\\\"");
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
                    default: builder.Append(escaped); break;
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

        private static double Clamp(double value)
        {
            if (value < 0) return 0;
            if (value > 1) return 1;
            return value;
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
                case "Escape": return 0x1B;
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

        [STAThread]
        public static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new HostForm());
        }
    }
}
