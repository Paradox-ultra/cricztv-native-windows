using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace CricZTV.App.Views.Dialogs;

public partial class ChooseGroupDialog : Window
{
    private readonly List<string> _allGroups;
    public string? SelectedGroup { get; private set; }

    public ChooseGroupDialog(IEnumerable<string> groups, string? currentGroup = null)
    {
        InitializeComponent();
        _allGroups = new List<string> { "All" };
        foreach (var g in groups)
        {
            if (!string.Equals(g, "All", StringComparison.OrdinalIgnoreCase))
                _allGroups.Add(g);
        }

        GroupList.ItemsSource = _allGroups;
        if (!string.IsNullOrWhiteSpace(currentGroup))
            GroupList.SelectedItem = currentGroup;
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        var q = SearchBox.Text.Trim();
        GroupList.ItemsSource = string.IsNullOrEmpty(q)
            ? _allGroups
            : _allGroups.Where(g => g.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    private void GroupList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;
        if (GroupList.SelectedItem is string s)
        {
            SelectedGroup = s;
            DialogResult = true;
        }
    }

    private void GroupList_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (GroupList.SelectedItem is string s)
        {
            SelectedGroup = s;
            DialogResult = true;
        }
    }

    private void GroupList_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && GroupList.SelectedItem is string s)
        {
            SelectedGroup = s;
            DialogResult = true;
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
