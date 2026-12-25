using System.ComponentModel;

namespace SolidPilot.UI
{
    public sealed class ConversationListItem : INotifyPropertyChanged
    {
        private string _title;
        private string _subtitle;

        public event PropertyChangedEventHandler PropertyChanged;

        public string ConversationId { get; set; }

        public string Title
        {
            get => _title;
            set { _title = value; Raise(nameof(Title)); }
        }

        public string Subtitle
        {
            get => _subtitle;
            set { _subtitle = value; Raise(nameof(Subtitle)); }
        }

        private void Raise(string name)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
    }
}
