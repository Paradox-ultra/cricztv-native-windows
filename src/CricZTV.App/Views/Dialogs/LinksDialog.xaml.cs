using System.Windows;
using System.Windows.Controls;
using CricZTV.Core.Models;

namespace CricZTV.App.Views.Dialogs;

public partial class LinksDialog : Window
{
    public int SelectedIndex { get; private set; } = -1;
    public StreamLinkItem? SelectedLink { get; private set; }

    public LinksDialog(IReadOnlyList<string> linkNames)
    {
        InitializeComponent();
        LinksList.ItemsSource = linkNames;
    }

    public LinksDialog(IReadOnlyList<StreamLinkItem> links)
    {
        InitializeComponent();
        LinksList.ItemsSource = links;
    }

    private void LinksList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (LinksList.SelectedIndex >= 0)
        {
            SelectedIndex = LinksList.SelectedIndex;
            SelectedLink = LinksList.SelectedItem as StreamLinkItem;
            DialogResult = true;
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
