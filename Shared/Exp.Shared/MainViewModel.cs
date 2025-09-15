using System.ComponentModel;
using PropertyChanged;

namespace Exp.Shared
{
    public class MainViewModel : INotifyPropertyChanged
    {
        private string mainDisk;

        public string MainDisk{
            get => mainDisk;
            set
            {
                mainDisk = value;PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(MainDisk)));
            }
        }
        public event PropertyChangedEventHandler? PropertyChanged;
        public MainViewModel()
        {
            mainDisk = Environment.SystemDirectory;
        }
    }
}
