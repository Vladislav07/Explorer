
namespace Exp.Shared
{
    public class DirectoryViewModel : FileEntiesViewModel
    {
   
        public DirectoryViewModel(string directoriaName) : base(directoriaName) {
            FullName = directoriaName;
        }

        public DirectoryViewModel(DirectoryInfo item) : base(item.FullName) 
        {
            FullName = item.FullName;
        }
    }
}
