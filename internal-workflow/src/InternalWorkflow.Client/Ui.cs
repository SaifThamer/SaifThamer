using System.Collections;
using System.Collections.Specialized;
using System.Globalization;
using System.Runtime.InteropServices;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using InternalWorkflow.Contracts;
using InternalWorkflow.Shared;

namespace InternalWorkflow.Client;

public static class Format
{
    public static string Date(DateTime? utc) => utc is { } d ? Ltr(d.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)) : "";
    /// <summary>Keeps dates, paths and codes in their own order inside Arabic text.</summary>
    public static string Ltr(string s) => $"\u200E{s}\u200E";
    public static string Size(long bytes) => Ltr(bytes switch { < 1024 => $"{bytes} B", < 1 << 20 => $"{bytes / 1024.0:0.#} KB", < 1 << 30 => $"{bytes / 1048576.0:0.#} MB", _ => $"{bytes / 1073741824.0:0.##} GB" });
    public static string Value(object? v) => v switch
    {
        TransactionStatus s => Labels.Of(s, L.Arabic), WorkTaskStatus s => Labels.Of(s, L.Arabic), Priority p => Labels.Of(p, L.Arabic), DateTime d => Date(d), bool b => L.T(b ? "yes" : "no"), null => "", _ => v.ToString() ?? ""
    };
    public static string Tone(object? v) => v switch
    {
        TransactionStatus.Completed or TransactionStatus.Closed or WorkTaskStatus.Accepted => "Good",
        TransactionStatus.NeedsCompletion or WorkTaskStatus.Returned or WorkTaskStatus.Rejected or Priority.Urgent => "Bad",
        TransactionStatus.WaitingDepartment or WorkTaskStatus.Submitted or Priority.High => "Warn",
        TransactionStatus.Draft or TransactionStatus.Cancelled or WorkTaskStatus.Waiting or WorkTaskStatus.Cancelled or Priority.Low or Priority.Normal => "Quiet",
        _ => "Info"
    };
}

public sealed class TextConverter : IValueConverter
{
    public object Convert(object? value, Type t, object? parameter, CultureInfo c) => (parameter as string) switch
    {
        "day" => value is DateTime d ? Format.Ltr(d.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)) : "",
        "size" => Format.Size((long)(value ?? 0L)),
        "action" => Labels.Action((string)(value ?? ""), L.Arabic),
        "key" => L.T((string)(value ?? "")),
        "notification" => L.T("n." + value),
        _ => Format.Value(value)
    };
    public object ConvertBack(object? v, Type t, object? p, CultureInfo c) => Binding.DoNothing;
}

/// <summary>Pictures come from other people, so an unreadable one simply shows nothing.</summary>
public sealed class PhotoConverter : IValueConverter
{
    public object? Convert(object? value, Type t, object? parameter, CultureInfo c)
    {
        if (value is not byte[] { Length: > 0 } data) return null;
        try
        {
            var image = new BitmapImage();
            image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad; image.DecodePixelWidth = 160; image.StreamSource = new MemoryStream(data); image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception e) when (e is NotSupportedException or IOException or ArgumentException or OverflowException or System.Runtime.InteropServices.COMException) { return null; }
    }
    public object ConvertBack(object? v, Type t, object? p, CultureInfo c) => Binding.DoNothing;

