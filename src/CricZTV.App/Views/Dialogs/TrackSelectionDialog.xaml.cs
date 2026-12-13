using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using LibVLCSharp.Shared.Structures;

namespace CricZTV.App.Views.Dialogs;

public sealed record TrackChoice(int Id, string Name);

public partial class TrackSelectionDialog : Window
{
    public int SelectedAudioTrackId { get; private set; } = -1;
    public int SelectedSubtitleTrackId { get; private set; } = -1;
    public float SelectedSpeed { get; private set; } = 1.0f;
    public bool ForceLowQuality { get; private set; }

    public TrackSelectionDialog(
        IEnumerable<TrackDescription> audioTracks,
        int currentAudioId,
        IEnumerable<TrackDescription> subtitleTracks,
        int currentSubtitleId,
        float currentRate,
        bool forceLowQuality)
    {
        InitializeComponent();

        var audioList = audioTracks.Select(t => new TrackChoice(t.Id, t.Name)).ToList();
        if (audioList.Count == 0) audioList.Add(new TrackChoice(-1, "Default / Unavailable"));
        AudioCombo.ItemsSource = audioList;
        AudioCombo.SelectedItem = audioList.FirstOrDefault(x => x.Id == currentAudioId) ?? audioList[0];

        var subList = subtitleTracks.Select(t => new TrackChoice(t.Id, t.Name)).ToList();
        if (subList.Count == 0) subList.Add(new TrackChoice(-1, "Disabled"));
        SubtitleCombo.ItemsSource = subList;
        SubtitleCombo.SelectedItem = subList.FirstOrDefault(x => x.Id == currentSubtitleId) ?? subList[0];

        foreach (ComboBoxItem item in SpeedCombo.Items)
        {
            if (float.TryParse(item.Tag?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var r) &&
                Math.Abs(r - currentRate) < 0.05f)
            {
                SpeedCombo.SelectedItem = item;
                break;
            }
        }

        LowQualityCheck.IsChecked = forceLowQuality;
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (AudioCombo.SelectedItem is TrackChoice audio) SelectedAudioTrackId = audio.Id;
        if (SubtitleCombo.SelectedItem is TrackChoice sub) SelectedSubtitleTrackId = sub.Id;
        if (SpeedCombo.SelectedItem is ComboBoxItem item &&
            float.TryParse(item.Tag?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var spd))
        {
            SelectedSpeed = spd;
        }
        ForceLowQuality = LowQualityCheck.IsChecked == true;
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
