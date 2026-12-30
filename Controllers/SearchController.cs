using Backend.Models;
using Backend.Services;
using Microsoft.AspNetCore.Mvc;

namespace Backend.Controllers;

[ApiController]
[Route("api/search")]
public class SearchController : ControllerBase
{
    private readonly SupportStore _store;

    public SearchController(SupportStore store) => _store = store;

    [HttpGet]
    public async Task<IActionResult> Search([FromQuery] string? q)
    {
        try
        {
            var query = (q ?? "").Trim();
            if (query.Length == 0) return Ok(new List<SearchHit>());
            return Ok(await _store.SearchAsync(query));
        }
        catch (DatabaseRestingException)
        {
            return StatusCode(503, new { code = "database_resting", error = "This app is resting and will be back soon." });
        }
    }
}
