using System;
using System.Linq;
using System.Text;

namespace Heylily
{
    internal static class ScreenWording
    {
        internal static string Normalize(string prompt)
        {
            const string variants = "這麼鈕兒哪裡螢錯當頁遊戲資訊個幫嗎識別讀開軟應該點會請";
            const string simplified = "这么钮儿哪里屏错当页游戏资讯个帮吗识别读开软应该点会请";
            var folded = new StringBuilder(prompt.Length);
            foreach (char value in prompt)
            {
                int index = variants.IndexOf(value);
                folded.Append(index < 0 ? value : simplified[index]);
            }
            return folded.ToString().Trim();
        }

        internal static bool AsksWhichApp(string normalized)
        {
            return new[] { "我在玩什么游戏", "我正在玩什么游戏", "我在用什么软件", "我正在用什么软件", "我打开了什么应用", "前台是什么应用" }.Any(normalized.Contains);
        }

        internal static string DescribeForeground(string question, string title)
        {
            if (!AsksWhichApp(Normalize(question))) return null;
            if (String.IsNullOrWhiteSpace(title) || title.Equals("Program Manager", StringComparison.OrdinalIgnoreCase)) return null;
            return "当前前台窗口的标题是「" + title.Trim() + "」。这是本机读到的窗口标题，画面里的内容需要视觉模型确认。";
        }
    }
}
