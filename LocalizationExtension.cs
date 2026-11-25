using System.ComponentModel;
using System.Windows.Data;
using System.Windows.Markup;
using RcloneWinLE.Core;

namespace RcloneWinLE;

// ANCHOR LOCALIZATION_XAML: all views bind to the same live Core catalog.
[MarkupExtensionReturnType(typeof(object))]
public sealed class LocExtension : MarkupExtension
{
    public LocExtension() { }
    public LocExtension(string key) => Key = key;
    [ConstructorArgument("key")]
    public string Key { get; set; } = string.Empty;
    public override object ProvideValue(IServiceProvider serviceProvider) =>
        new Binding($"[{Key}]") { Source = LiveCatalog.Instance, Mode = BindingMode.OneWay }.ProvideValue(serviceProvider);

    private sealed class LiveCatalog : INotifyPropertyChanged
    {
        public static LiveCatalog Instance { get; } = new();
        private LiveCatalog() => L.LanguageChanged += (_, _) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
        public string this[string key] => L.Text(key);
        public event PropertyChangedEventHandler? PropertyChanged;
    }
}
