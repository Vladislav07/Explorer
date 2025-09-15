
namespace Exp.Shared
{
    internal class FileViewModel : FileEntiesViewModel
    {
       
        public FileViewModel(string name):base(name) { }
        public FileViewModel(FileInfo fileInfo):base(fileInfo.Name)
        {
            FullName = fileInfo.FullName;
        }
    }
}