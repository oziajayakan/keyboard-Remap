using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace KeyboardRemapApp
{
    static class Program
    {
        private const int WH_KEYBOARD_LL = 13;
        private const int WH_MOUSE_LL = 14;
        private const int WM_KEYDOWN = 0x0100;
        private const int WM_KEYUP = 0x0101;
        private const int WM_SYSKEYDOWN = 0x0104;
        private const int WM_SYSKEYUP = 0x0105;
        private const int WM_LBUTTONDOWN = 0x0201;
        private const int WM_RBUTTONDOWN = 0x0204;
        private const int WM_MBUTTONDOWN = 0x0207;

        private const uint SND_ASYNC = 0x0001;
        private const uint SND_NODEFAULT = 0x0002;
        private const uint SND_MEMORY = 0x0004;

        private const uint LLKHF_INJECTED = 0x10;
        private const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
        private const uint KEYEVENTF_KEYUP = 0x0002;

        private const int VK_CAPITAL = 0x14;
        private const int VK_CONTROL = 0x11;
        private const int VK_LCONTROL = 0xA2;
        private const int VK_MENU = 0x12;
        private const int VK_LMENU = 0xA4;
        private const int VK_RMENU = 0xA5;
        private const int VK_LWIN = 0x5B;
        private const int VK_RWIN = 0x5C;
        private const int VK_C = 0x43;
        private const int VK_V = 0x56;
        private const int VK_Z = 0x5A;
        private const int VK_X = 0x58;

        private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);
        private static LowLevelKeyboardProc _proc = HookCallback;
        private static LowLevelKeyboardProc _mouseProc = MouseHookCallback;
        private static IntPtr _hookID = IntPtr.Zero;
        private static IntPtr _mouseHookID = IntPtr.Zero;

        // Settings
        private static bool _soundEnabled = true;
        private static int _volume = 80; // 0 - 100
        private static bool _remapCapsToCtrl = true;
        private static bool _remapAltC = true;
        private static bool _remapAltV = true;
        private static bool _remapCtrlAltCV = true;
        private static bool _remapWinAltV = true;

        private static readonly string ConfigDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "KeyboardRemap");
        private static readonly string ConfigPath = Path.Combine(ConfigDir, "config.ini");

        // Audio buffers
        private static byte[][] _rawKeyWavs = new byte[4][];
        private static byte[] _rawMouseLeftWav;
        private static byte[] _rawMouseRightWav;

        private static byte[][] _scaledKeyWavs = new byte[4][];
        private static byte[] _scaledMouseLeftWav;
        private static byte[] _scaledMouseRightWav;

        private static GCHandle[] _keyHandles = new GCHandle[4];
        private static GCHandle _mouseLeftHandle;
        private static GCHandle _mouseRightHandle;
        private static readonly Random _rng = new Random();
        private static int _lastKeyIdx = -1;

        // Key states
        private static bool[] _keyDown = new bool[256];
        private static bool _lAltDown = false;
        private static bool _rAltDown = false;
        private static bool _lWinDown = false;
        private static bool _rWinDown = false;
        private static bool _capsDown = false;
        private static bool _altConsumed = false;

        private static Form _settingsForm = null;
        private static ToolStripMenuItem _traySoundItem = null;

        [StructLayout(LayoutKind.Sequential)]
        private struct KBDLLHOOKSTRUCT
        {
            public uint vkCode;
            public uint scanCode;
            public uint flags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr GetModuleHandle(string lpModuleName);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

        [DllImport("user32.dll")]
        private static extern uint MapVirtualKey(uint uCode, uint uMapType);

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        [DllImport("winmm.dll", SetLastError = true)]
        private static extern bool PlaySound(IntPtr pszSound, IntPtr hmod, uint fdwSound);

        private static void LoadConfig()
        {
            try
            {
                if (!File.Exists(ConfigPath)) return;
                foreach (string line in File.ReadAllLines(ConfigPath))
                {
                    int idx = line.IndexOf('=');
                    if (idx <= 0) continue;
                    string k = line.Substring(0, idx).Trim();
                    string v = line.Substring(idx + 1).Trim();
                    if (k == "SoundEnabled") bool.TryParse(v, out _soundEnabled);
                    else if (k == "Volume") { int vol; if (int.TryParse(v, out vol)) _volume = Math.Max(0, Math.Min(100, vol)); }
                    else if (k == "RemapCapsToCtrl") bool.TryParse(v, out _remapCapsToCtrl);
                    else if (k == "RemapAltC") bool.TryParse(v, out _remapAltC);
                    else if (k == "RemapAltV") bool.TryParse(v, out _remapAltV);
                    else if (k == "RemapCtrlAltCV") bool.TryParse(v, out _remapCtrlAltCV);
                    else if (k == "RemapWinAltV") bool.TryParse(v, out _remapWinAltV);
                }
            }
            catch { }
        }

        private static void SaveConfig()
        {
            try
            {
                Directory.CreateDirectory(ConfigDir);
                File.WriteAllLines(ConfigPath, new string[]
                {
                    "SoundEnabled=" + _soundEnabled,
                    "Volume=" + _volume,
                    "RemapCapsToCtrl=" + _remapCapsToCtrl,
                    "RemapAltC=" + _remapAltC,
                    "RemapAltV=" + _remapAltV,
                    "RemapCtrlAltCV=" + _remapCtrlAltCV,
                    "RemapWinAltV=" + _remapWinAltV
                });
            }
            catch { }
        }

        private static byte[] LoadEmbeddedWav(string resourceName)
        {
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName))
            {
                if (s == null) return null;
                byte[] buf = new byte[s.Length];
                s.Read(buf, 0, buf.Length);
                return buf;
            }
        }

        private static byte[] ScaleWavVolume(byte[] raw, int volumePercent)
        {
            if (raw == null || raw.Length <= 44) return raw;
            byte[] copy = new byte[raw.Length];
            Buffer.BlockCopy(raw, 0, copy, 0, raw.Length);
            double scale = Math.Max(0.0, Math.Min(1.0, volumePercent / 100.0));
            for (int i = 44; i + 1 < copy.Length; i += 2)
            {
                short sample = (short)(copy[i] | (copy[i + 1] << 8));
                int scaled = (int)(sample * scale);
                if (scaled > 32767) scaled = 32767;
                else if (scaled < -32768) scaled = -32768;
                copy[i] = (byte)(scaled & 0xFF);
                copy[i + 1] = (byte)((scaled >> 8) & 0xFF);
            }
            return copy;
        }

        private static void FreeAudioHandles()
        {
            for (int i = 0; i < 4; i++)
            {
                if (_keyHandles[i].IsAllocated) _keyHandles[i].Free();
            }
            if (_mouseLeftHandle.IsAllocated) _mouseLeftHandle.Free();
            if (_mouseRightHandle.IsAllocated) _mouseRightHandle.Free();
        }

        private static void ApplyVolume()
        {
            FreeAudioHandles();
            for (int i = 0; i < 4; i++)
            {
                _scaledKeyWavs[i] = ScaleWavVolume(_rawKeyWavs[i], _volume);
                if (_scaledKeyWavs[i] != null)
                    _keyHandles[i] = GCHandle.Alloc(_scaledKeyWavs[i], GCHandleType.Pinned);
            }
            _scaledMouseLeftWav = ScaleWavVolume(_rawMouseLeftWav, _volume);
            if (_scaledMouseLeftWav != null)
                _mouseLeftHandle = GCHandle.Alloc(_scaledMouseLeftWav, GCHandleType.Pinned);

            _scaledMouseRightWav = ScaleWavVolume(_rawMouseRightWav, _volume);
            if (_scaledMouseRightWav != null)
                _mouseRightHandle = GCHandle.Alloc(_scaledMouseRightWav, GCHandleType.Pinned);
        }

        private static void InitSounds()
        {
            for (int i = 0; i < 4; i++)
            {
                _rawKeyWavs[i] = LoadEmbeddedWav("key" + (i + 1) + ".wav");
            }
            _rawMouseLeftWav = LoadEmbeddedWav("mouse.wav");
            _rawMouseRightWav = LoadEmbeddedWav("mouse_right.wav") ?? _rawMouseLeftWav;
            ApplyVolume();
        }

        private static void PlayKeySound()
        {
            if (!_soundEnabled || _volume <= 0) return;
            int idx = _rng.Next(4);
            if (idx == _lastKeyIdx) idx = (idx + 1) % 4;
            _lastKeyIdx = idx;
            if (_keyHandles[idx].IsAllocated)
            {
                PlaySound(_keyHandles[idx].AddrOfPinnedObject(), IntPtr.Zero, SND_MEMORY | SND_ASYNC | SND_NODEFAULT);
            }
        }

        private static void PlayMouseSound(bool isRight)
        {
            if (!_soundEnabled || _volume <= 0) return;
            GCHandle h = isRight ? _mouseRightHandle : _mouseLeftHandle;
            if (h.IsAllocated)
            {
                PlaySound(h.AddrOfPinnedObject(), IntPtr.Zero, SND_MEMORY | SND_ASYNC | SND_NODEFAULT);
            }
        }

        private static void SendKey(ushort vk, bool keyUp)
        {
            byte scan = (byte)MapVirtualKey(vk, 0);
            uint flags = keyUp ? KEYEVENTF_KEYUP : 0;
            if (vk == VK_LWIN || vk == VK_RWIN || vk == VK_RMENU)
            {
                flags |= KEYEVENTF_EXTENDEDKEY;
            }
            keybd_event((byte)vk, scan, flags, UIntPtr.Zero);
        }

        private static bool IsCtrlActive()
        {
            return _capsDown || ((GetAsyncKeyState(VK_CONTROL) & 0x8000) != 0);
        }

        private static bool IsAltActive()
        {
            return _lAltDown || _rAltDown || ((GetAsyncKeyState(VK_MENU) & 0x8000) != 0);
        }

        private static IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                KBDLLHOOKSTRUCT kb = (KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(KBDLLHOOKSTRUCT));
                if ((kb.flags & LLKHF_INJECTED) != 0)
                {
                    return CallNextHookEx(_hookID, nCode, wParam, lParam);
                }

                int msg = wParam.ToInt32();
                bool isDown = (msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN);
                bool isUp = (msg == WM_KEYUP || msg == WM_SYSKEYUP);
                int vk = (int)kb.vkCode;

                if (isDown)
                {
                    if (vk >= 0 && vk < 256)
                    {
                        if (!_keyDown[vk])
                        {
                            _keyDown[vk] = true;
                            PlayKeySound();
                        }
                    }
                    else
                    {
                        PlayKeySound();
                    }
                }
                else if (isUp && vk >= 0 && vk < 256)
                {
                    _keyDown[vk] = false;
                }

                // 1. CapsLock -> Left Ctrl
                if (_remapCapsToCtrl && vk == VK_CAPITAL)
                {
                    if (isDown) { _capsDown = true; SendKey((ushort)VK_LCONTROL, false); return (IntPtr)1; }
                    if (isUp) { _capsDown = false; SendKey((ushort)VK_LCONTROL, true); return (IntPtr)1; }
                }

                // Track physical Win state
                if (vk == VK_LWIN) { if (isDown) _lWinDown = true; if (isUp) _lWinDown = false; }
                else if (vk == VK_RWIN) { if (isDown) _rWinDown = true; if (isUp) _rWinDown = false; }

                // Track physical Alt state
                if (vk == VK_LMENU)
                {
                    if (isDown) _lAltDown = true;
                    if (isUp) { _lAltDown = false; if (_altConsumed) { _altConsumed = false; return (IntPtr)1; } }
                }
                else if (vk == VK_RMENU)
                {
                    if (isDown) _rAltDown = true;
                    if (isUp) { _rAltDown = false; if (_altConsumed) { _altConsumed = false; return (IntPtr)1; } }
                }

                // 2. Win + Alt + V -> clean Win + X
                if (_remapWinAltV && (_lWinDown || _rWinDown) && IsAltActive() && vk == VK_V)
                {
                    if (isDown)
                    {
                        _altConsumed = true;
                        ThreadPool.QueueUserWorkItem(_ =>
                        {
                            SendKey((ushort)VK_LMENU, true);
                            SendKey((ushort)VK_RMENU, true);
                            Thread.Sleep(25);
                            SendKey((ushort)VK_LWIN, false);
                            SendKey((ushort)VK_X, false);
                            Thread.Sleep(20);
                            SendKey((ushort)VK_X, true);
                            SendKey((ushort)VK_LWIN, true);
                        });
                        return (IntPtr)1;
                    }
                    if (isUp) return (IntPtr)1;
                }

                // 3. CapsLock (Ctrl) + Alt + C/V -> Ctrl+Z / Ctrl+X
                if (_remapCtrlAltCV && IsCtrlActive() && IsAltActive() && (vk == VK_C || vk == VK_V))
                {
                    ushort targetVk = (vk == VK_C) ? (ushort)VK_Z : (ushort)VK_X;
                    if (isDown)
                    {
                        _altConsumed = true;
                        ThreadPool.QueueUserWorkItem(_ =>
                        {
                            SendKey((ushort)VK_LMENU, true);
                            SendKey((ushort)VK_RMENU, true);
                            Thread.Sleep(25);
                            SendKey((ushort)VK_LCONTROL, false);
                            SendKey(targetVk, false);
                            Thread.Sleep(20);
                            SendKey(targetVk, true);
                        });
                        return (IntPtr)1;
                    }
                    if (isUp) return (IntPtr)1;
                }

                // 4. Alt + C -> Z, Alt + V -> X
                if (IsAltActive() && ((_remapAltC && vk == VK_C) || (_remapAltV && vk == VK_V)))
                {
                    ushort targetVk = (vk == VK_C) ? (ushort)VK_Z : (ushort)VK_X;
                    if (isDown)
                    {
                        if (!_altConsumed)
                        {
                            SendKey((ushort)VK_LMENU, true);
                            SendKey((ushort)VK_RMENU, true);
                            _altConsumed = true;
                        }
                        SendKey(targetVk, false);
                        return (IntPtr)1;
                    }
                    if (isUp) { SendKey(targetVk, true); return (IntPtr)1; }
                }
            }
            return CallNextHookEx(_hookID, nCode, wParam, lParam);
        }

        private static IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                int msg = wParam.ToInt32();
                if (msg == WM_LBUTTONDOWN || msg == WM_MBUTTONDOWN) PlayMouseSound(false);
                else if (msg == WM_RBUTTONDOWN) PlayMouseSound(true);
            }
            return CallNextHookEx(_mouseHookID, nCode, wParam, lParam);
        }

        private static void ShowSettingsWindow()
        {
            if (_settingsForm != null && !_settingsForm.IsDisposed)
            {
                _settingsForm.BringToFront();
                _settingsForm.Activate();
                return;
            }

            Form f = new Form();
            f.Text = "KeyboardRemap v2.0 — Pengaturan & Custom";
            f.Size = new Size(430, 440);
            f.FormBorderStyle = FormBorderStyle.FixedDialog;
            f.MaximizeBox = false;
            f.StartPosition = FormStartPosition.CenterScreen;
            f.BackColor = Color.FromArgb(24, 24, 28);
            f.ForeColor = Color.White;
            f.Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);

            Label lblTitle = new Label { Text = "Pengaturan KeyboardRemap", Font = new Font("Segoe UI", 12, FontStyle.Bold), Location = new Point(20, 15), Size = new Size(380, 28) };
            f.Controls.Add(lblTitle);

            // Sound section
            GroupBox grpSound = new GroupBox { Text = "Sound FX (Ketik & Mouse)", ForeColor = Color.FromArgb(192, 132, 252), Location = new Point(20, 52), Size = new Size(375, 115) };
            CheckBox chkSound = new CheckBox { Text = "Aktifkan Efek Suara", Checked = _soundEnabled, ForeColor = Color.White, Location = new Point(15, 25), Size = new Size(180, 24) };
            Label lblVol = new Label { Text = "Volume: " + _volume + "%", ForeColor = Color.LightGray, Location = new Point(15, 55), Size = new Size(100, 22) };
            TrackBar trkVol = new TrackBar { Minimum = 0, Maximum = 100, Value = _volume, TickFrequency = 10, Location = new Point(115, 50), Size = new Size(180, 40) };
            Button btnTest = new Button { Text = "Test", Location = new Point(300, 52), Size = new Size(60, 26), BackColor = Color.FromArgb(88, 28, 135), ForeColor = Color.White, FlatStyle = FlatStyle.Flat };

            chkSound.CheckedChanged += (s, e) => {
                _soundEnabled = chkSound.Checked;
                if (_traySoundItem != null) { _traySoundItem.Checked = _soundEnabled; _traySoundItem.Text = _soundEnabled ? "Sound Efek: ON" : "Sound Efek: OFF"; }
            };
            trkVol.Scroll += (s, e) => {
                _volume = trkVol.Value;
                lblVol.Text = "Volume: " + _volume + "%";
                ApplyVolume();
            };
            btnTest.Click += (s, e) => { PlayKeySound(); };

            grpSound.Controls.AddRange(new Control[] { chkSound, lblVol, trkVol, btnTest });
            f.Controls.Add(grpSound);

            // Remap rules section
            GroupBox grpRemap = new GroupBox { Text = "Custom Mapping Tombol", ForeColor = Color.FromArgb(192, 132, 252), Location = new Point(20, 178), Size = new Size(375, 165) };
            CheckBox chkCaps = new CheckBox { Text = "CapsLock  →  Ctrl (Copy/Paste/Select All)", Checked = _remapCapsToCtrl, ForeColor = Color.White, Location = new Point(15, 25), Size = new Size(340, 24) };
            CheckBox chkAltC = new CheckBox { Text = "Alt + C  →  Z (Shift+Alt+C = Z Kapital)", Checked = _remapAltC, ForeColor = Color.White, Location = new Point(15, 52), Size = new Size(340, 24) };
            CheckBox chkAltV = new CheckBox { Text = "Alt + V  →  X (Shift+Alt+V = X Kapital)", Checked = _remapAltV, ForeColor = Color.White, Location = new Point(15, 79), Size = new Size(340, 24) };
            CheckBox chkCtrlAlt = new CheckBox { Text = "CapsLock + Alt + C/V  →  Ctrl+Z / Ctrl+X", Checked = _remapCtrlAltCV, ForeColor = Color.White, Location = new Point(15, 106), Size = new Size(340, 24) };
            CheckBox chkWinAlt = new CheckBox { Text = "Win + Alt + V  →  Win + X (Power Menu)", Checked = _remapWinAltV, ForeColor = Color.White, Location = new Point(15, 133), Size = new Size(340, 24) };

            chkCaps.CheckedChanged += (s, e) => _remapCapsToCtrl = chkCaps.Checked;
            chkAltC.CheckedChanged += (s, e) => _remapAltC = chkAltC.Checked;
            chkAltV.CheckedChanged += (s, e) => _remapAltV = chkAltV.Checked;
            chkCtrlAlt.CheckedChanged += (s, e) => _remapCtrlAltCV = chkCtrlAlt.Checked;
            chkWinAlt.CheckedChanged += (s, e) => _remapWinAltV = chkWinAlt.Checked;

            grpRemap.Controls.AddRange(new Control[] { chkCaps, chkAltC, chkAltV, chkCtrlAlt, chkWinAlt });
            f.Controls.Add(grpRemap);

            Button btnSave = new Button { Text = "Simpan & Tutup", Location = new Point(145, 358), Size = new Size(135, 32), BackColor = Color.FromArgb(147, 51, 234), ForeColor = Color.White, FlatStyle = FlatStyle.Flat, Font = new Font("Segoe UI", 9.5f, FontStyle.Bold) };
            btnSave.Click += (s, e) => { SaveConfig(); f.Close(); };
            f.Controls.Add(btnSave);

            f.FormClosing += (s, e) => SaveConfig();
            _settingsForm = f;
            f.Show();
        }

        [STAThread]
        static void Main()
        {
            bool createdNew;
            using (Mutex mutex = new Mutex(true, "Global\\KeyboardRemapApp_SingleInstance", out createdNew))
            {
                if (!createdNew) return;

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

                LoadConfig();
                InitSounds();

                using (Process curProcess = Process.GetCurrentProcess())
                using (ProcessModule curModule = curProcess.MainModule)
                {
                    IntPtr hMod = GetModuleHandle(curModule.ModuleName);
                    _hookID = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, hMod, 0);
                    _mouseHookID = SetWindowsHookEx(WH_MOUSE_LL, _mouseProc, hMod, 0);
                }

                NotifyIcon notifyIcon = new NotifyIcon();
                notifyIcon.Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Application;
                notifyIcon.Text = "KeyboardRemap v2.0 (Klik 2x untuk Pengaturan)";
                notifyIcon.Visible = true;
                notifyIcon.DoubleClick += (s, e) => ShowSettingsWindow();

                ContextMenuStrip menu = new ContextMenuStrip();
                ToolStripItem settingsItem = menu.Items.Add("⚙ Pengaturan & Custom...");
                settingsItem.Click += (s, e) => ShowSettingsWindow();

                _traySoundItem = new ToolStripMenuItem(_soundEnabled ? "Sound Efek: ON" : "Sound Efek: OFF");
                _traySoundItem.Checked = _soundEnabled;
                _traySoundItem.Click += (s, e) =>
                {
                    _soundEnabled = !_soundEnabled;
                    _traySoundItem.Checked = _soundEnabled;
                    _traySoundItem.Text = _soundEnabled ? "Sound Efek: ON" : "Sound Efek: OFF";
                    SaveConfig();
                };
                menu.Items.Add(_traySoundItem);
                menu.Items.Add(new ToolStripSeparator());

                ToolStripItem exitItem = menu.Items.Add("Matikan Remap (Exit)");
                exitItem.Click += (s, e) =>
                {
                    SaveConfig();
                    if (_hookID != IntPtr.Zero) { UnhookWindowsHookEx(_hookID); _hookID = IntPtr.Zero; }
                    if (_mouseHookID != IntPtr.Zero) { UnhookWindowsHookEx(_mouseHookID); _mouseHookID = IntPtr.Zero; }
                    FreeAudioHandles();
                    notifyIcon.Visible = false;
                    notifyIcon.Dispose();
                    Application.Exit();
                };
                notifyIcon.ContextMenuStrip = menu;

                Application.Run();
            }
        }
    }
}
