using System.ComponentModel;
using System.Runtime.CompilerServices;
using EBike.Core;

namespace EBike.App;

/// <summary>One editable row in the parameter table (bound to the DataGrid).</summary>
public sealed class ParamRow : INotifyPropertyChanged
{
    private string _valueText;

    public ParamRow(ParamDefinition definition)
    {
        Def = definition;
        _valueText = definition.FormatRaw(definition.Default);
    }

    public ParamDefinition Def { get; }

    public string DisplayName => Def.DisplayName;

    public string Unit => Def.Unit;

    public string RangeText => Def.RangeText;

    public string ValueText
    {
        get => _valueText;
        set
        {
            if (_valueText == value) return;
            _valueText = value;
            OnPropertyChanged();
        }
    }

    /// <summary>Update the text without treating it as a user edit.</summary>
    public void SetRaw(int raw)
    {
        _valueText = Def.FormatRaw(raw);
        OnPropertyChanged(nameof(ValueText));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
