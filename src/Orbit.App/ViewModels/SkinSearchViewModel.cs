using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Orbit.App.Services;

namespace Orbit.App.ViewModels;

/// <summary>
/// One skin-name autocomplete box: the query text, the live suggestion list, and the selection.
///
/// This logic used to live inline in FiltersTabViewModel, wired specifically to the Blacklist input.
/// The Watchlist needed the identical behaviour, so rather than copy it, the Blacklist and the
/// Watchlist now each own an instance of this. The dropdown markup is shared the same way — see
/// SkinSuggestionItemTemplate in SettingsView.xaml — so there is exactly one implementation of both
/// the behaviour and the visuals.
/// </summary>
public sealed partial class SkinSearchViewModel(SkinCatalogService catalog) : ObservableObject
{
    /// <summary>Set while WE are writing Query (on select/clear), so filling the box doesn't
    /// immediately reopen the dropdown for the value the user just chose.</summary>
    private bool _suppressSearch;

    public ObservableCollection<SkinCatalogEntry> Suggestions { get; } = [];

    [ObservableProperty] private string _query = "";
    [ObservableProperty] private bool _isOpen;

    /// <summary>
    /// The catalog entry the user actually picked from the dropdown, or null if they typed freely.
    /// Callers that need a guaranteed-real skin (and its icon) should prefer <see cref="Resolve"/>,
    /// which also accepts a name typed out in full.
    /// </summary>
    public SkinCatalogEntry? Selected { get; private set; }

    partial void OnQueryChanged(string value)
    {
        if (_suppressSearch) return;

        // Typing invalidates any previous pick — otherwise editing the text after selecting would
        // silently keep the old skin (and its icon) attached.
        Selected = null;

        Suggestions.Clear();
        foreach (var r in catalog.Search(value.Trim())) Suggestions.Add(r);
        IsOpen = Suggestions.Count > 0;
    }

    [RelayCommand]
    private void Select(SkinCatalogEntry entry)
    {
        _suppressSearch = true;
        Query = entry.Name;
        _suppressSearch = false;

        Selected = entry;
        IsOpen = false;
        Suggestions.Clear();
    }

    /// <summary>
    /// The catalog entry for whatever is currently in the box: the explicit pick if there was one,
    /// otherwise an exact catalog lookup so a fully typed-out (or pasted) name still resolves.
    /// Null means "not a known skin".
    /// </summary>
    public SkinCatalogEntry? Resolve() => Selected ?? catalog.Find(Query);

    /// <summary>True when the catalog is loaded and can therefore be used to validate a name. When
    /// false (offline, or still loading) callers must not reject unrecognised input.</summary>
    public bool CanValidate => catalog.IsLoaded;

    public void Clear()
    {
        _suppressSearch = true;
        Query = "";
        _suppressSearch = false;

        Selected = null;
        IsOpen = false;
        Suggestions.Clear();
    }
}
