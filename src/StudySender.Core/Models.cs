namespace StudySender.Core;

/// <summary>Druh služby, ku ktorej inštancia patrí.</summary>
/// <remarks>[ZMENA 0.8.0 AI] Ai = cieľ umelej inteligencie (pevný DICOM uzol, bez zoznamu účastníkov).</remarks>
public enum ServiceKind { Epacs = 0, Mdex = 1, T3c = 2, Ai = 3 }

/// <summary>Odkiaľ účastník pochádza. Všetko okrem <see cref="List"/> je "ručné" a synchronizácia to nedeaktivuje.</summary>
public enum Origin { List = 0, Csv = 1, Manual = 2 }

public enum RecipientFilter { All, Favorites, Recent }

/// <summary>Účastník uložený v databáze (jedna inštancia služby má vlastný zoznam).</summary>
public sealed record Participant(
    string Ae,
    string Name,
    string Short,
    string City,
    string? Host,
    int? Port,
    bool Accept,
    bool Active,
    Origin Origin,
    string Note,
    DateTimeOffset Updated)
{
    public bool IsManual => Origin != Origin.List;
}

/// <summary>Účastník prečítaný zo zoznamu (XML/CSV) pred uložením.</summary>
public sealed record ParsedParticipant(
    string Ae,
    string Name,
    string Short,
    string City,
    string? Host,
    int? Port,
    bool Accept);

public sealed record ParseResult(IReadOnlyList<ParsedParticipant> Items, int Skipped, int Duplicates);

/// <summary>Vstup pre ručné pridanie / úpravu účastníka.</summary>
public sealed record ParticipantInput(
    string Ae,
    string Name,
    string City = "",
    string? Host = null,
    int? Port = null,
    bool Active = true,
    string Note = "");

public sealed record OpResult(bool Ok, string Message)
{
    public static OpResult Success(string message = "") => new(true, message);
    public static OpResult Fail(string message) => new(false, message);
}

public sealed record RunInfo(DateTimeOffset Time, bool Ok, int Total, int Added, int Modified, int Deactivated, string Message);

public sealed record HistoryEntry(DateTimeOffset Time, string Ae, string Field, string? Old, string? New);

public sealed record RecipientRow(Participant Participant, bool Favorite, bool Recent);

public sealed record SearchResult(IReadOnlyList<RecipientRow> Rows, int TotalMatches, bool Truncated);

/// <summary>Chyba pri čítaní zoznamu účastníkov (neplatné XML a pod.). Správa je po slovensky.</summary>
public sealed class ParticipantListException(string message, Exception? inner = null) : Exception(message, inner);
