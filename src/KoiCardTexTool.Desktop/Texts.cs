using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Data;
using System.Windows.Markup;

namespace KoiCardTexTool.Desktop;

// Text is localized at the presentation boundary. File names, IDs and engine
// values are never translated or used to persist a language-specific choice.
internal sealed class Texts : INotifyPropertyChanged
{
    static readonly Dictionary<string, string[]> Resources = new(StringComparer.Ordinal);
    static readonly Dictionary<string, string[]> Labels = new(StringComparer.Ordinal);
    internal static readonly Texts Live = new();
    public event PropertyChangedEventHandler PropertyChanged;
    public int Index { get; private set; }

    static Texts()
    {
        using var input = new StreamReader(typeof(Texts).Assembly.GetManifestResourceStream("Strings.tsv"));
        while (input.ReadLine() is string line)
        {
            var fields = line.Split('\t');
            if (fields.Length != 5) throw new InvalidDataException(line);
            var values = fields[1..];
            Resources.Add(fields[0], values);
            Labels.TryAdd(values[0], values);
        }
    }

    internal static void Set(int index)
    {
        if (index is < 0 or > 3 || index == Live.Index) return;
        Live.Index = index;
        Live.PropertyChanged?.Invoke(Live, new PropertyChangedEventArgs(nameof(Index)));
    }

    internal static string Get(string key) => Get(key, Live.Index);
    internal static string Get(string key, int language) => Resources[key][language];

    // Keep the source-language label in the model so Display can translate it again on language changes.
    internal static string ErrorLabel(Exception error)
    {
        if (error is UnauthorizedAccessException) return Get("AccessError", 0);
        if (error is not IOException) return error.Message;
        return (uint)error.HResult switch
        {
            0x80070020 or 0x80070021 => Get("FileBusy", 0),
            0x80070070 or 0x80070027 => Get("DiskFull", 0),
            0x80070005 => Get("AccessError", 0),
            0x800700CE => Get("PathLong", 0),
            _ => error.Message
        };
    }
    internal static string F(string key, params object[] args) => string.Format(Get(key), args);
    internal static string T(string label) => label != null && Labels.TryGetValue(label, out var row) ? row[Live.Index] : label;
}

// Explicit source works even for DataGrid columns outside the visual tree.
public sealed class LocExtension(string key) : MarkupExtension, IValueConverter
{
    public override object ProvideValue(IServiceProvider service) =>
        new Binding(nameof(Texts.Index)) { Source = Texts.Live, Converter = this, Mode = BindingMode.OneWay }.ProvideValue(service);
    public object Convert(object value, Type type, object parameter, CultureInfo culture) =>
        type == typeof(System.Windows.Media.FontFamily) ? new System.Windows.Media.FontFamily(Texts.Get(key)) : Texts.Get(key);
    public object ConvertBack(object value, Type type, object parameter, CultureInfo culture) => Binding.DoNothing;
}

public sealed class DisplayExtension(string path) : MarkupExtension, IMultiValueConverter
{
    public override object ProvideValue(IServiceProvider service)
    {
        var binding = new MultiBinding { Converter = this, Mode = BindingMode.OneWay };
        binding.Bindings.Add(new Binding(path) { Mode = BindingMode.OneWay });
        binding.Bindings.Add(new Binding(nameof(Texts.Index)) { Source = Texts.Live, Mode = BindingMode.OneWay });
        return binding.ProvideValue(service);
    }
    public object Convert(object[] values, Type type, object parameter, CultureInfo culture) =>
        values[0] switch
        {
            CardKind kind => Texts.Get(kind.ToString()),
            CardState state => Texts.Get(state.ToString()),
            string label => Texts.T(label),
            _ => ""
        };
    public object[] ConvertBack(object value, Type[] types, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
