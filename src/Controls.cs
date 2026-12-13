// Small dark dropdown: a button that opens a list of items (optionally with a colour swatch and a tick).
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace GhostCoach
{
    public class DropItem
    {
        public string Text, Sub;
        public Brush Swatch;
        public bool Checked;
        public Action OnPick;
    }

    public class Dropdown : Button
    {
        readonly Popup _pop = new Popup { StaysOpen = false, Placement = PlacementMode.Bottom, AllowsTransparency = true };
        readonly StackPanel _items = new StackPanel();
        public Func<List<DropItem>> Items = () => new List<DropItem>();
        public bool KeepOpen;     // multi-select lists stay open after a click

        static Brush B(byte r, byte g, byte b) { var x = new SolidColorBrush(Color.FromRgb(r, g, b)); x.Freeze(); return x; }

        public Dropdown(string text)
        {
            Content = text + "  ▾";
            // a subclass doesn't pick up the app's Button style automatically
            var st = Application.Current != null ? Application.Current.TryFindResource(typeof(Button)) as Style : null;
            if (st != null) Style = st;
            _pop.PlacementTarget = this;
            _pop.Child = new Border
            {
                Background = B(28, 32, 40), BorderBrush = B(52, 58, 70), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8),
                Padding = new Thickness(6), MinWidth = 320,
                Child = new ScrollViewer { MaxHeight = 460, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _items }
            };
            Click += (s, e) => { Fill(); _pop.IsOpen = true; };
        }

        void Fill()
        {
            _items.Children.Clear();
            var list = Items();
            if (list.Count == 0) _items.Children.Add(new TextBlock { Text = "Nothing here yet", Foreground = B(154, 163, 175), Margin = new Thickness(10, 6, 10, 6) });
            foreach (var it in list)
            {
                var row = new DockPanel();
                var tick = new TextBlock { Text = it.Checked ? "✓" : "", Width = 18, FontWeight = FontWeights.Bold, Foreground = B(79, 140, 255), VerticalAlignment = VerticalAlignment.Center };
                DockPanel.SetDock(tick, Dock.Left);
                row.Children.Add(tick);
                if (it.Swatch != null)
                {
                    var sw = new Border { Width = 14, Height = 4, CornerRadius = new CornerRadius(2), Background = it.Swatch, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
                    DockPanel.SetDock(sw, Dock.Left);
                    row.Children.Add(sw);
                }
                var txt = new StackPanel();
                txt.Children.Add(new TextBlock { Text = it.Text, FontWeight = FontWeights.SemiBold });
                if (!string.IsNullOrEmpty(it.Sub)) txt.Children.Add(new TextBlock { Text = it.Sub, Foreground = B(154, 163, 175), FontSize = 11.5 });
                row.Children.Add(txt);
                var b = new Border { Child = row, Padding = new Thickness(8, 6, 10, 6), CornerRadius = new CornerRadius(6), Background = Brushes.Transparent, Cursor = Cursors.Hand };
                var item = it;
                b.MouseEnter += (s, e) => b.Background = B(38, 44, 56);
                b.MouseLeave += (s, e) => b.Background = Brushes.Transparent;
                b.MouseLeftButtonUp += (s, e) =>
                {
                    if (item.OnPick != null) item.OnPick();
                    if (KeepOpen) Fill(); else _pop.IsOpen = false;
                };
                _items.Children.Add(b);
            }
        }
    }
}
