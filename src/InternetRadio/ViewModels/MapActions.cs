using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using InternetRadio.Controls;
using InternetRadio.Infrastructure;
using InternetRadio.Models;
using InternetRadio.Services;

namespace InternetRadio.ViewModels;

/// <summary>What clicking or right-clicking a station's dot does, on the World map page and on the radio's map.</summary>
public static class MapActions
{
    /// <summary>How many nearby stations Next and Previous step through after playing one from the map.</summary>
    private const int Neighbors = 40;

    /// <summary>Connects a map to the app: the playing station, song titles, click to play and the right-click menu.</summary>
    public static void Attach(WorldMap map, Func<IReadOnlyList<MapStation>?> stations)
    {
        var app = App.Instance;
        map.SongLookup = app.SongProbe.GetAsync;
        map.SongPeek = app.SongProbe.Peek;
        map.Marks = app.MapMarks;
        EventHandler onMarks = (_, _) => map.RefreshMarks();
        map.StationClicked += (_, station) => PlayOrStop(station, stations());
        map.StationMenuRequested += (_, station) => ShowMenu(station, map, stations());
        void Update() => map.Playing = app.Player.IsActive ? app.Player.CurrentStation : null;
        System.ComponentModel.PropertyChangedEventHandler onPlayer = (_, e) =>
        {
            if (e.PropertyName is nameof(PlayerService.State) or nameof(PlayerService.CurrentStation)) Update();
        };
        // Only while the map is on screen, so a closed page or radio isn't kept alive by the player
        map.Loaded += (_, _) =>
        {
            app.Player.PropertyChanged -= onPlayer;
            app.Player.PropertyChanged += onPlayer;
            app.MapMarks.Changed -= onMarks;
            app.MapMarks.Changed += onMarks;
            Update();
            map.RefreshMarks();
        };
        map.Unloaded += (_, _) =>
        {
            app.Player.PropertyChanged -= onPlayer;
            app.MapMarks.Changed -= onMarks;
        };
    }

    public static bool IsPlaying(MapStation station)
    {
        var player = App.Instance.Player;
        return player.IsActive && StationSongProbe.IsCurrent(station, player.CurrentStation);
    }

    /// <summary>Plays the station, or stops it when it's the one playing. Either way its dot is marked as clicked.</summary>
    public static void PlayOrStop(MapStation station, IReadOnlyList<MapStation>? around)
    {
        App.Instance.MapMarks.Mark(station);
        var player = App.Instance.Player;
        if (IsPlaying(station))
        {
            player.Stop();
            return;
        }
        Play(station, around);
    }

    /// <summary>Plays the station. Next and Previous then step through the stations nearest to it.</summary>
    public static void Play(MapStation station, IReadOnlyList<MapStation>? around)
    {
        var target = station.ToStation();
        var queue = new List<Station> { target };
        if (around is { Count: > 1 })
        {
            var p = station.Position;
            queue.AddRange(around.Where(s => !ReferenceEquals(s, station))
                .OrderBy(s => (s.Position - p).LengthSquared)
                .Take(Neighbors - 1)
                .Select(s => s.ToStation()));
        }
        App.Instance.Player.Play(target, queue);
    }

    public static void AddToLibrary(MapStation station)
    {
        if (station.InLibrary) return;
        station.Saved = App.Instance.SaveStation(station.ToStation());
    }

    /// <summary>Gives a station on the map its stars, saving it first if it isn't saved.</summary>
    private static void Rate(MapStation station, double stars)
    {
        if (stars > 0) AddToLibrary(station);
        if (station.Saved is { } saved) saved.Rating = stars;
    }

    /// <summary>Says that every mark is about to be cleared, and clears them all unless that's cancelled.</summary>
    public static void ClearMarks()
    {
        int picked = Views.Dialogs.Message(Views.Dialogs.Owner, "World map",
            "All the marks are about to be cleared\n\nEvery dot you've clicked, on the World map page and on the radio's map, " +
            "will show as not clicked yet. This can't be undone.",
            Views.Dialogs.WarningIcon, ["Clear all marks", "Cancel"], defaultButton: 1);
        if (picked == 0) App.Instance.MapMarks.Clear();
    }

    /// <summary>
    /// The "Clicked dots" group of a menu: whether clicking marks a dot and how (grayed while marking is off), hiding
    /// all the marks, and clearing them; with a station, removing its own mark too.
    /// </summary>
    public static void AddMarkItems(ItemsControl menu, MapStation? station = null)
    {
        var marks = App.Instance.MapMarks;
        Views.WidgetMenu.Section(menu, "Clicked dots");
        menu.Items.Add(Views.WidgetMenu.Toggle("Mark the dots I click", marks.Enabled, () => marks.Enabled = !marks.Enabled));
        var line = Views.WidgetMenu.Choice("With a line through the dot", !marks.UsesColor, () => marks.UsesColor = false);
        var color = Views.WidgetMenu.Choice("By changing the dot's color", marks.UsesColor, () => marks.UsesColor = true);
        line.IsEnabled = color.IsEnabled = marks.Enabled;
        menu.Items.Add(line);
        menu.Items.Add(color);
        menu.Items.Add(Views.WidgetMenu.Toggle("Hide all marks", marks.Hidden, () => marks.Hidden = !marks.Hidden));
        if (station != null && marks.IsMarked(station))
            menu.Items.Add(Views.WidgetMenu.Command("Remove the clicked mark", "\uE711", () => marks.Unmark(station)));
        var clear = Views.WidgetMenu.Command("Clear all marks…", "\uE894", ClearMarks);
        clear.IsEnabled = marks.HasAny;
        menu.Items.Add(clear);
    }

    /// <summary>The right-click menu for a station's dot, with the marks on clicked dots. Its rows sit closer than in other menus, as it's a long one.</summary>
    public static void ShowMenu(MapStation station, FrameworkElement target, IReadOnlyList<MapStation>? around)
    {
        var menu = new ContextMenu { PlacementTarget = target, Placement = PlacementMode.MousePoint };
        menu.Resources["MenuRowHeight"] = 24.0;
        menu.Resources["MenuRowTextMargin"] = new Thickness(0, 2, 16, 2);
        menu.Resources["MenuSeparatorMargin"] = new Thickness(8, 2, 8, 2);
        menu.Resources["MenuHeadingMargin"] = new Thickness(12, 4, 8, 1);
        menu.Items.Add(Views.WidgetMenu.Heading(station.Name));
        bool playing = IsPlaying(station);
        var play = Views.WidgetMenu.Command(playing ? "Stop" : "Play", playing ? "\uE71A" : "\uE768", () => PlayOrStop(station, around));
        play.FontWeight = FontWeights.SemiBold;
        menu.Items.Add(play);
        menu.Items.Add(new Separator());
        menu.Items.Add(station.InLibrary
            ? new MenuItem { Header = "Station saved", IsCheckable = true, IsChecked = true, IsEnabled = false }
            : Views.WidgetMenu.Command("Save station", "\uE74E", () => AddToLibrary(station)));
        menu.Items.Add(Views.WidgetMenu.RatingMenu(station.Saved?.Rating ?? 0, stars => Rate(station, stars)));
        if (!string.IsNullOrWhiteSpace(station.Homepage))
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(Views.WidgetMenu.Command("Open station website", "\uE774", () => Shell.OpenWebsite(station.Homepage)));
        }
        AddMarkItems(menu, station);
        menu.IsOpen = true;
    }
}
