using System.Collections.ObjectModel;
using System.Windows.Input;

namespace Exp.Shared
{
    public class DirectoriaTabViewModel:BaseViewModel
    {
        public FileEntiesViewModel SelectedFileEntity { get; set; }
        public ICommand OpenCommand { get; }
        public ICommand CloseCommand { get; }
        public event EventHandler Closed;
        private void Open(object parameter)
        {
            if (parameter is DirectoryViewModel directory)
            {
                FilePath = directory.FullName;
                Name = directory.Name;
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
        public string Name { get; set; }
        public ObservableCollection<FileEntiesViewModel> DirectoryAndFiles { get; set; } = new ObservableCollection<FileEntiesViewModel>();
     
        public DirectoriaTabViewModel()
        {
            OpenCommand = new DelegateCommand(Open);
            CloseCommand = new DelegateCommand(OnClose);
            FilePath = Directory.GetCurrentDirectory();
            Name = "My Computer";
            foreach (var item in Directory.GetLogicalDrives())
            {
                DirectoryAndFiles.Add(new DirectoryViewModel(item));
            }
        }

        private void OnClose(object obj)
        {
            Closed?.Invoke(this, EventArgs.Empty);
        }
    }
}