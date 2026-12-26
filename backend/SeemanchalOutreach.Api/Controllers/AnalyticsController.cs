using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SeemanchalOutreach.Api.Security;
using SeemanchalOutreach.Api.Services;
using SeemanchalOutreach.Application.Interfaces;

namespace SeemanchalOutreach.Api.Controllers
{
    /// <summary>Analytics: the business view (off the menu; Improve's scorecard replaces it).</summary>
    [ApiController]
    [Authorize]
    [PageAccess(Pages.Analytics)]
    [Route("api/v1/analytics")]
    public class AnalyticsController : ControllerBase
    {
        private readonly IMarketingDbContext _db;
        private readonly BusinessData _data;

        public AnalyticsController(IMarketingDbContext db, BusinessData data)
        {
            _db = db;
            _data = data;
        }

        [HttpGet("overview")]
        public async Task<IActionResult> Overview([FromQuery] int days = 30, [FromQuery] string? group = "block", CancellationToken ct = default)
        {
            var (from, to) = BusinessData.Days(days);
            var s = await _data.LoadAsync(from, to, ct);
            var by = group is "type" or "agent" or "department" ? group : "block";
            return Ok(new
            {
                overview = _data.Overview(s),
                group = by,
                breakdown = _data.Breakdown(s, by, 60),
                departments = _data.Breakdown(s, "department", 12),
                topPartners = _data.TopPartners(s, 8),
                goneQuiet = _data.GoneQuiet(s, 8),
            });
        }
    }
}
