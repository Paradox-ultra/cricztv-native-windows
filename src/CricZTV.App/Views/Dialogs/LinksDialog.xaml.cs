using System.Windows;
using System.Windows.Controls;

namespace CricZTV.App.Views.Dialogs;

public partial class LinksDialog : Window
{
    public int SelectedIndex { get; private set; } = -1;

    public LinksDialog(IReadOnlyList<string> linkNames)
    {
        InitializeComponent();
        LinksList.ItemsSource = linkNames;
    }

    private void LinksList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (LinksList.SelectedIndex >= 0)
        {
            SelectedIndex = LinksList.SelectedIndex;
            DialogResult = true;
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
