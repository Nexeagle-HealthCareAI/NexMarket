using System;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using SeemanchalOutreach.Api.Services;

namespace SeemanchalOutreach.Api.Controllers
{
    /// <summary>
    /// The NexMarket connector for Claude: a Model Context Protocol server over Streamable HTTP (plain JSON answers,
    /// no event stream). Claude signs in with OAuth (ClaudeConnectController) and sends the NexMarket token it got.
    /// Each tool call is a call to the CRM's own API with that token, so Claude can do exactly what the person can.
    /// </summary>
    [ApiController]
    [AllowAnonymous]
    [Route("mcp")]
    public class McpController : ControllerBase
    {
        private static readonly string[] Versions = { "2025-06-18", "2025-03-26", "2024-11-05" };
        private readonly McpLoopback _loop;
        public McpController(McpLoopback loop) { _loop = loop; }

        [HttpGet, HttpDelete]
        public IActionResult NoStream()
        {
            Response.Headers.Allow = "POST";
            return StatusCode(StatusCodes.Status405MethodNotAllowed);
        }

        [HttpPost]
        public async Task<IActionResult> Post(CancellationToken ct)
        {
            // Not signed in (or the token ended): tell Claude where to sign in.
            var bearer = Request.Headers.Authorization.ToString();
            if (User.Identity?.IsAuthenticated != true || !bearer.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            {
                ClaudeConnector.Trace("mcp", false, $"no valid token (header {(bearer.Length > 0 ? "sent" : "missing")}) · {Request.Headers.UserAgent}");
                Response.Headers.WWWAuthenticate =
                    $"Bearer resource_metadata=\"{ClaudeConnectController.Base(Request)}/.well-known/oauth-protected-resource\", scope=\"{ClaudeConnector.Scope}\"";
                return Unauthorized(new { error = "invalid_token", error_description = "Sign in to NexMarket." });
            }
            var token = bearer["Bearer ".Length..].Trim();

            JsonNode? body;
            try { body = await JsonNode.ParseAsync(Request.Body, cancellationToken: ct); }
            catch (JsonException) { return Ok(Error(null, -32700, "The request isn't valid JSON.")); }

            if (body is JsonArray batch)
            {
                var answers = new JsonArray();
                foreach (var item in batch)
                    if (item is JsonObject o && await HandleAsync(o, token, ct) is { } a) answers.Add(a);
                return answers.Count == 0 ? Accepted() : Ok(answers);
            }
            if (body is not JsonObject msg) return Ok(Error(null, -32600, "Send a JSON-RPC message."));
            var answer = await HandleAsync(msg, token, ct);
            return answer == null ? Accepted() : Ok(answer);
        }

        /// <summary>One JSON-RPC message. Notifications (no id) get no answer.</summary>
        private async Task<JsonObject?> HandleAsync(JsonObject msg, string token, CancellationToken ct)
        {
            var id = msg["id"]?.DeepClone();
            var method = msg["method"]?.GetValue<string>();
            var prms = msg["params"] as JsonObject;
            if (id == null) return null;

            switch (method)
            {
                case "initialize":
                {
                    ClaudeConnector.Trace("mcp", true, $"Claude started a session as {User.AgentIdOf()}");
                    var asked = prms?["protocolVersion"]?.GetValue<string>();
                    return Result(id, new JsonObject
                    {
                        ["protocolVersion"] = Versions.Contains(asked) ? asked : Versions[0],
                        ["capabilities"] = new JsonObject { ["tools"] = new JsonObject { ["listChanged"] = false } },
                        ["serverInfo"] = new JsonObject { ["name"] = "nexmarket", ["title"] = "NexMarket", ["version"] = "1.0.0" },
                        ["instructions"] = McpCatalog.Instructions + $" You are connected as {User.Identity?.Name} ({User.RoleOf()}) in {SeemanchalOutreach.Application.Interfaces.OrgText.Name}.",
                    });
                }
                case "ping":
                    return Result(id, new JsonObject());
                case "tools/list":
                    return Result(id, new JsonObject { ["tools"] = new JsonArray(McpCatalog.Tools.Select(t => (JsonNode)McpCatalog.Describe(t)).ToArray()) });
                case "tools/call":
                {
                    var name = prms?["name"]?.GetValue<string>();
                    var tool = McpCatalog.Find(name);
                    if (tool == null) return Error(id, -32602, $"Unknown tool: {name}");
                    var (ok, text, media) = await _loop.CallWithMediaAsync(tool, prms?["arguments"] as JsonObject, token, ct);
                    var content = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text });
                    if (media != null) foreach (var b in media.ToList()) { media.Remove(b); content.Add(b); }
                    return Result(id, new JsonObject
                    {
                        ["content"] = content,
                        ["isError"] = !ok,
                    });
                }
                case "resources/list":
                    return Result(id, new JsonObject { ["resources"] = new JsonArray() });
                case "prompts/list":
                    return Result(id, new JsonObject { ["prompts"] = new JsonArray() });
                default:
                    return Error(id, -32601, $"Method not found: {method}");
            }
        }

        private static JsonObject Result(JsonNode id, JsonObject result) => new() { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result };

        private static JsonObject Error(JsonNode? id, int code, string message) =>
            new() { ["jsonrpc"] = "2.0", ["id"] = id?.DeepClone(), ["error"] = new JsonObject { ["code"] = code, ["message"] = message } };
    }
}
