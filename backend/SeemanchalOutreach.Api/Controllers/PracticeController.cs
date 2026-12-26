using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SeemanchalOutreach.Api.Security;
using SeemanchalOutreach.Api.Services;
using SeemanchalOutreach.Application.Interfaces;

namespace SeemanchalOutreach.Api.Controllers
{
    /// <summary>
    /// The doctor, hospital and assistant names NexMarket uses on its screens, in patient messages and in Claude's
    /// work (Departments &amp; doctors → Names). Everyone signed in reads them; only an admin changes them.
    /// </summary>
    [ApiController]
    [Route("api/v1/practice")]
    [Authorize]
    public class PracticeController : ControllerBase
    {
        private readonly IAppSettings _settings;
        public PracticeController(IAppSettings settings) { _settings = settings; }

        [HttpGet]
        public IActionResult Get() => Ok(new { names = PracticeProfile.Load(_settings), defaults = PracticeProfile.Defaults(), canEdit = User.IsAdmin() });

        [HttpPut]
        public async Task<IActionResult> Save([FromBody] PracticeProfile names, CancellationToken ct)
        {
            if (!User.IsAdmin()) return StatusCode(403, new { message = "Only an admin can change the names." });
            var err = names.Problem();
            if (err != null) return BadRequest(new { message = err });
            await names.SaveAsync(_settings, User.AgentIdOf(), ct);
            return Ok(new { names = PracticeProfile.Load(_settings) });
        }
    }
}
