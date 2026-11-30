using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;

namespace FrameForge.App.Infrastructure;

public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }

    protected void Raise([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class RelayCommand : ICommand
{
    private readonly Action<object?> _exec;
    private readonly Func<object?, bool>? _can;
    public RelayCommand(Action<object?> exec, Func<object?, bool>? can = null) { _exec = exec; _can = can; }
    public RelayCommand(Action exec) : this(_ => exec()) { }
    public event EventHandler? CanExecuteChanged { add => CommandManager.RequerySuggested += value; remove => CommandManager.RequerySuggested -= value; }
    public bool CanExecute(object? p) => _can?.Invoke(p) ?? true;
    public void Execute(object? p) => _exec(p);
}

/// <summary>Асинхронная команда: пока выполняется — повторный запуск запрещён (если не разрешён явно).</summary>
public sealed class AsyncRelayCommand : ICommand
{
    private readonly Func<object?, Task> _exec;
    private readonly Func<bool>? _can;
    private readonly bool _allowReentry;
    private bool _running;

    public AsyncRelayCommand(Func<object?, Task> exec, Func<bool>? can = null, bool allowReentry = false) { _exec = exec; _can = can; _allowReentry = allowReentry; }
    public event EventHandler? CanExecuteChanged { add => CommandManager.RequerySuggested += value; remove => CommandManager.RequerySuggested -= value; }
    public bool CanExecute(object? p) => (_allowReentry || !_running) && (_can?.Invoke() ?? true);

    public async void Execute(object? p)
    {
        if (!CanExecute(p)) return;
        _running = true; CommandManager.InvalidateRequerySuggested();
        try { await _exec(p); }
        finally { _running = false; CommandManager.InvalidateRequerySuggested(); }
    }
}

public static class UI
{
    public static void Post(Action a)
    {
        var d = Application.Current?.Dispatcher;
        if (d is null) { a(); return; }
        if (d.CheckAccess()) a(); else d.BeginInvoke(a);
    }
}
