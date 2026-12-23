using System.Collections.ObjectModel;

namespace Assistant.App.ViewModels;

/// <summary>Something the user can set.</summary>
internal abstract class Setting : Observable
{
    private bool _canChange = true;
    private string _says = "";

    /// <summary>False while the app is busy with the last change.</summary>
    public bool CanChange
    {
        get => _canChange;
        set => Set(ref _canChange, value);
    }

    /// <summary>What there is to say about it now, in place of its small text; usually nothing.</summary>
    public string Says
    {
        get => _says;
        set => Set(ref _says, value);
    }
}

/// <summary>A setting that is on or off.</summary>
internal sealed class Switch(bool isOn) : Setting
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
internal sealed class Choice : Setting
{
    private Option _selected;

    public Choice(IReadOnlyList<string> names, string selected) : this([.. names.Select(n => (n, n))], selected)
    {
    }

    /// <param name="options">What each is saved as, and what it is called on the page.</param>
    /// <param name="selected">What the selected one is saved as.</param>
    public Choice(IReadOnlyList<(string Id, string Name)> options, string selected)
    {
        Options = [.. options.Select(o => new Option(this, o.Id, o.Name))];
        _selected = Options.First(o => o.Id == selected);
    }

    /// <summary>The first name is selected to start with.</summary>
    public Choice(params string[] names) : this(names, names[0])
    {
    }

    public ObservableCollection<Option> Options { get; }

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

    /// <summary>Selects the option that is saved as this.</summary>
    public void SelectId(string id) => Selected = Options.First(o => o.Id == id);

    /// <summary>Other options than before, such as the microphones that are on now. The selected one stays, and has to be one of them.</summary>
    public void Offer(IReadOnlyList<(string Id, string Name)> options)
    {
        for (var i = Options.Count - 1; i >= 0; i--)
            if (!options.Contains((Options[i].Id, Options[i].Name))) Options.RemoveAt(i);
        for (var i = 0; i < options.Count; i++)
        {
            var at = i;
            while (at < Options.Count && Options[at].Id != options[i].Id) at++;
            if (at == Options.Count) Options.Insert(i, new Option(this, options[i].Id, options[i].Name));
            else if (at != i) Options.Move(at, i);
        }
        SelectId((Options.Contains(_selected) ? _selected : Options.FirstOrDefault(o => o.Id == _selected.Id) ?? Options[0]).Id);
    }

    internal sealed class Option(Choice choice, string id, string name) : Observable
    {
        public string Id => id;

        public string Name => name;

        /// <summary>How people say it, when that is not how it is written: "Right Control" for "Right Ctrl". A screen reader says it, too.</summary>
        public string Spoken
        {
            get => _spoken ?? Name;
            set => _spoken = value;
        }

        private string? _spoken;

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
