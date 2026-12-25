using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Fast.Look;

namespace Fast.Probe;

internal enum Mark { Waiting, Good, Unclear, Bad }

/// <summary>One of the five questions: what to do on the left, what came of it below.</summary>
internal sealed class Row : Border
{
    private static readonly Palette Look = Palette.Light;
    private readonly TextBlock _result;
    private readonly Border _bar;
    private readonly string _title;

    public Row(int number, string title, string help, params Control[] tools)
    {
        _title = $"{number} {title}";
        _result = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 15, FontWeight = FontWeight.SemiBold };
        _bar = new Border { Width = 6, CornerRadius = new CornerRadius(3) };
        var words = new StackPanel { Spacing = Shared.Gap, Margin = new Thickness(12, 0, 0, 0) };
        words.Children.Add(new TextBlock { Text = _title, FontSize = Shared.Title, FontWeight = FontWeight.SemiBold, Foreground = Brush(Look.Ink) });
        words.Children.Add(new TextBlock { Text = help, TextWrapping = TextWrapping.Wrap, Foreground = Brush(Look.Muted) });
        if (tools.Length > 0)
        {
            var line = new WrapPanel { ItemSpacing = 8, LineSpacing = 8, Margin = new Thickness(0, 4) };
            line.Children.AddRange(tools);
            words.Children.Add(line);
        }
        words.Children.Add(_result);
        var both = new DockPanel();
        DockPanel.SetDock(_bar, Dock.Left);
        both.Children.AddRange([_bar, words]);
        Child = both;
        (Background, BorderBrush, BorderThickness) = (Brush(Look.Pane), Brush(Look.Line), new Thickness(1));
        (CornerRadius, Padding) = (new CornerRadius(Shared.Corner), new Thickness(12, 10));
        Say(Mark.Waiting, "尚未測試");
    }

    public string Report => $"{_title}：{_result.Text}";

    public bool IsWaiting { get; private set; }

    public void Say(Mark mark, string text)
    {
        IsWaiting = mark == Mark.Waiting;
        var color = Brush(mark switch { Mark.Good => Look.Good, Mark.Unclear => Look.Warning, Mark.Bad => Look.Problem, _ => Look.Muted });
        // The sign says the same as the color.
        _result.Text = mark switch { Mark.Good => "✓ ", Mark.Unclear => "！", Mark.Bad => "✕ ", _ => "… " } + text;
        (_result.Foreground, _bar.Background) = (color, color);
    }

    public static Button Tool(string text, Action press)
    {
        var button = new Button { Content = text, MinHeight = Shared.Control, VerticalContentAlignment = VerticalAlignment.Center };
        button.Click += (_, _) => press();
        return button;
    }

    public static IBrush Brush(uint color) => new ImmutableSolidColorBrush(0xFF000000 | color);
}
