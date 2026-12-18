using System.Diagnostics;
using System.Runtime.InteropServices;

namespace RemotePc.Agent.Services;

public enum MediaAction
{
    VolumeUp,
    VolumeDown,
    VolumeMute,
    PlayPause,
    NextTrack,
    PreviousTrack,
    Stop,
    BrightnessUp,
    BrightnessDown
}

public interface IMediaController
{
    ActionResult Execute(MediaAction action);
}

public sealed class MediaControlService : IMediaController
{
    private const int InputKeyboard = 1;
    private const uint KeyEventKeyUp = 0x0002;

    private const ushort VkVolumeMute = 0xAD;
    private const ushort VkVolumeDown = 0xAE;
    private const ushort VkVolumeUp = 0xAF;
    private const ushort VkMediaNextTrack = 0xB0;
    private const ushort VkMediaPrevTrack = 0xB1;
    private const ushort VkMediaStop = 0xB2;
    private const ushort VkMediaPlayPause = 0xB3;

    public ActionResult Execute(MediaAction action)
    {
        return action switch
        {
            MediaAction.VolumeUp => SendVirtualKey(VkVolumeUp, "Volume up"),
            MediaAction.VolumeDown => SendVirtualKey(VkVolumeDown, "Volume down"),
            MediaAction.VolumeMute => SendVirtualKey(VkVolumeMute, "Volume mute toggled"),
            MediaAction.PlayPause => SendVirtualKey(VkMediaPlayPause, "Play/Pause toggled"),
            MediaAction.NextTrack => SendVirtualKey(VkMediaNextTrack, "Next track"),
            MediaAction.PreviousTrack => SendVirtualKey(VkMediaPrevTrack, "Previous track"),
            MediaAction.Stop => SendVirtualKey(VkMediaStop, "Media stopped"),
            MediaAction.BrightnessUp => AdjustBrightness(+10),
            MediaAction.BrightnessDown => AdjustBrightness(-10),
            _ => new ActionResult(false, "Unsupported media action.")
        };
    }

    private static ActionResult SendVirtualKey(ushort vk, string label)
    {
        var inputs = new[]
        {
            new INPUT
            {
                type = InputKeyboard,
                U = new InputUnion
                {
                    ki = new KEYBDINPUT { wVk = vk, dwFlags = 0 }
                }
            },
            new INPUT
            {
                type = InputKeyboard,
                U = new InputUnion
                {
                    ki = new KEYBDINPUT { wVk = vk, dwFlags = KeyEventKeyUp }
                }
            }
        };

        var sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
        return sent == inputs.Length
            ? new ActionResult(true, label)
            : new ActionResult(false, $"Failed to send {label}.");
    }

    private static ActionResult AdjustBrightness(int delta)
    {
        try
        {
            var script =
                $"$m = Get-CimInstance -Namespace root/WMI -ClassName WmiMonitorBrightnessMethods -ErrorAction Stop; " +
                $"$c = (Get-CimInstance -Namespace root/WMI -ClassName WmiMonitorBrightness -ErrorAction Stop).CurrentBrightness; " +
                $"$next = [Math]::Max(0, [Math]::Min(100, $c + ({delta}))); " +
                $"$m.WmiSetBrightness(1, $next) | Out-Null; " +
                $"Write-Output $next";

            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -NonInteractive -WindowStyle Hidden -Command \"{script}\"",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            });

            if (process is null)
            {
                return new ActionResult(false, "Could not start brightness adjustment.");
            }

            if (!process.WaitForExit(3000))
            {
                process.Kill(entireProcessTree: true);
                return new ActionResult(false, "Brightness adjustment timed out.");
            }

            if (process.ExitCode != 0)
            {
                return new ActionResult(false, "Display brightness control is not supported on this monitor.");
            }

            var level = process.StandardOutput.ReadToEnd().Trim();
            return new ActionResult(true, $"Brightness set to {level}%.");
        }
        catch (Exception ex)
        {
            return new ActionResult(false, $"Brightness adjustment failed: {ex.Message}");
        }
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
