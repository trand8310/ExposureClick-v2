using System;
using System.Windows.Controls;

namespace MainClient.Views
{
    internal static class UiLogText
    {
        // 控制 UI 文本长度；达到上限后批量移除旧内容，减少频繁重绘。
        public static void Append(TextBox box, string text, int maxChars, bool autoScroll = true)
        {
            if (string.IsNullOrEmpty(text)) return;
            if (text.Length > maxChars) text = text.Substring(text.Length - maxChars);
            if ((long)box.Text.Length + text.Length > maxChars)
            {
                var target = Math.Max(0, maxChars * 3 / 4 - text.Length);
                var remove = Math.Max(0, box.Text.Length - target);
                if (remove > 0) { box.Select(0, remove); box.SelectedText = string.Empty; }
            }
            box.AppendText(text);
            if (autoScroll) box.ScrollToEnd();
        }
    }
}
