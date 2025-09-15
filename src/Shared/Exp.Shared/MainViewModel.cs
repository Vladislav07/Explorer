using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Input;
using PropertyChanged;

namespace Exp.Shared
{
    public class MainViewModel : BaseViewModel
    {
        public FileEntiesViewModel SelectedFileEntity { get; set; }
        public ICommand OpenCommand { get; }
        private void Open(object parameter)
        {
            if (parameter is DirectoryViewModel directory)
            {
                FilePath = directory.FullName;
                DirectoryAndFiles.Clear();
                var directoriaInfo = new DirectoryInfo(FilePath);
                foreach (var item in directoriaInfo.GetDirectories())
                {
                    DirectoryAndFiles.Add(new DirectoryViewModel(item));
                }
                foreach (var fileInfo in directoriaInfo.GetFiles())
                {
                    DirectoryAndFiles.Add(new FileViewModel(fileInfo));
                }
            }
            }
        public string FilePath { get; set; }
  
        public ObservableCollection<FileEntiesViewModel> DirectoryAndFiles { get; set; } = new ObservableCollection<FileEntiesViewModel>();

        public MainViewModel()
        {
            OpenCommand = new DelegateCommand(Open);
            FilePath = Directory.GetCurrentDirectory();
            foreach (var item in Directory.GetLogicalDrives())
            {
                DirectoryAndFiles.Add(new DirectoryViewModel(item));
            }
        }

    }
}
