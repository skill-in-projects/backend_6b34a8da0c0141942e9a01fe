using Backend.Models;
using Backend.Services;
using Microsoft.AspNetCore.Mvc;

namespace Backend.Controllers;

[ApiController]
[Route("api/support")]
public class SupportController : ControllerBase
{
    private readonly SupportStore _store;

    public SupportController(SupportStore store) => _store = store;

    [HttpGet("search")]
    public Task<IActionResult> Search([FromQuery] string? q) => Respond(async () =>
    {
        var query = (q ?? "").Trim();
        if (query.Length == 0) return Ok(new List<SearchHit>());
        return Ok(await _store.SearchAsync(query));
    });

    [HttpGet("customers/{id:int}")]
    public Task<IActionResult> GetCustomer(int id) => Respond(async () =>
    {
        var customer = await _store.GetCustomerAsync(id);
        if (customer == null) return NotFound(new { error = "Customer not found" });
        return Ok(customer);
    });

    [HttpGet("tickets/{id:int}")]
    public Task<IActionResult> GetTicket(int id) => Respond(async () =>
    {
        var ticket = await _store.GetTicketAsync(id);
        if (ticket == null) return NotFound(new { error = "Ticket not found" });
        return Ok(ticket);
    });

    private async Task<IActionResult> Respond(Func<Task<IActionResult>> action)
    {
        try
        {
            return await action();
        }
        catch (DatabaseRestingException)
        {
            return StatusCode(503, new { code = "database_resting", error = "This app is resting and will be back soon." });
        }
    }
}
