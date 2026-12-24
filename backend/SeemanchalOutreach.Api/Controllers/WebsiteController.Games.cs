using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SeemanchalOutreach.Api.Services;

namespace SeemanchalOutreach.Api.Controllers
{
    public partial class WebsiteController
    {
        /// <summary>
        /// The QR health games (public pages under /g/): how many people opened each one, started playing, finished it
        /// and tapped WhatsApp, in total and day by day. Counted per day only, with no personal data.
        /// </summary>
        [HttpGet("games")]
        public async Task<IActionResult> Games([FromQuery] int days = 30, CancellationToken ct = default)
        {
            days = Math.Clamp(days, 1, 365);
            var from = AttendanceService.TodayIst.AddDays(-(days - 1));
            var rows = await _db.SiteEvents.AsNoTracking()
                .Where(e => e.Path.StartsWith("/g/") && e.Kind.StartsWith("game_") && e.Day >= from)
                .ToListAsync(ct);
            var games = rows.GroupBy(e => e.Path).OrderBy(g => g.Key).Select(g => new
            {
                path = g.Key,
                opened = g.Where(e => e.Kind == "game_open").Sum(e => e.Count),
                played = g.Where(e => e.Kind == "game_play").Sum(e => e.Count),
                finished = g.Where(e => e.Kind == "game_finish").Sum(e => e.Count),
                whatsapp = g.Where(e => e.Kind == "game_whatsapp").Sum(e => e.Count),
                byDay = g.GroupBy(e => e.Day).OrderBy(d => d.Key).Select(d => new
                {
                    day = d.Key.ToString("yyyy-MM-dd"),
                    opened = d.Where(e => e.Kind == "game_open").Sum(e => e.Count),
                    played = d.Where(e => e.Kind == "game_play").Sum(e => e.Count),
                    finished = d.Where(e => e.Kind == "game_finish").Sum(e => e.Count),
                    whatsapp = d.Where(e => e.Kind == "game_whatsapp").Sum(e => e.Count),
                }),
            });
            return Ok(new { from = from.ToString("yyyy-MM-dd"), games });
        }
    }
}
