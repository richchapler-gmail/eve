using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace maas.Data;

// One name a location goes by, with the location it names, how big that location is and what holds it; "England" is a region of the United Kingdom, in
// Europe, and "European" names Europe.
public sealed record LocationName(string Name, string Location, string Level, string Country, string Continent);

// The Locations lexicon, read from GeoNames' published files: the continents, every country and every country's first-level regions, so Locations can say which locations
// a turn names. eve-documentation/DECISIONS.md#decision-locations-are-recognized-offline-from-a-lexicon
public static class GeoNamesLocations
{
    public const string Source = "GeoNames";
    public const string License = "CC BY 4.0, GeoNames";
    public const string CountriesFile = "countryInfo.txt";
    public const string RegionsFile = "admin1CodesASCII.txt";
    public const string IngestFile = "geonames-locations.jsonl";

    public static readonly IReadOnlyList<string> Files = [CountriesFile, RegionsFile];

    public static string FileUrl(string file) => $"https://download.geonames.org/export/dump/{file}";

    public const string Continent = "continent";
    public const string Country = "country";
    public const string Region = "region";

    // GeoNames' continent codes, each with the adjective a prompt asks by, as "European countries" does.
    public static readonly IReadOnlyList<(string Code, string Name, string Adjective)> Continents =
    [
        ("AF", "Africa", "African"),
        ("AN", "Antarctica", "Antarctic"),
        ("AS", "Asia", "Asian"),
        ("EU", "Europe", "European"),
        ("NA", "North America", "North American"),
        ("OC", "Oceania", "Oceanian"),
        ("SA", "South America", "South American"),
    ];

