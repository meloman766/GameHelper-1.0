// <copyright file="KeyboardInput.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace CampaignHelperRegex
{
    using System;
    using System.Diagnostics;
    using System.Runtime.InteropServices;
    using System.Text;
    using System.Threading;

    /// <summary>
    ///     Window helpers and synthetic text input used to put the vendor search regex into the game.
    ///     Text is typed with SendInput/KEYEVENTF_UNICODE: unlike clipboard + Ctrl+V this does not
    ///     depend on the game's paste binding, keyboard layout or on the clipboard surviving the
    ///     overlay's own clipboard writes. It still needs the game's search field to be focused.
    /// </summary>
    public static class KeyboardInput
    {
        private const uint InputKeyboard = 1;
        private const uint KeyEventKeyUp = 0x0002;
        private const uint KeyEventUnicode = 0x0004;
        private const int SwRestore = 9;

        private const ushort VkControl = 0x11;
        private const ushort VkF = 0x46;
        private const ushort VkReturn = 0x0D;

        /// <summary>Sends Enter, used to open the chat and to submit a command.</summary>
        public static bool SendEnter()
        {
            try
            {
                var size = Marshal.SizeOf<INPUT>();
                var inputs = new INPUT[2];
                inputs[0].type = InputKeyboard;
                inputs[0].Data.Keyboard = new KEYBDINPUT { wVk = VkReturn, dwFlags = 0 };
                inputs[1].type = InputKeyboard;
                inputs[1].Data.Keyboard = new KEYBDINPUT { wVk = VkReturn, dwFlags = KeyEventKeyUp };
                return SendInput(2, inputs, size) == 2;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        ///     Sends Ctrl+F, which is the game's own shortcut for focusing the search field
        ///     (vendor and stash). The game has to be the foreground window for it to register.
        /// </summary>
        public static bool SendCtrlF()
        {
            try
            {
                var size = Marshal.SizeOf<INPUT>();
                var inputs = new INPUT[4];

                inputs[0].type = InputKeyboard;
                inputs[0].Data.Keyboard = new KEYBDINPUT { wVk = VkControl, dwFlags = 0 };

                inputs[1].type = InputKeyboard;
                inputs[1].Data.Keyboard = new KEYBDINPUT { wVk = VkF, dwFlags = 0 };

                inputs[2].type = InputKeyboard;
                inputs[2].Data.Keyboard = new KEYBDINPUT { wVk = VkF, dwFlags = KeyEventKeyUp };

                inputs[3].type = InputKeyboard;
                inputs[3].Data.Keyboard = new KEYBDINPUT { wVk = VkControl, dwFlags = KeyEventKeyUp };

                return SendInput(4, inputs, size) == 4;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>Types text character by character into the foreground window.</summary>
        public static bool TypeText(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return false;
            }

            try
            {
                var size = Marshal.SizeOf<INPUT>();
                foreach (var ch in text)
                {
                    var down = new INPUT[1];
                    down[0].type = InputKeyboard;
                    down[0].Data.Keyboard = new KEYBDINPUT
                    {
                        wVk = 0,
                        wScan = ch,
                        dwFlags = KeyEventUnicode,
                        time = 0,
                        dwExtraInfo = UIntPtr.Zero,
                    };

                    var up = new INPUT[1];
                    up[0] = down[0];
                    up[0].Data.Keyboard.dwFlags = KeyEventUnicode | KeyEventKeyUp;

                    if (SendInput(1, down, size) != 1)
                    {
                        return false;
                    }

                    SendInput(1, up, size);
                    Thread.Sleep(6);
                }

                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>Brings a window to the foreground, restoring it if minimised.</summary>
        public static bool FocusWindow(IntPtr handle)
        {
            if (handle == IntPtr.Zero)
            {
                return false;
            }

            try
            {
                if (IsIconic(handle))
                {
                    ShowWindow(handle, SwRestore);
                }

                return SetForegroundWindow(handle);
            }
            catch
            {
                return false;
            }
        }

        /// <summary>Describes the foreground window for the diagnostic log.</summary>
        public static string DescribeForeground()
        {
            try
            {
                var handle = GetForegroundWindow();
                if (handle == IntPtr.Zero)
                {
                    return "none";
                }

                var builder = new StringBuilder(GetWindowTextLength(handle) + 2);
                GetWindowText(handle, builder, builder.Capacity);

                var processId = 0u;
                GetWindowThreadProcessId(handle, ref processId);
                var processName = "?";
                try
                {
                    using var process = Process.GetProcessById((int)processId);
                    processName = process.ProcessName;
                }
                catch
                {
                    // process may be gone
                }

                return $"{processName} hwnd=0x{handle.ToInt64():X} title='{builder}'";
            }
            catch
            {
                return "unknown";
            }
        }

        /// <summary>Gets the main window handle of a process, or IntPtr.Zero.</summary>
        public static IntPtr MainWindowOf(uint processId)
        {
            if (processId == 0)
            {
                return IntPtr.Zero;
            }

            try
            {
                using var process = Process.GetProcessById((int)processId);
                return process.MainWindowHandle;
            }
            catch
            {
                return IntPtr.Zero;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct INPUT
        {
            public uint type;
            public InputUnion Data;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct InputUnion
        {
            [FieldOffset(0)] public MOUSEINPUT Mouse;
            [FieldOffset(0)] public KEYBDINPUT Keyboard;
            [FieldOffset(0)] public HARDWAREINPUT Hardware;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MOUSEINPUT
        {
            public int dx;
            public int dy;
            public uint mouseData;
            public uint dwFlags;
            public uint time;
            public UIntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct KEYBDINPUT
        {
            public ushort wVk;
            public ushort wScan;
            public uint dwFlags;
            public uint time;
            public UIntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct HARDWAREINPUT
        {
            public uint uMsg;
            public ushort wParamL;
            public ushort wParamH;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int count);

        [DllImport("user32.dll")]
        private static extern int GetWindowTextLength(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, ref uint processId);
    }
}
