using System.Runtime.InteropServices;
using System.Windows;
using CricZTV.App.Views;
using CricZTV.App.Views.Dialogs;

namespace CricZTV.Tests;

public class UiAndWindowsCompatibilityTests
{
    [Fact]
    public void ProcessArchitecture_IsX64OnWindows()
    {
        Assert.True(RuntimeInformation.IsOSPlatform(OSPlatform.Windows));
        Assert.Equal(Architecture.X64, RuntimeInformation.ProcessArchitecture);
    }

    [Fact]
    public void WpfThemeResourcesWindowsAndDialogs_InstantiateCleanlyOnStaThread()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                // Ensure WPF registers the pack:// URI scheme first
                var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };

                var theme = new ResourceDictionary
                {
                    Source = new Uri("pack://application:,,,/CricZTV;component/Themes/CricZTheme.xaml", UriKind.Absolute)
                };
                var icons = new ResourceDictionary
                {
                    Source = new Uri("pack://application:,,,/CricZTV;component/Themes/Icons.xaml", UriKind.Absolute)
                };

                Assert.NotNull(theme["AppColorBrush"]);
                Assert.NotNull(icons["GeoStar"]);
                Assert.NotNull(icons["GeoFullscreen"]);

                app.Resources.MergedDictionaries.Add(theme);
                app.Resources.MergedDictionaries.Add(icons);

                var splash = new SplashWindow();
                var main = new MainWindow();
                var dlg1 = new AddPlaylistDialog("Test Add", isXtream: true);
                var dlg2 = new ChooseGroupDialog(["Sports", "News"], "Sports");
                var dlg3 = new LinksDialog(["Server 1", "Server 2"]);

                Assert.Equal("CricZ TV", splash.Title);
                Assert.Equal("CricZ TV", main.Title);
                Assert.Equal("Test Add", dlg1.Title);
                Assert.Equal("Choose Group", dlg2.Title);
                Assert.Equal("Select Link", dlg3.Title);

                dlg1.Close();
                dlg2.Close();
                dlg3.Close();
                main.Close();
                splash.Close();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        Assert.Null(failure);
    }
}