    /// <summary>Cuts a square from the middle, turns it the way the camera was held and shrinks it to a small JPEG without the camera's data (place, time).</summary>
    public static byte[] Prepare(string path)
    {
        using var file = File.OpenRead(path);
        var frame = BitmapFrame.Create(file, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
        ushort turn = 0;
        try { turn = (frame.Metadata as BitmapMetadata)?.GetQuery("/app1/ifd/{ushort=274}") as ushort? ?? 0; } catch (Exception e) when (e is NotSupportedException or ArgumentException or InvalidOperationException) { }
        var side = Math.Min(frame.PixelWidth, frame.PixelHeight);
        BitmapSource image = new CroppedBitmap(frame, new((frame.PixelWidth - side) / 2, (frame.PixelHeight - side) / 2, side, side));
        var change = new TransformGroup { Children = { new ScaleTransform(160.0 / side, 160.0 / side), new RotateTransform(turn switch { 3 => 180, 6 => 90, 8 => 270, _ => 0 }) } };
        var encoder = new JpegBitmapEncoder { QualityLevel = 85, Frames = { BitmapFrame.Create(new FormatConvertedBitmap(new TransformedBitmap(image, change), PixelFormats.Bgr24, null, 0)) } };
        using var result = new MemoryStream();
        encoder.Save(result);
        return result.ToArray();
    }
}

/// <summary>The first letter of a name, shown while there is no picture.</summary>
public sealed class InitialConverter : IValueConverter
{
    public object Convert(object? value, Type t, object? parameter, CultureInfo c) => value is string { Length: > 0 } s ? StringInfo.GetNextTextElement(s) : "";
    public object ConvertBack(object? v, Type t, object? p, CultureInfo c) => Binding.DoNothing;
}

/// <summary>Parameter "fg" gives the text colour of a status chip, anything else its background.</summary>
public sealed class ToneConverter : IValueConverter
{
    public object Convert(object? value, Type t, object? parameter, CultureInfo c) => Application.Current.Resources[Format.Tone(value) + (parameter as string == "fg" ? "Ink" : "Fill")];
    public object ConvertBack(object? v, Type t, object? p, CultureInfo c) => Binding.DoNothing;
}

/// <summary>Visible when the value is true, non-null, non-empty or above zero. Parameter "not" inverts it.</summary>
public sealed class ShowConverter : IValueConverter
{
    public object Convert(object? value, Type t, object? parameter, CultureInfo c)
    {
        var on = value switch { bool b => b, null => false, string s => s.Length > 0, int n => n > 0, ICollection l => l.Count > 0, _ => true };
        return on != (parameter as string == "not") ? Visibility.Visible : Visibility.Collapsed;
    }
    public object ConvertBack(object? v, Type t, object? p, CultureInfo c) => Binding.DoNothing;
}

public static class Attached
{
    // A button that opens its own menu on a normal click.
    public static readonly DependencyProperty OpensMenuProperty = DependencyProperty.RegisterAttached("OpensMenu", typeof(bool), typeof(Attached), new(false, (d, e) => ((Button)d).Click += (s, _) => { var b = (Button)s; b.ContextMenu.PlacementTarget = b; b.ContextMenu.DataContext = b.DataContext; b.ContextMenu.IsOpen = true; }));
    public static void SetOpensMenu(DependencyObject o, bool v) => o.SetValue(OpensMenuProperty, v);
    public static bool GetOpensMenu(DependencyObject o) => (bool)o.GetValue(OpensMenuProperty);

    // Lets a menu entry name its icon.
    public static readonly DependencyProperty IconProperty = DependencyProperty.RegisterAttached("Icon", typeof(string), typeof(Attached), new(null, (d, e) =>
    {
        var path = (System.Windows.Shapes.Path)d; if (e.NewValue is not string name) return; // the template is being taken down
        path.Data = (Geometry)Application.Current.Resources[name];
        path.FlowDirection = name == "I.flow" ? path.FlowDirection : FlowDirection.LeftToRight; // a check mark or a clock is not mirrored in Arabic
    }));
    public static void SetIcon(DependencyObject o, string v) => o.SetValue(IconProperty, v);
    public static string GetIcon(DependencyObject o) => (string)o.GetValue(IconProperty);

    // Builds the columns of a report, whose shape is known only at run time.
    public static readonly DependencyProperty ReportProperty = DependencyProperty.RegisterAttached("Report", typeof(ReportTable), typeof(Attached), new(null, (d, e) =>
    {
        var grid = (DataGrid)d; var r = (ReportTable?)e.NewValue;
        grid.ItemsSource = null; grid.Columns.Clear();
        if (r is null) return;
        for (var i = 0; i < r.Columns.Count; i++)
            grid.Columns.Add(new DataGridTextColumn { Header = r.Columns[i], Binding = new Binding($"[{i}]"), MaxWidth = 420, ElementStyle = (Style)Application.Current.Resources["CellText"] });
        grid.ItemsSource = r.Rows;
    }));
    public static void SetReport(DependencyObject o, ReportTable? v) => o.SetValue(ReportProperty, v);
    public static ReportTable? GetReport(DependencyObject o) => (ReportTable?)o.GetValue(ReportProperty);

    // Keeps a chat scrolled to the newest message.
    public static readonly DependencyProperty FollowProperty = DependencyProperty.RegisterAttached("Follow", typeof(INotifyCollectionChanged), typeof(Attached), new(null, (d, e) =>
    {
        var viewer = (ScrollViewer)d;
        void Scroll(object? s, NotifyCollectionChangedEventArgs a) => viewer.Dispatcher.BeginInvoke(viewer.ScrollToEnd, System.Windows.Threading.DispatcherPriority.Loaded);
        if (viewer.Tag is NotifyCollectionChangedEventHandler old && e.OldValue is INotifyCollectionChanged before) before.CollectionChanged -= old;
        if (e.NewValue is not INotifyCollectionChanged now) return;
        NotifyCollectionChangedEventHandler handler = Scroll;
        viewer.Tag = handler; now.CollectionChanged += handler; Scroll(null, null!);
    }));
    public static void SetFollow(DependencyObject o, INotifyCollectionChanged v) => o.SetValue(FollowProperty, v);
    public static INotifyCollectionChanged GetFollow(DependencyObject o) => (INotifyCollectionChanged)o.GetValue(FollowProperty);

