using System.Runtime.InteropServices;

namespace DesktopWidgets.Win32.System;

public static class ChineseTextMapper
{
    private const uint SimplifiedChinese = 0x02000000;
    private const uint TraditionalChinese = 0x04000000;

    public static string ToSimplified(string text) => Map(text, "zh-CN", SimplifiedChinese);

    public static string ToTraditional(string text) => Map(text, "zh-TW", TraditionalChinese);

    private static string Map(string text, string locale, uint flag)
    {
        if (text.Length == 0) return text;
        var size = LCMapStringEx(locale, flag, text, text.Length, null, 0, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        if (size <= 0) return text;
        var buffer = new char[size];
        var length = LCMapStringEx(locale, flag, text, text.Length, buffer, buffer.Length, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        return length > 0 ? new string(buffer, 0, length) : text;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int LCMapStringEx(string locale, uint flags, string source, int sourceLength,
        [Out] char[]? destination, int destinationLength, IntPtr version, IntPtr reserved, IntPtr sortHandle);
}
