using System.Runtime.InteropServices;

namespace RemotePc.Agent.Services;

public sealed record InputCommand(
    string Type,
    int Dx = 0,
    int Dy = 0,
    double? NormX = null,
    double? NormY = null,
    string? Button = null,
    string? Action = null,
    string? Key = null,
    string[]? Modifiers = null,
    string? Text = null);

public interface IInputSimulator
{
    ActionResult Execute(InputCommand command);
}

public sealed class InputSimulationService : IInputSimulator
{
    private const int InputMouse = 0;
    private const int InputKeyboard = 1;

    private const uint MouseEventMove = 0x0001;
    private const uint MouseEventLeftDown = 0x0002;
    private const uint MouseEventLeftUp = 0x0004;
    private const uint MouseEventRightDown = 0x0008;
    private const uint MouseEventRightUp = 0x0010;
    private const uint MouseEventMiddleDown = 0x0020;
    private const uint MouseEventMiddleUp = 0x0040;
    private const uint MouseEventWheel = 0x0800;
    private const uint MouseEventHWheel = 0x1000;
    private const uint MouseEventAbsolute = 0x8000;
    private const uint MouseEventVirtualDesk = 0x4000;

    private const uint KeyEventKeyUp = 0x0002;
    private const uint KeyEventUnicode = 0x0004;

