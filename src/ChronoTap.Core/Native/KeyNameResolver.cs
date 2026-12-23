using System.Text;
using ChronoTap.Core.Models;

namespace ChronoTap.Core.Native;

public readonly record struct KeyOption(ushort VirtualKey, string DisplayName, bool IsExtended = false);

public static class KeyNameResolver
{
    private static readonly Dictionary<ushort, string> FriendlyNames = new()
    {
        [0x08] = "Backspace",
        [0x09] = "Tab",
        [0x0D] = "Enter",
        [0x10] = "Shift",
        [0x11] = "Ctrl",
        [0x12] = "Alt",
        [0x13] = "Pause",
        [0x14] = "CapsLock",
        [0x1B] = "Esc",
        [0x20] = "Space",
        [0x21] = "PageUp",
        [0x22] = "PageDown",
        [0x23] = "End",
        [0x24] = "Home",
        [0x25] = "Left",
        [0x26] = "Up",
        [0x27] = "Right",
        [0x28] = "Down",
        [0x2C] = "PrintScreen",
        [0x2D] = "Insert",
        [0x2E] = "Delete",
        [0x5B] = "Left Win",
        [0x5C] = "Right Win",
        [0x5D] = "Apps/Menu",
        [0x90] = "NumLock",
        [0x91] = "ScrollLock",
        [0xA0] = "Left Shift",
        [0xA1] = "Right Shift",
        [0xA2] = "Left Ctrl",
        [0xA3] = "Right Ctrl",
        [0xA4] = "Left Alt",
        [0xA5] = "Right Alt",
        [0xBA] = ";",
        [0xBB] = "=",
        [0xBC] = ",",
        [0xBD] = "-",
        [0xBE] = ".",
        [0xBF] = "/",
        [0xC0] = "`",
        [0xDB] = "[",
        [0xDC] = "\\",
        [0xDD] = "]",
        [0xDE] = "'"
    };

    public static string GetKeyName(ushort virtualKey, ushort scanCode = 0, bool isExtended = false)
    {
        if (virtualKey is >= 0x30 and <= 0x39)
        {
            return ((char)virtualKey).ToString();
        }

        if (virtualKey is >= 0x41 and <= 0x5A)
        {
            return ((char)virtualKey).ToString();
        }

        if (virtualKey is >= 0x70 and <= 0x87)
        {
            return $"F{virtualKey - 0x6F}";
        }

        if (virtualKey is >= 0x60 and <= 0x69)
        {
            return $"Num{virtualKey - 0x60}";
        }

        if (FriendlyNames.TryGetValue(virtualKey, out var friendly))
        {
            return friendly;
        }

        var effectiveScan = scanCode != 0 ? scanCode : Win32Interop.MapVirtualKeyW(virtualKey, Win32Interop.MAPVK_VK_TO_VSC);
        if (effectiveScan != 0)
        {
            var lParam = (int)(effectiveScan << 16);
            if (isExtended)
            {
                lParam |= 1 << 24;
            }

            var sb = new StringBuilder(64);
            if (Win32Interop.GetKeyNameTextW(lParam, sb, sb.Capacity) > 0)
            {
                return sb.ToString();
            }
        }

        return $"VK_0x{virtualKey:X2}";
    }

    public static string FormatHotkey(HotkeyBinding? binding)
    {
        if (binding is null || binding.VirtualKey == 0)
        {
            return "未设置";
        }

        var parts = new List<string>(4);
        if (binding.Modifiers.HasFlag(HotkeyModifiers.Control)) parts.Add("Ctrl");
        if (binding.Modifiers.HasFlag(HotkeyModifiers.Alt)) parts.Add("Alt");
        if (binding.Modifiers.HasFlag(HotkeyModifiers.Shift)) parts.Add("Shift");
        if (binding.Modifiers.HasFlag(HotkeyModifiers.Win)) parts.Add("Win");
        parts.Add(GetKeyName(binding.VirtualKey));
        return string.Join(" + ", parts);
    }

    public static bool IsModifierVirtualKey(ushort vk) =>
        vk is 0x10 or 0x11 or 0x12 or 0x5B or 0x5C or 0xA0 or 0xA1 or 0xA2 or 0xA3 or 0xA4 or 0xA5;

    public static bool IsExtendedVirtualKey(ushort vk) =>
        vk is 0x21 or 0x22 or 0x23 or 0x24 or 0x25 or 0x26 or 0x27 or 0x28 or 0x2D or 0x2E or 0x5B or 0x5C or 0xA3 or 0xA5;

    public static IReadOnlyList<KeyOption> CommonKeys { get; } = BuildCommonKeys();

    private static IReadOnlyList<KeyOption> BuildCommonKeys()
    {
        var list = new List<KeyOption>
        {
            new(0x0D, "Enter"),
            new(0x20, "Space"),
            new(0x09, "Tab"),
            new(0x1B, "Esc"),
            new(0x08, "Backspace"),
            new(0x2E, "Delete", true),
            new(0x2D, "Insert", true),
            new(0x24, "Home", true),
            new(0x23, "End", true),
            new(0x21, "PageUp", true),
            new(0x22, "PageDown", true),
            new(0x26, "Up", true),
            new(0x28, "Down", true),
            new(0x25, "Left", true),
            new(0x27, "Right", true),
            new(0xA2, "Left Ctrl"),
            new(0xA0, "Left Shift"),
            new(0xA4, "Left Alt"),
            new(0x5B, "Left Win", true)
        };

        for (ushort vk = 0x70; vk <= 0x7B; vk++)
        {
            list.Add(new KeyOption(vk, $"F{vk - 0x6F}"));
        }

        for (ushort vk = 0x41; vk <= 0x5A; vk++)
        {
            list.Add(new KeyOption(vk, ((char)vk).ToString()));
        }

        for (ushort vk = 0x30; vk <= 0x39; vk++)
        {
            list.Add(new KeyOption(vk, ((char)vk).ToString()));
        }

        return list;
    }
}
