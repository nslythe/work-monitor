using System.Windows;
using System.Windows.Input;

namespace work_monitor
{
    /// <summary>
    /// Asks for the label of a manually started session. The label is stored as the note of the
    /// work record, so it appears alongside the automatic sessions in the history table.
    /// </summary>
    public partial class SessionNoteDialog : Window
    {
        internal SessionNoteDialog(string? initialNote)
        {
            InitializeComponent();

            NoteTextBox.Text = initialNote ?? string.Empty;
            NoteTextBox.Focus();
            NoteTextBox.SelectAll();
        }

        /// <summary>The entered label, or <c>null</c> when it is empty.</summary>
        public string? SessionNote =>
            string.IsNullOrWhiteSpace(NoteTextBox.Text) ? null : NoteTextBox.Text.Trim();

        private void StartButton_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = true;
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            UiZoom.HandlePreviewKeyDown(e);
        }

        private void Window_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            UiZoom.HandlePreviewMouseWheel(e);
        }
    }
}
