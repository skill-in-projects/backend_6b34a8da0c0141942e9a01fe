namespace Backend.Models;

public record Customer(int Id, string Name, string Product, string Region, string ContactEmail, string Notes);

public record Ticket(
    int Id,
    string Title,
    string Product,
    string Status,
    string Priority,
    string CustomerName,
    string Summary,
    string EscalatedTo);

// One row of the search result list: a customer or a ticket, labelled by Kind ("customer" or "ticket").
// MatchField is the field the word was found in ("Name" or "Title").
public record SearchHit(string Kind, int Id, string Title, string Subtitle, string MatchField);
