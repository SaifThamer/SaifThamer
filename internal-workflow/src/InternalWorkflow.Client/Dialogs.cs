using System.Windows;
using System.Windows.Controls;
using InternalWorkflow.Client.Core;
using Microsoft.Win32;

namespace InternalWorkflow.Client;

public enum FieldKind { Text, Multiline, Password, Choice, MultiChoice, Date, Check, Info, Files }
public sealed class Field(string key, string label, FieldKind kind = FieldKind.Text)
{
    public string Key { get; } = key;
    public string Label { get; } = label;
    public FieldKind Kind { get; } = kind;
    public object? Value { get; init; }
    public bool Required { get; init; }
    /// <summary>Not needed most of the time, so it is folded under "more options".</summary>
    public bool Extra { get; init; }
    public Option[] Options { get; init; } = [];
    /// <summary>Recomputes the choices when another field changes, e.g. the sections of the chosen department.</summary>
    public (string Key, Func<object?, Option[]> Options)? DependsOn { get; init; }
}

public sealed class FormValues(Dictionary<string, Func<object?>> read)
{
    public object? Raw(string key) => read[key]();
    public string Text(string key) => (string?)Raw(key) ?? "";
    public string? Optional(string key) => Text(key).Trim() is { Length: > 0 } s ? s : null;
    public Guid? Id(string key) => (Guid?)Raw(key);
    public Guid[] Ids(string key) => ((IEnumerable<object?>)Raw(key)!).OfType<Guid>().ToArray();
    public bool Check(string key) => (bool)Raw(key)!;
    /// <summary>A due day ends when the day does, in local time.</summary>
    public DateTime? DueDate(string key) => Raw(key) is DateTime d ? d.Date.AddDays(1).AddSeconds(-1).ToUniversalTime() : null;
}

public interface IDialogs
{
    bool Confirm(string text, string? title = null, bool danger = false);
    void Info(string text);
    void Error(string text);
    /// <summary>Shows a form. It closes only after <paramref name="submit"/> succeeds, so nothing typed is lost when the server is away.</summary>
    bool Form(string title, IReadOnlyList<Field> fields, Func<FormValues, Task> submit, string? okText = null, bool danger = false);
    bool Compose(ComposeViewModel model);
    string[] PickFiles(bool multiple, string? pattern = null);
    string? SaveFile(string name);
}

public sealed class Dialogs : IDialogs
{
    static Window? Owner => Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? Application.Current.Windows.OfType<Window>().LastOrDefault(w => w.IsVisible);

    /// <summary>Set on the content and not on the window itself, which would make Windows mirror its whole surface.</summary>
    public static FlowDirection Direction => L.Arabic ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

    static Window Create(string title, FrameworkElement content, double width)
    {
        content.FlowDirection = Direction;
        var w = new Window
        {
            Title = title, Content = content, Width = width, SizeToContent = SizeToContent.Height, MaxHeight = SystemParameters.WorkArea.Height * 0.92, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false,
            Owner = Owner, WindowStartupLocation = Owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner, Style = (Style)Application.Current.Resources["AppWindow"], Background = System.Windows.Media.Brushes.White
        };
        // A form that grows when its extra options open must not push its buttons off the screen.
        w.SizeChanged += (_, _) => { var area = SystemParameters.WorkArea; if (w.Top + w.ActualHeight > area.Bottom) w.Top = Math.Max(area.Top, area.Bottom - w.ActualHeight); };
        return w;
    }
    static Style Style(string key) => (Style)Application.Current.Resources[key];

