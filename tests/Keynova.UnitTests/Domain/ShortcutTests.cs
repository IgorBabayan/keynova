using Keynova.Domain.Input;

namespace Keynova.UnitTests.Domain;

[TestClass]
public sealed class ShortcutTests
{
    [TestMethod]
    [DataRow("Alt+Space", ShortcutModifiers.Alt, "Space")]
    [DataRow("alt + space", ShortcutModifiers.Alt, "Space")]
    [DataRow("Option+Space", ShortcutModifiers.Alt, "Space")]
    [DataRow("Ctrl+Alt+R", ShortcutModifiers.Control | ShortcutModifiers.Alt, "R")]
    [DataRow("control+shift+f5", ShortcutModifiers.Control | ShortcutModifiers.Shift, "F5")]
    [DataRow("Cmd+,", ShortcutModifiers.Meta, "Comma")]
    [DataRow("Win+Esc", ShortcutModifiers.Meta, "Escape")]
    [DataRow("Super+Return", ShortcutModifiers.Meta, "Enter")]
    [DataRow("Ctrl++", ShortcutModifiers.Control, "Plus")]
    [DataRow("Ctrl + +", ShortcutModifiers.Control, "Plus")]
    [DataRow("F12", ShortcutModifiers.None, "F12")]
    [DataRow("ctrl+alt+t", ShortcutModifiers.Control | ShortcutModifiers.Alt, "T")]
    public void Parse_NormalizesModifiersAndKey(string text, ShortcutModifiers modifiers, string key)
    {
        var shortcut = Shortcut.Parse(text);

        Assert.AreEqual(modifiers, shortcut.Modifiers);
        Assert.AreEqual(key, shortcut.Key);
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("   ")]
    [DataRow("Ctrl+")]
    [DataRow("Ctrl+Alt")]
    [DataRow("Ctrl+A+B")]
    [DataRow("Ctrl+Ctrl+A")]
    [DataRow("Ctrl+Banana")]
    [DataRow("+A")]
    [DataRow("F25")]
    public void TryParse_RejectsInvalidInput(string text)
    {
        Assert.IsFalse(Shortcut.TryParse(text, out _));
    }

    [TestMethod]
    public void EquivalentSpellings_AreEqual_SoDuplicatesCanBeDetected()
    {
        var shortcuts = new[] { "Ctrl+Alt+R", "alt+ctrl+r", "Control + Option + R" }.Select(Shortcut.Parse).ToList();

        Assert.HasCount(1, shortcuts.Distinct());
    }

    [TestMethod]
    public void ToString_IsCanonicalAndRoundTrips()
    {
        var shortcut = Shortcut.Parse("shift + meta + alt + ctrl + k");

        Assert.AreEqual("Ctrl+Alt+Shift+Meta+K", shortcut.ToString());
        Assert.AreEqual(shortcut, Shortcut.Parse(shortcut.ToString()));
    }

    [TestMethod]
    public void DisplayString_UsesPlatformLabels()
    {
        var shortcut = Shortcut.Parse("Ctrl+Alt+Meta+Space");

        Assert.AreEqual("Ctrl + Alt + Win + Space", shortcut.ToDisplayString(KeyLabelPlatform.Windows));
        Assert.AreEqual("Ctrl + Alt + Super + Space", shortcut.ToDisplayString(KeyLabelPlatform.Linux));
        Assert.AreEqual("⌃ ⌥ ⌘ Space", shortcut.ToDisplayString(KeyLabelPlatform.MacOS));
    }

    [TestMethod]
    public void DisplayParts_UseSymbolsForPunctuationAndArrows()
    {
        CollectionAssert.AreEqual(new[] { "Ctrl", "," }, Shortcut.Parse("Ctrl+,").ToDisplayParts(KeyLabelPlatform.Windows).ToArray());
        CollectionAssert.AreEqual(new[] { "↑" }, Shortcut.Parse("Up").ToDisplayParts(KeyLabelPlatform.Windows).ToArray());
        CollectionAssert.AreEqual(new[] { "⌘", "↩" }, Shortcut.Parse("Cmd+Enter").ToDisplayParts(KeyLabelPlatform.MacOS).ToArray());
    }

    [TestMethod]
    [DataRow("Alt+Space", true)]
    [DataRow("Ctrl+Alt+R", true)]
    [DataRow("F9", true)]
    [DataRow("Shift+F9", true)]
    [DataRow("A", false)]
    [DataRow("Space", false)]
    [DataRow("Shift+A", false)]
    public void IsValidGlobalShortcut_RequiresAModifierExceptForFunctionKeys(string text, bool expected)
    {
        Assert.AreEqual(expected, Shortcut.Parse(text).IsValidGlobalShortcut);
    }

    [TestMethod]
    public void Constructor_RejectsUnknownKeys()
    {
        Assert.ThrowsExactly<ArgumentException>(() => new Shortcut(ShortcutModifiers.Control, "NotAKey"));
    }
}

[TestClass]
public sealed class PathNamesTests
{
    [TestMethod]
    [DataRow(@"C:\Program Files\App\app.exe", "app.exe", "app")]
    [DataRow("/usr/bin/firefox", "firefox", "firefox")]
    [DataRow(@"C:\Mixed/dirs\tool.tar.gz", "tool.tar.gz", "tool.tar")]
    [DataRow(".hidden", ".hidden", ".hidden")]
    [DataRow("plain", "plain", "plain")]
    public void FileNames_AreExtractedForBothSeparators(string path, string name, string withoutExtension)
    {
        Assert.AreEqual(name, Keynova.Domain.Applications.PathNames.GetFileName(path));
        Assert.AreEqual(withoutExtension, Keynova.Domain.Applications.PathNames.GetFileNameWithoutExtension(path));
    }
}