    // A region named by a single word that is also a direction or a kind of location says where nothing is when it stands alone in a sentence.
    private static readonly HashSet<string> GenericWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "Central", "Centre", "Center", "North", "South", "East", "West", "Northern", "Southern", "Eastern", "Western", "Capital", "Coast",
        "Islands", "Lakes", "Upper", "Lower", "Middle", "Federal", "City", "Region", "Province", "District", "Interior", "Coastal", "Northeast",
        "Northwest", "Southeast", "Southwest", "Highlands", "Mountains", "Plateau", "Valley", "Lagoons", "Savanes", "Littoral"
    };

    // Every name the two files give, continents first; a name shorter than three letters or a generic one-word region is left out.
    public static IReadOnlyList<LocationName> Read(string countryInfo, string admin1Codes)
    {
        var names = new List<LocationName>();
        foreach (var (_, name, adjective) in Continents)
        {
            names.Add(new(name, name, Continent, string.Empty, name));
            names.Add(new(adjective, name, Continent, string.Empty, name));
        }

        var countries = new Dictionary<string, (string Name, string Continent)>(StringComparer.Ordinal);
        foreach (string[] fields in Rows(countryInfo).Where(fields => fields.Length > 8))
        {
            string code = fields[0], country = fields[4];
            string continent = Continents.Where(each => each.Code == fields[8]).Select(each => each.Name).FirstOrDefault() ?? string.Empty;
            if (code.Length == 0 || country.Length == 0)
                continue;
            countries[code] = (country, continent);
            names.Add(new(country, country, Country, country, continent));
        }

        foreach (string[] fields in Rows(admin1Codes).Where(fields => fields.Length > 2))
        {
            string countryCode = fields[0].Split('.')[0];
            if (!countries.TryGetValue(countryCode, out var country))
                continue;
            foreach (string name in new[] { fields[1], fields[2] }.Distinct(StringComparer.Ordinal))
                if (Kept(name))
                    names.Add(new(name, fields[1], Region, country.Name, country.Continent));
        }

        return names.Where(each => each.Name.Length >= 3).DistinctBy(each => (each.Name, each.Location, each.Level, each.Country)).ToList();
    }

    private static bool Kept(string name)
        => name.Length >= 3 && !name.All(char.IsDigit) && !(name.IndexOf(' ') < 0 && GenericWords.Contains(name));

    // GeoNames' files are tab-separated, with lines starting # as comments.
    private static IEnumerable<string[]> Rows(string text)
        => (text ?? string.Empty).Split('\n')
            .Select(line => line.TrimEnd('\r'))
            .Where(line => line.Length > 0 && !line.StartsWith('#'))
            .Select(line => line.Split('\t'));

    public const string ParserFunction = "parse_locations";

    // parse_locations' body, the one rule a location is recognized by: each word of a text against the first word of a location name, then the whole
    // name looked for in the text. A curly apostrophe is part of a word, so "Don’t" never leaves the river Don behind. eve-documentation/DECISIONS.md#decision-a-function-is-one-name-in-data-explorer-and-the-function-app
    public static string ParserBody() => $$"""
        {
        let PlaceNames = {{EveTables.Locations}} | extend FirstWord = extract(@"^(\S+)", 1, Name);
        Texts
        | mv-expand FirstWord = extract_all(@"(\p{L}[\p{L}'’\-]*)", Text) to typeof(string)
        | distinct TranscriptId, Author, Text, FirstWord
        | join kind=inner PlaceNames on FirstWord
        | where Name == FirstWord or indexof(Text, Name) >= 0
        | distinct TranscriptId, Author, Name, Location, Level, Country, Continent
        }
        """;

    public const string LookupFunction = "get_locations";

    // get_locations' body, so every reader that asks what holds a location it already has asks the same way.
    // eve-documentation/DECISIONS.md#decision-a-function-is-one-name-in-data-explorer-and-the-function-app
    public static string LookupBody() => $$"""
        {
        let Known = union
            ({{EveTables.Locations}} | project Key = tolower(Name), Location, Level, Country, Continent),
            ({{EveTables.Locations}} | project Key = tolower(Location), Location, Level, Country, Continent);
        Names
        | project Key = tolower(Name)
        | distinct Key
        | join kind=inner Known on Key
        | distinct Key, Location, Level, Country, Continent
        }
        """;

    // get_locations asked about the names given, for its Test box.
    public static string LookupQuery(IEnumerable<string> names)
        => $"let Names = datatable(Name:string) [{string.Join(", ", names.Select(KustoText.Quote))}];\n"
         + $"{LookupFunction}(Names) | project Key, Location, Level, Country, Continent";

    public const string ListLocationsFunctionName = "list_locations";

    // list_locations' answer: continents holding countries holding regions, by name, and how many names GeoNames holds of each level.
    public static System.Text.Json.Nodes.JsonObject Answer(IReadOnlyList<KustoRow> locations, IReadOnlyList<KustoRow> levels)
    {
        System.Text.Json.Nodes.JsonNode? Json(LocationNest location) => location.Holds.Count == 0
            ? new System.Text.Json.Nodes.JsonObject { ["name"] = location.Name }
            : new System.Text.Json.Nodes.JsonObject { ["name"] = location.Name, ["holds"] = new System.Text.Json.Nodes.JsonArray(location.Holds.Select(Json).ToArray()) };
        var nest = Nest((locations ?? []).Select(row => new LocationCount(row.Text("Location") ?? string.Empty, row.Text("Level") ?? string.Empty,
            row.Text("Country") ?? string.Empty, row.Text("Continent") ?? string.Empty)));
        return new System.Text.Json.Nodes.JsonObject
        {
            ["locations"] = new System.Text.Json.Nodes.JsonArray(nest.Select(Json).ToArray()),
            ["levels"] = new System.Text.Json.Nodes.JsonArray((levels ?? []).Select(row => (System.Text.Json.Nodes.JsonNode?)new System.Text.Json.Nodes.JsonObject
            {
                ["level"] = row.Text("Level") ?? string.Empty, ["names"] = row.Int("Names"),
            }).ToArray()),
        };
    }

    // Every location GeoNames holds, each once whatever names it goes by, so the Locations page can nest them all.
    public static string EveryLocationQuery => $"{EveTables.Locations} | distinct Location, Level, Country, Continent";

    // Continents, each holding its countries, each holding its regions, every level in name order; how often turns name a location is not shown.
    public static IReadOnlyList<LocationNest> Nest(IEnumerable<LocationCount> locations)
    {
        var all = locations.ToList();
        LocationNest Country(string country, string continent)
            => new(country, Ordered(all.Where(each => each.Level == "region" && each.Country == country && each.Continent == continent).Select(region => new LocationNest(region.Location, []))));
        var continents = all.Where(each => each.Level == "continent").Select(each => each.Location)
            .Concat(all.Where(each => each.Level != "continent").Select(each => each.Continent)).Where(name => name.Length > 0).Distinct();
        return Ordered(continents.Select(continent => new LocationNest(continent, Ordered(
            all.Where(each => each.Continent == continent && each.Level != "continent").Select(each => each.Level == "country" ? each.Location : each.Country)
                .Where(name => name.Length > 0).Distinct().Select(country => Country(country, continent))))));
    }

    private static IReadOnlyList<LocationNest> Ordered(IEnumerable<LocationNest> locations)
        => locations.OrderBy(each => each.Name, StringComparer.Ordinal).ToList();

    // How many names the lexicon holds of each kind, for the box's chart; none when it is not loaded.
    public static string LevelCountsQuery => $"{EveTables.LexiconGeoNames} | summarize Names = count() by Level | order by Names desc";

    // One JSON object a line, the file Import ingests.
    public static string ToJsonLines(IEnumerable<LocationName> names)
        => string.Join("\n", names.Select(each => JsonSerializer.Serialize(each)));
}

// One location GeoNames holds and what holds it.
public sealed record LocationCount(string Location, string Level, string Country, string Continent);

// A location and the locations it holds.
public sealed record LocationNest(string Name, IReadOnlyList<LocationNest> Holds);
