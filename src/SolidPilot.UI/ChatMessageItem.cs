using System.ComponentModel;

namespace SolidPilot.UI
{
    public sealed class ChatMessageItem : INotifyPropertyChanged
    {
        private string _headerText;
        private string _contentText;
        private string _headerColor;
        private string _bubbleBackground;

        public event PropertyChangedEventHandler PropertyChanged;

        public string Role { get; set; }

        public string StatusKind { get; set; } = "Complete";

        // Retained for multi-turn Preserved Thinking; not shown as answer text.
        public string ReasoningContent { get; set; }

        // Local formatted time display (HH:mm or dd.MM HH:mm for older days).
        public string TimeDisplay { get; set; }

        public string HeaderText
        {
            get => _headerText;
            set { _headerText = value; Raise(nameof(HeaderText)); }
        }

        public string ContentText
        {
            get => _contentText;
            set { _contentText = value; Raise(nameof(ContentText)); }
        }

        public string HeaderColor
        {
            get => _headerColor;
            set { _headerColor = value; Raise(nameof(HeaderColor)); }
        }

        public string BubbleBackground
        {
            get => _bubbleBackground;
            set { _bubbleBackground = value; Raise(nameof(BubbleBackground)); }
        }

        private void Raise(string propertyName)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}