    static bool Message(string text, string title, string ok, string? cancel, string okStyle)
    {
        var body = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 14, LineHeight = 23 };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 22, 0, 0) };
        var panel = new StackPanel { Margin = new(24) };
        panel.Children.Add(body); panel.Children.Add(buttons);
        var w = Create(title, new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, 460);
        if (cancel is not null) buttons.Children.Add(new Button { Content = cancel, IsCancel = true, Style = Style("SecondaryButton"), Margin = new(0, 0, 8, 0) });
        var yes = new Button { Content = ok, IsDefault = true, IsCancel = cancel is null, Style = Style(okStyle), MinWidth = 90 };
        yes.Click += (_, _) => w.DialogResult = true;
        buttons.Children.Add(yes);
        return w.ShowDialog() == true;
    }

    public bool Confirm(string text, string? title = null, bool danger = false) => Message(text, title ?? L.T("app"), L.T("yes"), L.T("no"), danger ? "DangerButton" : "PrimaryButton");
    public void Info(string text) => Message(text, L.T("app"), L.T("ok"), null, "PrimaryButton");
    public void Error(string text) => Message(text, L.T("app"), L.T("ok"), null, "PrimaryButton");

    public bool Form(string title, IReadOnlyList<Field> fields, Func<FormValues, Task> submit, string? okText = null, bool danger = false)
    {
        var panel = new StackPanel { Margin = new(24, 20, 24, 20) };
        var read = new Dictionary<string, Func<object?>>();
        var changed = new Dictionary<string, Action<Action<object?>>>();
        var extras = new StackPanel { Visibility = Visibility.Collapsed, Margin = new(0, 8, 0, 0) };
        foreach (var f in fields)
        {
            var place = f.Extra ? extras : panel;
            if (f.Kind is not FieldKind.Check and not FieldKind.Info) place.Children.Add(new TextBlock { Text = f.Label + (f.Required ? " *" : ""), Style = Style("FieldLabel") });
            FrameworkElement input;
            switch (f.Kind)
            {
                case FieldKind.Info: input = new TextBlock { Text = f.Label, TextWrapping = TextWrapping.Wrap, Style = Style("Muted") }; read[f.Key] = () => null; break;
                case FieldKind.Password: var pw = new PasswordBox(); input = pw; read[f.Key] = () => pw.Password; break;
                case FieldKind.Date: var date = new DatePicker { SelectedDate = (DateTime?)f.Value }; input = date; read[f.Key] = () => date.SelectedDate; break;
                case FieldKind.Check: var check = new CheckBox { Content = f.Label, IsChecked = (bool?)f.Value ?? false }; input = check; read[f.Key] = () => check.IsChecked == true; break;
                case FieldKind.Files:
                    string[] picked = [];
                    var names = new TextBlock { Style = Style("Muted"), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new(12, 0, 0, 0), Text = L.T("t.attach.none") };
                    var pick = new Button { Content = L.T("t.attach.pick"), Style = Style("SecondaryButton") };
                    pick.Click += (_, _) => { if (PickFiles(true) is { Length: > 0 } chosen) { picked = [.. picked.Union(chosen)]; names.Text = string.Join(L.Arabic ? "، " : ", ", picked.Select(System.IO.Path.GetFileName)); } };
                    DockPanel.SetDock(pick, Dock.Left);
                    input = new DockPanel { Children = { pick, names } }; read[f.Key] = () => picked; break;
                case FieldKind.Choice:
                    var combo = new ComboBox { ItemsSource = f.Options, SelectedItem = f.Options.FirstOrDefault(o => Equals(o.Value, f.Value)) ?? (f.Required ? null : f.Options.FirstOrDefault()) };
                    input = combo; read[f.Key] = () => (combo.SelectedItem as Option)?.Value;
                    changed[f.Key] = handler => combo.SelectionChanged += (_, _) => handler((combo.SelectedItem as Option)?.Value);
                    if (f.DependsOn is { } d) changed[d.Key](v => { var o = d.Options(v); combo.ItemsSource = o; combo.SelectedItem = f.Required ? null : o.FirstOrDefault(); });
                    break;
                case FieldKind.MultiChoice:
                    var selected = ((IEnumerable<object?>?)f.Value)?.ToHashSet() ?? [];
                    var boxes = f.Options.Select(o => new CheckBox { Content = o.Text, Tag = o.Value, IsChecked = selected.Contains(o.Value), Margin = new(8, 5, 8, 5) }).ToList();
                    var list = new StackPanel(); boxes.ForEach(b => list.Children.Add(b));
                    input = new Border { Style = Style("InputFrame"), Child = new ScrollViewer { MaxHeight = 210, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = list } };
                    read[f.Key] = () => boxes.Where(b => b.IsChecked == true).Select(b => b.Tag).ToList(); break;
                default:
                    var text = new TextBox { Text = f.Value?.ToString() ?? "" };
                    if (f.Kind == FieldKind.Multiline) { text.AcceptsReturn = true; text.TextWrapping = TextWrapping.Wrap; text.Height = 90; text.VerticalContentAlignment = VerticalAlignment.Top; text.VerticalScrollBarVisibility = ScrollBarVisibility.Auto; }
                    input = text; read[f.Key] = () => text.Text; break;
            }
            input.Margin = new(0, 0, 0, 12);
            System.Windows.Automation.AutomationProperties.SetName(input, f.Label); // for screen readers
            place.Children.Add(input);
        }
        if (extras.Children.Count > 0)
        {
            var more = new Button { Content = L.T("more.options"), Style = Style("LinkButton"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new(-7, 0, 0, 0) };
            more.Click += (_, _) => { var open = extras.Visibility != Visibility.Visible; extras.Visibility = open ? Visibility.Visible : Visibility.Collapsed; more.Content = L.T(open ? "fewer.options" : "more.options"); };
            panel.Children.Add(more); panel.Children.Add(extras);
        }
        var problem = new TextBlock { Style = Style("ErrorText"), Visibility = Visibility.Collapsed };
        var ok = new Button { Content = okText ?? L.T("save"), IsDefault = fields.All(f => f.Kind != FieldKind.Multiline || f.Extra), Style = Style(danger ? "DangerButton" : "PrimaryButton"), MinWidth = 100 };
        var cancel = new Button { Content = L.T("cancel"), IsCancel = true, Style = Style("SecondaryButton"), Margin = new(0, 0, 8, 0) };
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, ok } };
        var dock = new DockPanel();
        var footer = new Border { Child = row, Padding = new(24, 14, 24, 14), Background = (System.Windows.Media.Brush)Application.Current.Resources["Canvas"], BorderBrush = (System.Windows.Media.Brush)Application.Current.Resources["Line"], BorderThickness = new(0, 1, 0, 0) };
        DockPanel.SetDock(footer, Dock.Bottom); dock.Children.Add(footer);
        DockPanel.SetDock(problem, Dock.Bottom); problem.Margin = new(24, 4, 24, 0); dock.Children.Add(problem);
        dock.Children.Add(new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var w = Create(title, dock, 520);
        w.Loaded += (_, _) => panel.MoveFocus(new System.Windows.Input.TraversalRequest(System.Windows.Input.FocusNavigationDirection.First));
        void Fail(string s) { problem.Text = s; problem.Visibility = Visibility.Visible; }
        ok.Click += async (_, _) =>
        {
            var missing = fields.FirstOrDefault(f => f.Required && read[f.Key]() is null or "" || f.Required && read[f.Key]() is string s && s.Trim() == "");
            if (missing is not null) { Fail(L.F("required", missing.Label)); return; }
            ok.IsEnabled = false; problem.Visibility = Visibility.Collapsed;
            try { await submit(new FormValues(read)); w.DialogResult = true; }
            catch (ApiException e) { Fail(L.Error(e)); }
            catch (FormProblem e) { Fail(e.Message); }
            finally { ok.IsEnabled = true; }
        };
        return w.ShowDialog() == true;
    }

    public bool Compose(ComposeViewModel model)
    {
        var w = Create(model.Title, new ContentControl { Content = model }, 900);
        w.ResizeMode = ResizeMode.CanResize; w.SizeToContent = SizeToContent.Manual; w.Height = Math.Min(540, w.MaxHeight);
        model.Finished += () => w.DialogResult = true;
        return w.ShowDialog() == true;
    }

    public string[] PickFiles(bool multiple, string? pattern = null) { var d = new OpenFileDialog { Multiselect = multiple, Filter = pattern is null ? "" : $"{pattern}|{pattern}" }; return d.ShowDialog(Owner) == true ? d.FileNames : []; }
    public string? SaveFile(string name)
    {
        var d = new SaveFileDialog { FileName = name, Filter = $"*{System.IO.Path.GetExtension(name)}|*{System.IO.Path.GetExtension(name)}|*.*|*.*" };
        return d.ShowDialog(Owner) == true ? d.FileName : null;
    }
}

/// <summary>A mistake in a form that is found before anything is sent.</summary>
public sealed class FormProblem(string message) : Exception(message);
