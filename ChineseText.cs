using System;
using System.Runtime.InteropServices;
using System.Text;

namespace Heylily
{
    internal static class ChineseText
    {
        const uint Simplify = 0x02000000;

        internal static string Simplified(string text)
        {
            if (String.IsNullOrEmpty(text)) return text;
            int size = LCMapStringEx("zh-CN", Simplify, text, text.Length, null, 0, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            if (size <= 0) return text;
            var result = new StringBuilder(size + 1);
            int written = LCMapStringEx("zh-CN", Simplify, text, text.Length, result, result.Capacity, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            return written > 0 && result.Length >= written ? result.ToString(0, written) : text;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern int LCMapStringEx(string locale, uint flags, string source, int sourceLength, StringBuilder output, int outputLength, IntPtr version, IntPtr reserved, IntPtr sortHandle);
    }
}
