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

        private static bool _soundEnabled = true;
        private static byte[] _keyWav;
        private static byte[] _mouseWav;
        private static GCHandle _keyWavHandle;
        private static GCHandle _mouseWavHandle;

        private static bool _lAltDown = false;
        private static bool _rAltDown = false;
        private static bool _lWinDown = false;
        private static bool _rWinDown = false;
        private static bool _capsDown = false;
        private static bool _altConsumed = false;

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

        private static byte[] BuildClickWav(int durationMs, double baseFreq, double decay, double volume)
        {
            int sampleRate = 22050;
            int numSamples = (sampleRate * durationMs) / 1000;
            int dataSize = numSamples * 2;
            using (MemoryStream ms = new MemoryStream(44 + dataSize))
            using (BinaryWriter bw = new BinaryWriter(ms))
            {
                bw.Write(new char[] { 'R', 'I', 'F', 'F' });
                bw.Write(36 + dataSize);
                bw.Write(new char[] { 'W', 'A', 'V', 'E' });
                bw.Write(new char[] { 'f', 'm', 't', ' ' });
                bw.Write(16);
                bw.Write((short)1);
                bw.Write((short)1);
                bw.Write(sampleRate);
                bw.Write(sampleRate * 2);
                bw.Write((short)2);
                bw.Write((short)16);
                bw.Write(new char[] { 'd', 'a', 't', 'a' });
                bw.Write(dataSize);

                Random rng = new Random(42);
                for (int i = 0; i < numSamples; i++)
                {
                    double t = (double)i / sampleRate;
                    double env = Math.Exp(-decay * t);
                    double tone = Math.Sin(2.0 * Math.PI * baseFreq * t);
                    double noise = (rng.NextDouble() * 2.0 - 1.0) * 0.35;
                    double sample = (tone * 0.65 + noise) * env * volume;
                    short s = (short)Math.Max(-32767, Math.Min(32767, sample * 32767.0));
                    bw.Write(s);
                }
                return ms.ToArray();
            }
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

        private static void InitSounds()
        {
            _keyWav = LoadEmbeddedWav("key.wav") ?? BuildClickWav(28, 320.0, 140.0, 0.55);
            _mouseWav = LoadEmbeddedWav("mouse.wav") ?? BuildClickWav(20, 750.0, 210.0, 0.50);
            _keyWavHandle = GCHandle.Alloc(_keyWav, GCHandleType.Pinned);
            _mouseWavHandle = GCHandle.Alloc(_mouseWav, GCHandleType.Pinned);
        }

        private static void PlayKeySound()
        {
            if (_soundEnabled && _keyWavHandle.IsAllocated)
            {
                PlaySound(_keyWavHandle.AddrOfPinnedObject(), IntPtr.Zero, SND_MEMORY | SND_ASYNC | SND_NODEFAULT);
            }
        }

        private static void PlayMouseSound()
        {
            if (_soundEnabled && _mouseWavHandle.IsAllocated)
            {
                PlaySound(_mouseWavHandle.AddrOfPinnedObject(), IntPtr.Zero, SND_MEMORY | SND_ASYNC | SND_NODEFAULT);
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
                    PlayKeySound();
                }

                // 1. CapsLock -> Left Ctrl
                if (vk == VK_CAPITAL)
                {
                    if (isDown)
                    {
                        _capsDown = true;
                        SendKey((ushort)VK_LCONTROL, false);
                        return (IntPtr)1;
                    }
                    if (isUp)
                    {
                        _capsDown = false;
                        SendKey((ushort)VK_LCONTROL, true);
                        return (IntPtr)1;
                    }
                }

                // Track physical Win state
                if (vk == VK_LWIN)
                {
                    if (isDown) _lWinDown = true;
                    if (isUp) _lWinDown = false;
                }
                else if (vk == VK_RWIN)
                {
                    if (isDown) _rWinDown = true;
                    if (isUp) _rWinDown = false;
                }

                // Track physical Alt state
                if (vk == VK_LMENU)
                {
                    if (isDown) _lAltDown = true;
                    if (isUp)
                    {
                        _lAltDown = false;
                        if (_altConsumed)
                        {
                            _altConsumed = false;
                            return (IntPtr)1;
                        }
                    }
                }
                else if (vk == VK_RMENU)
                {
                    if (isDown) _rAltDown = true;
                    if (isUp)
                    {
                        _rAltDown = false;
                        if (_altConsumed)
                        {
                            _altConsumed = false;
                            return (IntPtr)1;
                        }
                    }
                }

                // 2. Win + Alt + V -> clean Win + X
                if ((_lWinDown || _rWinDown) && IsAltActive() && vk == VK_V)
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

                // 3. CapsLock (Ctrl) + Alt + C -> clean Ctrl + Z (Undo)
                //    CapsLock (Ctrl) + Alt + V -> clean Ctrl + X (Cut)
                if (IsCtrlActive() && IsAltActive() && (vk == VK_C || vk == VK_V))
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
                if (IsAltActive() && (vk == VK_C || vk == VK_V))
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
                    if (isUp)
                    {
                        SendKey(targetVk, true);
                        return (IntPtr)1;
                    }
                }
            }
            return CallNextHookEx(_hookID, nCode, wParam, lParam);
        }

        private static IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                int msg = wParam.ToInt32();
                if (msg == WM_LBUTTONDOWN || msg == WM_RBUTTONDOWN || msg == WM_MBUTTONDOWN)
                {
                    PlayMouseSound();
                }
            }
            return CallNextHookEx(_mouseHookID, nCode, wParam, lParam);
        }

        [STAThread]
        static void Main()
        {
            bool createdNew;
            using (Mutex mutex = new Mutex(true, "Global\\KeyboardRemapApp_SingleInstance", out createdNew))
            {
                if (!createdNew)
                {
                    return; // Already running
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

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
                notifyIcon.Text = "KeyboardRemap Aktif (CapsLock=Ctrl, Alt+C=Z, Alt+V=X)";
                notifyIcon.Visible = true;

                ContextMenuStrip menu = new ContextMenuStrip();
                menu.Items.Add("CapsLock = Ctrl").Enabled = false;
                menu.Items.Add("Alt + C = Z | Alt + V = X").Enabled = false;
                menu.Items.Add("CapsLock + Alt + C/V = Ctrl+Z / Ctrl+X").Enabled = false;
                menu.Items.Add(new ToolStripSeparator());
                ToolStripMenuItem soundItem = new ToolStripMenuItem("Sound Efek: ON");
                soundItem.Checked = true;
                soundItem.Click += (s, e) =>
                {
                    _soundEnabled = !_soundEnabled;
                    soundItem.Checked = _soundEnabled;
                    soundItem.Text = _soundEnabled ? "Sound Efek: ON" : "Sound Efek: OFF";
                };
                menu.Items.Add(soundItem);
                menu.Items.Add(new ToolStripSeparator());
                ToolStripItem exitItem = menu.Items.Add("Matikan Remap (Exit)");
                exitItem.Click += (s, e) =>
                {
                    if (_hookID != IntPtr.Zero)
                    {
                        UnhookWindowsHookEx(_hookID);
                        _hookID = IntPtr.Zero;
                    }
                    if (_mouseHookID != IntPtr.Zero)
                    {
                        UnhookWindowsHookEx(_mouseHookID);
                        _mouseHookID = IntPtr.Zero;
                    }
                    if (_keyWavHandle.IsAllocated) _keyWavHandle.Free();
                    if (_mouseWavHandle.IsAllocated) _mouseWavHandle.Free();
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
