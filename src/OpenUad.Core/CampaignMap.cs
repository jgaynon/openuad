namespace OpenUad.Core;

public enum CampaignPlaceKind { Port, SeaArea }

public sealed record ChartCoordinate(double Longitude, double Latitude);
public sealed record CampaignPlace(string Id, string Name, CampaignPlaceKind Kind, double Longitude, double Latitude, string? OwnerId = null);
public sealed record SeaPassage(string FromId, string ToId, int Months, ChartCoordinate? Bend = null);
public sealed record SeaRoute(IReadOnlyList<SeaPassage> Legs, long Months);

/// <summary>Locations and bidirectional passages, independent of the map projection.</summary>
public sealed class CampaignMap
{
    private readonly Dictionary<string, CampaignPlace> _byId = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<SeaPassage>> _connections = new(StringComparer.Ordinal);
    public IReadOnlyList<CampaignPlace> Places { get; }
    public IReadOnlyList<SeaPassage> Passages { get; }

    public CampaignMap(IEnumerable<CampaignPlace> places, IEnumerable<SeaPassage> passages)
    {
        Places = Array.AsReadOnly(places.ToArray());
        Passages = Array.AsReadOnly(passages.ToArray());
        foreach (var place in Places)
        {
            if (place is null || string.IsNullOrWhiteSpace(place.Id) || string.IsNullOrWhiteSpace(place.Name) ||
                !Enum.IsDefined(place.Kind) || !ValidCoordinates(place.Longitude, place.Latitude) ||
                (place.OwnerId is not null && (place.Kind != CampaignPlaceKind.Port || string.IsNullOrWhiteSpace(place.OwnerId))) ||
                !_byId.TryAdd(place.Id, place))
                throw new ArgumentException("Map places need unique IDs, names and valid coordinates.", nameof(places));
            _connections.Add(place.Id, new List<SeaPassage>());
        }
        if (!Places.Any(p => p.Kind == CampaignPlaceKind.SeaArea))
            throw new ArgumentException("A campaign map needs a sea area.", nameof(places));

        foreach (var leg in Passages)
        {
            if (leg is null || leg.FromId is null || leg.ToId is null || leg.FromId == leg.ToId || leg.Months <= 0 ||
                !_connections.TryGetValue(leg.FromId, out var from) || !_connections.TryGetValue(leg.ToId, out var to) ||
                from.Any(existing => existing.ToId == leg.ToId) ||
                (leg.Bend is { } bend && !ValidCoordinates(bend.Longitude, bend.Latitude)))
                throw new ArgumentException("Passages need distinct map endpoints and a positive travel time.", nameof(passages));
            from.Add(leg);
            to.Add(leg with { FromId = leg.ToId, ToId = leg.FromId });
        }
        foreach (var exits in _connections.Values)
            exits.Sort((a, b) => StringComparer.Ordinal.Compare(a.ToId, b.ToId));
    }

    public CampaignPlace? FindPlace(string id) => _byId.GetValueOrDefault(id);

    private static bool ValidCoordinates(double longitude, double latitude) =>
        longitude is >= -180 and <= 180 && latitude is >= -90 and <= 90;

    public SeaPassage? FindPassage(string fromId, string toId) =>
        _connections.GetValueOrDefault(fromId)?.Find(leg => leg.ToId == toId);

    /// <summary>Finds the fastest route in months. Ports are endpoints so a fleet cannot transit through a port.</summary>
    public SeaRoute? FindRoute(string originId, string destinationId, string? waypointId = null)
    {
        if (waypointId is null) return FindDirectRoute(originId, destinationId);
        if (waypointId == destinationId || FindPlace(waypointId)?.Kind != CampaignPlaceKind.SeaArea ||
            FindDirectRoute(originId, waypointId, excluded: destinationId) is not { } first ||
            FindDirectRoute(waypointId, destinationId) is not { } last)
            return null;
        return new SeaRoute(Array.AsReadOnly(first.Legs.Concat(last.Legs).ToArray()), first.Months + last.Months);
    }

    private SeaRoute? FindDirectRoute(string originId, string destinationId, string? excluded = null)
    {
        if (!_byId.ContainsKey(originId) || !_byId.ContainsKey(destinationId)) return null;
        var queue = new PriorityQueue<string, (long Months, long Order)>();
        var distance = new Dictionary<string, long>(StringComparer.Ordinal) { [originId] = 0 };
        var previous = new Dictionary<string, SeaPassage>(StringComparer.Ordinal);
        long order = 0;
        queue.Enqueue(originId, (0, order++));
        while (queue.TryDequeue(out var current, out var priority))
        {
            if (distance[current] != priority.Months) continue;
            if (current == destinationId)
            {
                var legs = new List<SeaPassage>();
                while (previous.TryGetValue(current, out var leg))
                {
                    legs.Add(leg);
                    current = leg.FromId;
                }
                legs.Reverse();
                return new SeaRoute(legs.AsReadOnly(), priority.Months);
            }
            foreach (var leg in _connections[current])
            {
                if (leg.ToId == excluded) continue;
                if (leg.ToId != destinationId && _byId[leg.ToId].Kind == CampaignPlaceKind.Port) continue;
                long cost = priority.Months + leg.Months;
                if (distance.TryGetValue(leg.ToId, out long known) && cost >= known) continue;
                distance[leg.ToId] = cost;
                previous[leg.ToId] = leg;
                queue.Enqueue(leg.ToId, (cost, order++));
            }
        }
        return null;
    }
}

/// <summary>First playable region. Port and sea-area IDs can also be used in a larger map.</summary>
public static class NorthSeaCampaignMap
{
    public const string WesternPort = "west-port";
    public const string EasternPort = "east-port";
    public const string NorthSea = "north-sea";
    public const string EnglishChannel = "english-channel";
    public const string WesternApproaches = "western-approaches";

    public const string Gibraltar = "gibraltar";
    public const string Toulon = "toulon";

    private static readonly Lazy<MapCatalogue> Atlantic = new(() => ReadCatalogue("OpenUad.AtlanticMediterranean"));
    private static readonly Lazy<MapCatalogue> Intercontinental = new(() =>
        Append(Atlantic.Value, ReadCatalogue("OpenUad.Intercontinental")));
    private static readonly Lazy<CampaignMap> Catalogue = new(() =>
    {
        var world = Append(Intercontinental.Value, ReadCatalogue("OpenUad.WorldOceans"));
        return new CampaignMap(world.Places, world.Passages);
    });

    public static CampaignMap Create() => Catalogue.Value;

    internal static CampaignMap Upgrade(CampaignMap map, int version)
    {
        if (version is < 3 or > 6) return map;
        var old = version <= 4 ? Atlantic.Value : Intercontinental.Value;
        var places = version == 3 ? old.Places.Take(5) : old.Places;
        var passages = version == 3 ? old.Passages.Take(5) : old.Passages;
        return places.Count() == map.Places.Count && passages.Count() == map.Passages.Count &&
            map.Places.All(places.Contains) && map.Passages.All(passages.Contains) ? Create() : map;
    }

    private static MapCatalogue Append(MapCatalogue first, MapCatalogue second) =>
        new(first.Places.Concat(second.Places).ToArray(), first.Passages.Concat(second.Passages).ToArray());

    private static MapCatalogue ReadCatalogue(string resource)
    {
        using var stream = typeof(NorthSeaCampaignMap).Assembly.GetManifestResourceStream(resource)!;
        return System.Text.Json.JsonSerializer.Deserialize<MapCatalogue>(stream,
            new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
    }

    private sealed record MapCatalogue(CampaignPlace[] Places, SeaPassage[] Passages);
}
