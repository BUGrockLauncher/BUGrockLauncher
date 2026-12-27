using System;
using System.Windows.Input;

namespace BUGrockLauncher.Commands
{
    public sealed class RelayCommand : ICommand
    {
        private readonly Action<object?> _action;
        private readonly Func<object?, bool>? _canRun;

        public RelayCommand(Action<object?> action, Func<object?, bool>? canRun = null)
        {
            _action = action ?? throw new ArgumentNullException(nameof(action));
            _canRun = canRun;
        }

        public bool CanExecute(object? parameter) => _canRun == null || _canRun(parameter);

        public void Execute(object? parameter) => _action(parameter);

        public event EventHandler? CanExecuteChanged
        {
            add => CommandManager.RequerySuggested += value;
            remove => CommandManager.RequerySuggested -= value;
        }

        public static void RaiseCanExecuteChanged() => CommandManager.InvalidateRequerySuggested();
    }
}
