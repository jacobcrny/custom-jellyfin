using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.Watchwise.Api;

/// <summary>
/// Tracer-only stub (ticket #4): returns one hardcoded "For You" Row of
/// placeholder candidates so the injected widget can be verified end-to-end
/// without the Engine. The widget consumes the same <see cref="RowDto"/>
/// shape as <see cref="RowsController"/>, so ticket #8 only has to switch the
/// widget's URL — then this controller goes away.
/// </summary>
/// <remarks>
/// Anonymous on purpose: the payload is hardcoded, carries no user data (no
/// isolation concern), and keeps the tracer widget's fetch free of auth
/// plumbing. The real endpoint stays authenticated per ADR-0001.
/// </remarks>
[ApiController]
[Route("Watchwise")]
[AllowAnonymous]
public class StubRowsController : ControllerBase
{
    /// <summary>
    /// Number of placeholder candidates in the stub Row.
    /// </summary>
    private const int PlaceholderCount = 5;

    /// <summary>
    /// Gets the stub rows: a single hardcoded "For You" Row.
    /// </summary>
    /// <returns>One Row with placeholder candidates.</returns>
    [HttpGet("StubRows")]
    [Produces("application/json")]
    public ActionResult<IReadOnlyList<RowDto>> GetStubRows()
    {
        var candidates = new List<CandidateDto>(PlaceholderCount);
        for (var i = 1; i <= PlaceholderCount; i++)
        {
            candidates.Add(new CandidateDto(
                Guid.Empty,
                "Movie",
                $"Placeholder Item {i}",
                [],
                null,
                null));
        }

        IReadOnlyList<RowDto> rows = [new RowDto("For You", candidates)];
        return Ok(rows);
    }
}
