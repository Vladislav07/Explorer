namespace Exp.Shared
{
    public abstract class FileEntiesViewModel : BaseViewModel
    {
        public string Name { get; set; }
        public string FullName { get; set; }
        public FileEntiesViewModel(string name)
        {
            Name = name;
        }
    }
}
