using System;
using System.Collections.Specialized;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace SolidEdgeMcp.Chat.Views
{
    /// <summary>Texto da IA num TextBlock: só **negrito** e `código`. Nada vira link nem imagem.</summary>
    public static class Markup
    {
        public static readonly DependencyProperty TextProperty = DependencyProperty.RegisterAttached("Text", typeof(string), typeof(Markup), new PropertyMetadata("", Changed));
        public static void SetText(DependencyObject o, string v) => o.SetValue(TextProperty, v);
        public static string GetText(DependencyObject o) => (string)o.GetValue(TextProperty);

        private static void Changed(DependencyObject o, DependencyPropertyChangedEventArgs e)
        {
            if (o is not TextBlock t) return;
            t.Inlines.Clear();
            foreach (var part in Regex.Split((string)e.NewValue ?? "", @"(\*\*[^*\n]+\*\*|`[^`\n]+`)"))
                if (part.Length > 4 && part.StartsWith("**", StringComparison.Ordinal) && part.EndsWith("**", StringComparison.Ordinal)) t.Inlines.Add(new Bold(new Run(part.Substring(2, part.Length - 4))));
                else if (part.Length > 2 && part[0] == '`' && part[part.Length - 1] == '`') t.Inlines.Add(new Run(part.Substring(1, part.Length - 2)) { FontFamily = new FontFamily("Consolas") });
                else if (part.Length > 0) t.Inlines.Add(new Run(part));
        }
    }

    /// <summary>Acompanha o fim da conversa, a menos que o usuário tenha rolado para cima.</summary>
    public static class FollowEnd
    {
        public static readonly DependencyProperty OnProperty = DependencyProperty.RegisterAttached("On", typeof(bool), typeof(FollowEnd), new PropertyMetadata(false, Changed));
        public static void SetOn(DependencyObject o, bool v) => o.SetValue(OnProperty, v);
        public static bool GetOn(DependencyObject o) => (bool)o.GetValue(OnProperty);

        private static void Changed(DependencyObject o, DependencyPropertyChangedEventArgs e)
        {
            if (o is ScrollViewer s && (bool)e.NewValue)
                s.ScrollChanged += (_, a) => { if (a.ExtentHeightChange != 0 && a.VerticalOffset >= a.ExtentHeight - a.ExtentHeightChange - a.ViewportHeight + a.ViewportHeightChange - 40) s.ScrollToEnd(); };
        }
    }
}
