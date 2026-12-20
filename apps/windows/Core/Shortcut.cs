namespace Automaatkorrektor.Core;

[Flags]
public enum ShortcutModifiers
{
    None = 0,
    Alt = 1,
    Ctrl = 2,
    Shift = 4,
}

/// <summary>A global shortcut that does not steal ordinary typing or common commands.</summary>
public sealed record Shortcut
{
    public static readonly Shortcut Default = Parse("Ctrl+Shift+F9");

    private Shortcut(ShortcutModifiers modifiers, int virtualKey, string keyName)
    {
        Modifiers = modifiers;
        VirtualKey = virtualKey;
        KeyName = keyName;
    }

    public ShortcutModifiers Modifiers { get; }
    public int VirtualKey { get; }
    public string KeyName { get; }

    public static Shortcut Parse(string value) =>
        TryParse(value, out var shortcut) ? shortcut! : throw new FormatException("Unsupported shortcut.");

    public static bool TryParse(string? value, out Shortcut? shortcut)
    {
        shortcut = null;
        var parts = (value ?? string.Empty).Split('+');
        var modifiers = ShortcutModifiers.None;
        foreach (var part in parts[..^1])
        {
            ShortcutModifiers modifier = part switch
            {
                "Ctrl" => ShortcutModifiers.Ctrl,
                "Alt" => ShortcutModifiers.Alt,
                "Shift" => ShortcutModifiers.Shift,
                _ => ShortcutModifiers.None,
            };
            if (modifier == ShortcutModifiers.None)
            {
                return false;
            }

            modifiers |= modifier;
        }

        return VirtualKeyFor(parts[^1]) is { } key && TryCreate(modifiers, key, out shortcut);
    }

    public static bool TryCreate(ShortcutModifiers modifiers, int virtualKey, out Shortcut? shortcut)
    {
        shortcut = null;
        var hasCtrl = modifiers.HasFlag(ShortcutModifiers.Ctrl);
        var hasAlt = modifiers.HasFlag(ShortcutModifiers.Alt);
        if (!hasCtrl && !hasAlt)
        {
            return false;
        }

        string name;
        if (virtualKey is >= 0x70 and <= 0x7A) // F1–F11; Windows reserves F12 for debuggers.
        {
            name = $"F{virtualKey - 0x6F}";
            if (name == "F4")
            {
                return false; // Alt+F4 and Ctrl+F4 close windows.
            }
        }
        else if (virtualKey is (>= 'A' and <= 'Z') or (>= '0' and <= '9'))
        {
            name = ((char)virtualKey).ToString();

            // Ctrl+Alt is AltGr, which types characters such as € on the Estonian layout.
            // Ctrl or Alt alone would take over commands such as copy.
            if ((hasCtrl && hasAlt) || !modifiers.HasFlag(ShortcutModifiers.Shift))
            {
                return false;
            }
        }
        else
        {
            return false;
        }

        shortcut = new Shortcut(modifiers, virtualKey, name);
        return true;
    }

    public override string ToString() => string.Join('+', Parts());

    public string Display => string.Join(" + ", Parts());

    private IEnumerable<string> Parts()
    {
        if (Modifiers.HasFlag(ShortcutModifiers.Ctrl)) yield return "Ctrl";
        if (Modifiers.HasFlag(ShortcutModifiers.Alt)) yield return "Alt";
        if (Modifiers.HasFlag(ShortcutModifiers.Shift)) yield return "Shift";
        yield return KeyName;
    }

    private static int? VirtualKeyFor(string name)
    {
        if (name.Length == 1 && (char.IsAsciiLetterUpper(name[0]) || char.IsAsciiDigit(name[0])))
        {
            return name[0];
        }

        return name.StartsWith('F') && int.TryParse(name.AsSpan(1), out var number) && number is >= 1 and <= 11
            ? 0x6F + number
            : null;
    }
}
