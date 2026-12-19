using System;
using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace TaskbarLyrics
{
    sealed class VerticalLyrics : Canvas
    {
        readonly TextBlock current = new TextBlock {
            FontSize = 13, FontWeight = FontWeights.Medium, TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap, LineHeight = 17, LineStackingStrategy = LineStackingStrategy.BlockLineHeight
        };
        readonly TranslateTransform shift = new TranslateTransform();
        string currentText;

        public VerticalLyrics()
        {
            ClipToBounds = true;
            Margin = new Thickness(2, 0, 2, 0);
            current.RenderTransform = shift;
            Children.Add(current);
            SizeChanged += delegate { UpdateScroll(); };
            IsVisibleChanged += delegate { UpdateScroll(); };
        }

        public void Render(string value)
        {
            if (currentText == value) return;
            currentText = value;
            current.Text = FormatColumn(value);
            UpdateScroll();
        }

        // Break between upright CJK characters. Let WPF wrap other text by word.
        internal static string FormatColumn(string text)
        {
            var output = new StringBuilder();
            var elements = StringInfo.GetTextElementEnumerator(text ?? "");
            bool previousUpright = false;
            while (elements.MoveNext())
            {
                string element = elements.GetTextElement();
                int code = Char.IsSurrogatePair(element, 0) ? Char.ConvertToUtf32(element, 0) : element[0];
                bool upright = (code >= 0x2E80 && code <= 0xA4CF) ||
                    (code >= 0xAC00 && code <= 0xD7AF) || (code >= 0xF900 && code <= 0xFAFF) ||
                    (code >= 0xFF01 && code <= 0xFF60) || code >= 0x1F000;
                if (Char.IsWhiteSpace(element, 0))
                {
                    if (!previousUpright && output.Length > 0 && output[output.Length - 1] != ' ') output.Append(' ');
                    continue;
                }
                if (output.Length > 0 && (upright || previousUpright))
                {
                    if (output[output.Length - 1] == ' ') output.Length--;
                    output.Append('\n');
                }
                output.Append(element);
                previousUpright = upright;
            }
            return output.ToString();
        }

        void UpdateScroll()
        {
            current.Width = ActualWidth;
            current.Measure(new Size(ActualWidth, Double.PositiveInfinity));
            TaskbarWindow.Scroll(shift, TranslateTransform.YProperty, IsVisible, ActualHeight, current.DesiredSize.Height);
        }
    }
}