    private static readonly Dictionary<string, ushort> KeyMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ENTER"] = 0x0D,
        ["RETURN"] = 0x0D,
        ["BACKSPACE"] = 0x08,
        ["TAB"] = 0x09,
        ["ESC"] = 0x1B,
        ["ESCAPE"] = 0x1B,
        ["SPACE"] = 0x20,
        ["LEFT"] = 0x25,
        ["UP"] = 0x26,
        ["RIGHT"] = 0x27,
        ["DOWN"] = 0x28,
        ["HOME"] = 0x24,
        ["END"] = 0x23,
        ["PGUP"] = 0x21,
        ["PAGEUP"] = 0x21,
        ["PGDN"] = 0x22,
        ["PAGEDOWN"] = 0x22,
        ["INS"] = 0x2D,
        ["INSERT"] = 0x2D,
        ["DEL"] = 0x2E,
        ["DELETE"] = 0x2E,
        ["WIN"] = 0x5B,
        ["LWIN"] = 0x5B,
        ["CTRL"] = 0x11,
        ["CONTROL"] = 0x11,
        ["ALT"] = 0x12,
        ["SHIFT"] = 0x10,
        ["CAPSLOCK"] = 0x14,
        ["PRINTSCREEN"] = 0x2C,
        ["F1"] = 0x70,
        ["F2"] = 0x71,
        ["F3"] = 0x72,
        ["F4"] = 0x73,
        ["F5"] = 0x74,
        ["F6"] = 0x75,
        ["F7"] = 0x76,
        ["F8"] = 0x77,
        ["F9"] = 0x78,
        ["F10"] = 0x79,
        ["F11"] = 0x7A,
        ["F12"] = 0x7B
    };

    public ActionResult Execute(InputCommand command)
    {
        if (string.IsNullOrWhiteSpace(command.Type))
        {
            return new ActionResult(false, "Input type is required.");
        }

        return command.Type.ToLowerInvariant() switch
        {
            "move" => Move(command),
            "click" => Click(command),
            "scroll" => Scroll(command),
            "key" => Key(command),
            "text" => TypeText(command.Text),
            _ => new ActionResult(false, $"Unsupported input type '{command.Type}'.")
        };
    }

    private static ActionResult Move(InputCommand command)
    {
        if (command.NormX is { } nx && command.NormY is { } ny)
        {
            var clampedX = Math.Clamp(nx, 0.0, 1.0);
            var clampedY = Math.Clamp(ny, 0.0, 1.0);
            var absX = (int)Math.Round(clampedX * 65535.0);
            var absY = (int)Math.Round(clampedY * 65535.0);
            SendMouseInput(absX, absY, 0, MouseEventMove | MouseEventAbsolute | MouseEventVirtualDesk);
            return new ActionResult(true, "Moved cursor.");
        }

        SendMouseInput(command.Dx, command.Dy, 0, MouseEventMove);
        return new ActionResult(true, "Moved cursor.");
    }

    private static ActionResult Click(InputCommand command)
    {
        if (command.NormX is { } nx && command.NormY is { } ny)
        {
            Move(command);
        }

        var button = (command.Button ?? "left").ToLowerInvariant();
        var action = (command.Action ?? "click").ToLowerInvariant();

        (uint downFlag, uint upFlag) = button switch
        {
            "left" => (MouseEventLeftDown, MouseEventLeftUp),
            "right" => (MouseEventRightDown, MouseEventRightUp),
            "middle" => (MouseEventMiddleDown, MouseEventMiddleUp),
            _ => (0u, 0u)
        };

        if (downFlag == 0)
        {
            return new ActionResult(false, $"Unsupported mouse button '{command.Button}'.");
        }

        switch (action)
        {
            case "down":
                SendMouseInput(0, 0, 0, downFlag);
                break;
            case "up":
                SendMouseInput(0, 0, 0, upFlag);
                break;
            case "double":
                SendMouseInput(0, 0, 0, downFlag);
                SendMouseInput(0, 0, 0, upFlag);
                SendMouseInput(0, 0, 0, downFlag);
                SendMouseInput(0, 0, 0, upFlag);
                break;
            case "click":
                SendMouseInput(0, 0, 0, downFlag);
                SendMouseInput(0, 0, 0, upFlag);
                break;
            default:
                return new ActionResult(false, $"Unsupported mouse action '{command.Action}'.");
        }

        return new ActionResult(true, "Mouse action sent.");
    }

    private static ActionResult Scroll(InputCommand command)
    {
        if (command.Dy != 0)
        {
            SendMouseInput(0, 0, unchecked((uint)command.Dy), MouseEventWheel);
        }

        if (command.Dx != 0)
        {
            SendMouseInput(0, 0, unchecked((uint)command.Dx), MouseEventHWheel);
        }

        return new ActionResult(true, "Scroll sent.");
    }

    private static ActionResult Key(InputCommand command)
    {
        if (string.IsNullOrWhiteSpace(command.Key))
        {
            return new ActionResult(false, "Key is required.");
        }

        if (!TryResolveVirtualKey(command.Key.Trim(), out var vk))
        {
            return new ActionResult(false, $"Unsupported key '{command.Key}'.");
        }

        var modVks = new List<ushort>();
        if (command.Modifiers is not null)
        {
            foreach (var mod in command.Modifiers)
            {
                if (!string.IsNullOrWhiteSpace(mod) && TryResolveVirtualKey(mod.Trim(), out var modVk))
                {
                    modVks.Add(modVk);
                }
            }
        }

        var inputs = new List<INPUT>();
        foreach (var modVk in modVks)
        {
            inputs.Add(CreateKeyInput(modVk, keyUp: false));
        }

        inputs.Add(CreateKeyInput(vk, keyUp: false));
        inputs.Add(CreateKeyInput(vk, keyUp: true));

        for (var i = modVks.Count - 1; i >= 0; i--)
        {
            inputs.Add(CreateKeyInput(modVks[i], keyUp: true));
        }

        SendInputs(inputs.ToArray());
        return new ActionResult(true, "Key sent.");
    }

    private static ActionResult TypeText(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return new ActionResult(true, "No text to type.");
        }

        if (text.Length > 2048)
        {
            return new ActionResult(false, "Text length exceeds 2048 characters.");
        }

        var inputs = new List<INPUT>(text.Length * 2);
        foreach (var ch in text)
        {
            if (ch == '\r')
            {
                continue;
            }

            if (ch == '\n')
            {
                inputs.Add(CreateKeyInput(0x0D, keyUp: false));
                inputs.Add(CreateKeyInput(0x0D, keyUp: true));
                continue;
            }

            inputs.Add(CreateUnicodeInput(ch, keyUp: false));
            inputs.Add(CreateUnicodeInput(ch, keyUp: true));
        }

        if (inputs.Count > 0)
        {
            SendInputs(inputs.ToArray());
        }

        return new ActionResult(true, "Text typed.");
    }

    private static bool TryResolveVirtualKey(string key, out ushort vk)
    {
        if (KeyMap.TryGetValue(key, out vk))
        {
            return true;
        }

        if (key.Length == 1)
        {
            var ch = char.ToUpperInvariant(key[0]);
            if (ch is (>= 'A' and <= 'Z') or (>= '0' and <= '9'))
            {
                vk = ch;
                return true;
            }
        }

        vk = 0;
        return false;
    }

    private static void SendMouseInput(int dx, int dy, uint mouseData, uint flags)
    {
        var input = new INPUT
        {
            type = InputMouse,
            U = new InputUnion
            {
                mi = new MOUSEINPUT
                {
                    dx = dx,
                    dy = dy,
                    mouseData = mouseData,
                    dwFlags = flags,
                    time = 0,
                    dwExtraInfo = IntPtr.Zero
                }
            }
        };
        SendInputs([input]);
    }

    private static INPUT CreateKeyInput(ushort vk, bool keyUp)
    {
        return new INPUT
        {
            type = InputKeyboard,
            U = new InputUnion
            {
                ki = new KEYBDINPUT
                {
                    wVk = vk,
                    wScan = 0,
                    dwFlags = keyUp ? KeyEventKeyUp : 0,
                    time = 0,
                    dwExtraInfo = IntPtr.Zero
                }
            }
        };
    }

    private static INPUT CreateUnicodeInput(char ch, bool keyUp)
    {
        return new INPUT
        {
            type = InputKeyboard,
            U = new InputUnion
            {
                ki = new KEYBDINPUT
                {
                    wVk = 0,
                    wScan = ch,
                    dwFlags = KeyEventUnicode | (keyUp ? KeyEventKeyUp : 0),
                    time = 0,
                    dwExtraInfo = IntPtr.Zero
                }
            }
        };
    }

    private static void SendInputs(INPUT[] inputs)
    {
        if (inputs.Length == 0)
        {
            return;
        }

        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, [In] INPUT[] pInputs, int cbSize);

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public int type;
        public InputUnion U;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)]
        public MOUSEINPUT mi;
        [FieldOffset(0)]
        public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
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
}
