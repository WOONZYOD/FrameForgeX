using System.Windows;

namespace FrameForge.App;

public partial class ConfirmWindow : Window
{
    public ConfirmWindow(string title, string question, string details, string yes, string no)
    {
        InitializeComponent();
        Title = title;
        QuestionText.Text = question;
        DetailsText.Text = details;
        YesButton.Content = yes;
        NoButton.Content = no;
    }

    private void Yes_Click(object sender, RoutedEventArgs e) => DialogResult = true;
    private void No_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
