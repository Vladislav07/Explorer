using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Input;
using PropertyChanged;

namespace Exp.Shared
{
    public class MainViewModel : BaseViewModel
    {
 
        public ObservableCollection<DirectoriaTabViewModel> DirectoriaItemsTab{ get; set; }
        public DirectoriaTabViewModel CurrentDirectoria { get; set; } 
        public DelegateCommand AddItemTab { get;}
        public MainViewModel()
        {
            AddItemTab = new DelegateCommand(OnAddItemCommand);
            DirectoriaItemsTab = new ObservableCollection<DirectoriaTabViewModel>();
            AddDirectoriaItemTab(new DirectoriaTabViewModel());

        }

        private void OnAddItemCommand(object obj)
        {
           AddDirectoriaItemTab(new DirectoriaTabViewModel());
        }

        private void AddDirectoriaItemTab(DirectoriaTabViewModel viewModel)
        {
            viewModel.Closed += ViewModel_Closed;
            DirectoriaItemsTab.Add(viewModel);
            CurrentDirectoria = viewModel;
        }

        private void ViewModel_Closed(object? sender, EventArgs e)
        {
           if (sender is DirectoriaTabViewModel vm)
            {
                vm.Closed -= ViewModel_Closed;
                DirectoriaItemsTab.Remove(vm);
                CurrentDirectoria = DirectoriaItemsTab.FirstOrDefault();
            }
        }
    }
}