    // Files dropped on an element are handed to a command.
    public static readonly DependencyProperty DropProperty = DependencyProperty.RegisterAttached("Drop", typeof(System.Windows.Input.ICommand), typeof(Attached), new(null, (d, e) =>
    {
        var element = (UIElement)d;
        element.AllowDrop = e.NewValue is not null;
        element.Drop -= OnDrop; element.Drop += OnDrop;
    }));
    static void OnDrop(object sender, DragEventArgs e) { if (e.Data.GetData(DataFormats.FileDrop) is string[] files && GetDrop((DependencyObject)sender) is { } c && c.CanExecute(files)) c.Execute(files); }
    public static void SetDrop(DependencyObject o, System.Windows.Input.ICommand v) => o.SetValue(DropProperty, v);
    public static System.Windows.Input.ICommand? GetDrop(DependencyObject o) => (System.Windows.Input.ICommand?)o.GetValue(DropProperty);
}

public static class Idle
{
    [StructLayout(LayoutKind.Sequential)] struct LastInput { public uint Size; public uint Time; }
    [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LastInput info);
    /// <summary>Time since the last key or mouse movement anywhere in Windows, so working in Word or a GIS program counts as activity.</summary>
    public static TimeSpan Time { get { var i = new LastInput { Size = 8 }; return GetLastInputInfo(ref i) ? TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - i.Time)) : TimeSpan.Zero; } }
}

public static class ReportPrinter
{
    public static void Print(ReportTable r)
    {
        var dialog = new PrintDialog();
        dialog.PrintTicket.PageOrientation = System.Printing.PageOrientation.Landscape;
        if (dialog.ShowDialog() != true) return;
        var doc = new FlowDocument
        {
            PageWidth = dialog.PrintableAreaWidth, PageHeight = dialog.PrintableAreaHeight, ColumnWidth = double.MaxValue, PagePadding = new(40), FontFamily = new("Segoe UI, Tahoma"), FontSize = 11,
            FlowDirection = r.RightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight
        };
        doc.Blocks.Add(new Paragraph(new Run(r.Title)) { FontSize = 18, FontWeight = FontWeights.Bold, Margin = new(0) });
        doc.Blocks.Add(new Paragraph(new Run(r.Subtitle)) { Foreground = Brushes.Gray, Margin = new(0, 2, 0, 12) });
        var table = new Table { CellSpacing = 0 };
        var body = new TableRowGroup();
        TableRow Row(IEnumerable<string> cells, bool head)
        {
            var row = new TableRow { FontWeight = head ? FontWeights.Bold : FontWeights.Normal, Background = head ? Brushes.WhiteSmoke : null };
            foreach (var c in cells) row.Cells.Add(new TableCell(new Paragraph(new Run(c))) { Padding = new(5, 4, 5, 4), BorderBrush = Brushes.LightGray, BorderThickness = new(0, 0, 0, 0.6) });
            return row;
        }
        body.Rows.Add(Row(r.Columns, true));
        foreach (var x in r.Rows) body.Rows.Add(Row(x, false));
        table.RowGroups.Add(body); doc.Blocks.Add(table);
        dialog.PrintDocument(((IDocumentPaginatorSource)doc).DocumentPaginator, r.Title);
    }
}

/// <summary>Like <see cref="ToneConverter"/>, for values that already name a tone.</summary>
public sealed class ToneNameConverter : IValueConverter
{
    public object Convert(object? value, Type t, object? parameter, CultureInfo c) => value is string { Length: > 0 } s ? Application.Current.Resources[s + (parameter as string == "fg" ? "Ink" : "Fill")] : parameter as string == "fg" ? Application.Current.Resources["Ink"] : Brushes.Transparent;
    public object ConvertBack(object? v, Type t, object? p, CultureInfo c) => Binding.DoNothing;
}

/// <summary>Turns a share between 0 and 1 into a bar length; the parameter is the full length.</summary>
public sealed class LengthConverter : IValueConverter
{
    public object Convert(object? value, Type t, object? parameter, CultureInfo c) => (double)value! == 0 ? 0 : Math.Max(3, (double)value! * double.Parse((string)parameter!, CultureInfo.InvariantCulture));
    public object ConvertBack(object? v, Type t, object? p, CultureInfo c) => Binding.DoNothing;
}
