namespace Assistant.App.ViewModels;

/// <summary>A setting that is on or off.</summary>
internal sealed class Switch(bool isOn) : Observable
{
    private bool _isOn = isOn;

    public bool IsOn
    {
        get => _isOn;
        set
        {
            if (Set(ref _isOn, value)) Changed(nameof(Word));
        }
    }

    /// <summary>For the switches that say it in words too.</summary>
    public string Word => IsOn ? "On" : "Off";
}

/// <summary>A setting from 0 to 100.</summary>
internal sealed class Level(double value) : Observable
{
    private double _value = value;

    public double Value
    {
        get => _value;
        set => Set(ref _value, value);
    }
}

/// <summary>A setting that is one of a few. A drop-down uses <see cref="Selected"/>, choice buttons each option's own IsSelected.</summary>
internal sealed class Choice : Observable
{
    private Option _selected;

    public Choice(IReadOnlyList<string> names, string selected)
    {
        Options = [.. names.Select(n => new Option(this, n))];
        _selected = Options.First(o => o.Name == selected);
    }

    /// <summary>The first name is selected to start with.</summary>
    public Choice(params string[] names) : this(names, names[0])
    {
    }

    public IReadOnlyList<Option> Options { get; }

    public Option Selected
    {
        get => _selected;
        set
        {
            // A drop-down says null for a moment when its page goes away.
            var before = _selected;
            if (value is null || !Set(ref _selected, value)) return;
            before.SelectedChanged();
            value.SelectedChanged();
        }
    }

    /// <summary>Selects the option with this name.</summary>
    public void Select(string name) => Selected = Options.First(o => o.Name == name);

    internal sealed class Option(Choice choice, string name) : Observable
    {
        public string Name => name;

        public bool IsSelected
        {
            get => choice.Selected == this;
            set
            {
                if (value) choice.Selected = this;
            }
        }

        internal void SelectedChanged() => Changed(nameof(IsSelected));

        // What the drop-down shows and a screen reader says.
        public override string ToString() => name;
    }
}
