using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MusicDownloader.App;
using MusicDownloader.Core;
using MusicDownloader.Core.Tests;

internal static partial class Program
{
    private static int LargeQueueTest()
    {
        var root = Environment.GetEnvironmentVariable("TRACKHARBOR_DATA_ROOT");
        if (string.IsNullOrEmpty(root) || !Path.IsPathFullyQualified(root) ||
            Directory.Exists(root) && Directory.EnumerateFileSystemEntries(root).Any())
            throw new InvalidOperationException("Set TRACKHARBOR_DATA_ROOT to a new, empty test directory.");
        var storage = new Storage(root);
        storage.Save("settings.json", new AppSettings { Destination = Path.Combine(root, "downloads") });
        // Original solid-color test pixels; no external artwork or media.
        var pixels = Enumerable.Repeat((byte)100, 64 * 64 * 3).ToArray();
        var bitmap = BitmapSource.Create(64, 64, 96, 96, PixelFormats.Rgb24, null, pixels, 64 * 3);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var bytes = new MemoryStream();
        encoder.Save(bytes);
        var png = bytes.ToArray();
        var requests = new ConcurrentDictionary<string, int>();
        var server = new LoopbackMediaServer((_, path) =>
        {
            requests.AddOrUpdate(path, 1, (_, n) => n + 1);
            return ("image/png", path == "/art/0.png" ? null : png);
        });
        try
        {
            const int count = 600;
            var rows = Enumerable.Range(0, count).Select(i => new Track
            {
                Url = $"{server.Prefix}/track/{i}", Id = i.ToString(), Extractor = "fixture",
                Title = $"Fixture {i:D3}", DurationSeconds = (count - i) * 10,
                ThumbnailUrl = $"{server.Prefix}/art/{i}.png", Selected = false,
                State = i % 10 == 0 ? "Failed" : "Ready"
            }).ToArray();
            using (var queue = new QueueStore(storage)) Check(queue.Save(rows), "600-row fixture saved");
            var (app, window) = CreateWindow();
            var grid = Control<DataGrid>(window, "TracksGrid");
            var view = CollectionViewSource.GetDefaultView(grid.ItemsSource);
            Check(view.Cast<Track>().Count() == count && grid.EnableRowVirtualization, "large queue restored with virtualization enabled");
            // Attach the actual grid to a hidden HWND, not a visible interactive window.
            // This gives WPF a real presentation source and viewport for layout/realization.
            var parent = (Panel)grid.Parent;
            parent.Children.Remove(grid);
            var size = new Size(1200, 600);
            using var source = new HwndSource(new HwndSourceParameters("TrackHarbor isolated queue test")
            {
                Width = (int)size.Width, Height = (int)size.Height, WindowStyle = unchecked((int)0x80000000)
            });
            source.RootVisual = grid;
            void Layout()
            {
                grid.Measure(size);
                grid.Arrange(new Rect(size));
                grid.UpdateLayout();
            }
            Layout();
            PumpUntil(() => requests.Count > 1 && Descendants<TrackThumbnail>(grid).Any(t => t.Source != null), TimeSpan.FromSeconds(10));
            Check(grid.IsLoaded && Descendants<TrackThumbnail>(grid).Any(t => t.Source is BitmapSource image && image.PixelWidth <= 48 && image.PixelHeight <= 48), "realized row artwork decodes at bounded size");
            Check(requests.ContainsKey("/art/0.png") && Descendants<TrackThumbnail>(grid).Any(t => t.ThumbnailUrl == server.Prefix + "/art/0.png" && t.Source == null), "missing thumbnail stays blank");
            Check(requests.Count < 100, "initial viewport requests only a subset of artwork");
            var length = grid.Columns.Single(c => Equals(c.Header, "Length"));
            view.SortDescriptions.Add(new SortDescription(length.SortMemberPath, ListSortDirection.Ascending));
            Check(view.Cast<Track>().First().DurationSeconds == 10 && view.Cast<Track>().Last().DurationSeconds == 6000, "length column sorts by numeric duration");
            var elapsed = Stopwatch.StartNew();
            foreach (var index in new[] { 0, 200, 400, 599, 100, 300, 500, 0 })
            {
                var row = view.Cast<Track>().ElementAt(index);
                grid.ScrollIntoView(row);
                Layout();
                PumpUntil(() => grid.ItemContainerGenerator.ContainerFromItem(row) != null, TimeSpan.FromSeconds(2));
                Check(grid.ItemContainerGenerator.ContainerFromItem(row) != null, $"scroll realizes row {index}");
                Check(Enumerable.Range(0, count).Count(i => grid.ItemContainerGenerator.ContainerFromIndex(i) != null) < 150, "row realization remains bounded");
            }
            elapsed.Stop();
            Console.WriteLine($"Eight large-queue scroll jumps: {elapsed.ElapsedMilliseconds} ms (hidden viewport, not a human frame-rate measurement).");
            var filter = Control<TextBox>(window, "QueueFilterBox");
            var failedOnly = Control<CheckBox>(window, "FailedOnlyCheck");
            foreach (var theme in new[] { "DarkThemeButton", "LightThemeButton" })
            {
                Control<RadioButton>(window, theme).IsChecked = true;
                failedOnly.IsChecked = true;
                filter.Text = "Fixture 1";
                Layout();
                Check(view.Cast<Track>().Count() == 10 && view.Cast<Track>().All(row => row.State == "Failed"), "large queue combined filter in " + theme);
                failedOnly.IsChecked = false;
                filter.Text = "";
            }
            Check(view.Cast<Track>().Count() == count, "clear large-queue filter restores all rows");
            source.RootVisual = null;
            parent.Children.Add(grid);
            window.Close(); app.Shutdown();
            return 0;
        }
        finally { server.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T found) yield return found;
            foreach (var descendant in Descendants<T>(child)) yield return descendant;
        }
    }
}
