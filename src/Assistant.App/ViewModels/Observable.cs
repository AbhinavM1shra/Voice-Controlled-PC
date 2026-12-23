using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;

namespace Assistant.App.ViewModels;

/// <summary>An object whose properties the pages can follow.</summary>
internal abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Stores a new value and tells the page. Returns false when it was already that value.</summary>
    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Changed(name);
        return true;
    }

    protected void Changed([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>A button's action.</summary>
/// <param name="can">Only for keys: they do nothing when it says no. A button is not told, and would stay as it is.</param>
internal sealed class RelayCommand(Action run, Func<bool>? can = null) : ICommand
{
    public event EventHandler? CanExecuteChanged
    {
        add { }
        remove { }
    }

    public bool CanExecute(object? parameter) => can?.Invoke() ?? true;

    public void Execute(object? parameter) => run();
}

/// <summary>A button's action on the thing it belongs to (its CommandParameter), such as a row of a list.</summary>
internal sealed class RelayCommand<T>(Action<T> run) : ICommand
{
    public event EventHandler? CanExecuteChanged
    {
        add { }
        remove { }
    }

    public bool CanExecute(object? parameter) => true;

    public void Execute(object? parameter)
    {
        if (parameter is T item) run(item);
    }
}
