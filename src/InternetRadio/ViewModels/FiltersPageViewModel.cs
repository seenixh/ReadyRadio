using InternetRadio.Infrastructure;
using InternetRadio.Services;

namespace InternetRadio.ViewModels;

/// <summary>The "Filters" page: which stations the world map shows, and which ones the random button picks from.</summary>
public sealed class FiltersPageViewModel : ObservableObject
{
    private readonly FiltersService _filters;
    private FilterFor _use = FilterFor.Map;

    public FiltersPageViewModel(App app)
    {
        _filters = app.Filters;
        foreach (var filters in new[] { _filters.Map, _filters.Random })
            filters.Changed += (_, _) => OnPropertyChanged(nameof(Status));
    }

    /// <summary>Whose filters it shows; the same ones when it's opened again.</summary>
    public FilterFor Use
    {
        get => _use;
        set
        {
            if (Set(ref _use, value)) OnPropertyChanged(nameof(Status));
        }
    }

    /// <summary>The filters that are on: "World map: English (strict) · Canada".</summary>
    public string Status
    {
        get
        {
            var filters = _filters.For(Use);
            return (Use == FilterFor.Map ? "World map: " : "Random button: ") +
                (filters.IsOn ? filters.Words : "no filters on");
        }
    }
}
