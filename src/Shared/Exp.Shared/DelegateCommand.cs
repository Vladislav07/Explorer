using System.Windows.Input;

namespace Exp.Shared
{
    public class DelegateCommand : ICommand
    {
        private Action<object> _open;
        public DelegateCommand(Action<object>open)
        {
            _open = open;
        }

        public event EventHandler? CanExecuteChanged;

        public bool CanExecute(object parameter)
        {
            return true;
        }

        public void Execute(object parameter)
        {
            _open?.Invoke(parameter);
        }
    }
}
