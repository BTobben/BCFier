using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

// Synthetic MCP server, only for tests. Never starts the viewer or reads real IFC files.
internal static class Program
{
    private static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
    private static Dictionary<string, object> Obj(object value) { return (Dictionary<string, object>)value; }
    private static object ToolResult(object value, bool error = false)
    {
        return new { content = new[] { new { type = "text", text = error ? (string)value : Json.Serialize(value) } },
            isError = error };
    }

    private static void Main()
    {
        Console.InputEncoding = Encoding.UTF8;
        Console.OutputEncoding = new UTF8Encoding(false);
        var mode = Environment.GetEnvironmentVariable("BCFIER_FAKE_MODE");
        var federation = mode != null && mode.StartsWith("federation", StringComparison.Ordinal) ? new FakeFederation(mode) : null;
        if (federation == null && !new[] { "ok", "old", "error", "partial" }.Contains(mode)) return;
        string[] paths = null;
        string line;
        while ((line = Console.ReadLine()) != null)
        {
            var request = Obj(Json.DeserializeObject(line));
            if (!request.ContainsKey("id")) continue;
            object result;
            switch ((string)request["method"])
            {
                case "initialize":
                    result = new { protocolVersion = "2025-06-18", capabilities = new { },
                        serverInfo = new { name = "fake", version = "1" } };
                    break;
                case "tools/list":
                    if (federation != null) { result = federation.Tools(); break; }
                    var properties = new Dictionary<string, object> { { "add", new { type = "boolean" } } };
                    if (mode != "old") properties.Add("paths", new { type = "array" });
                    result = new { tools = new[] {
                        new { name = "open_file", inputSchema = new { properties } },
                        new { name = "list_models", inputSchema = new { properties = new Dictionary<string, object>() } }
                    } };
                    break;
                case "tools/call":
                    var parameters = Obj(request["params"]);
                    var arguments = Obj(parameters["arguments"]);
                    if (federation != null) { result = ToolResult(federation.Call((string)parameters["name"], arguments)); break; }
                    if (Equals(parameters["name"], "open_file"))
                    {
                        if (mode == "error") { result = ToolResult("synthetic load failure", true); break; }
                        paths = ((IEnumerable)arguments["paths"]).Cast<string>().ToArray();
                        if (!Equals(arguments["add"], false) || paths.Length != 2 ||
                            !paths[1].EndsWith("bouwkundig-één.ifc", StringComparison.Ordinal))
                        {
                            result = ToolResult("unexpected batch arguments or encoding", true);
                            break;
                        }
                        result = ToolResult(new { loaded = true });
                    }
                    else
                    {
                        var loaded = paths ?? new string[0];
                        if (mode == "partial") loaded = loaded.Take(1).ToArray();
                        result = ToolResult(new { models = loaded.Select(p => new { file = Path.GetFileName(p) }).ToArray() });
                    }
                    break;
                default: throw new InvalidOperationException("Unexpected test request.");
            }
            Console.WriteLine(Json.Serialize(new { jsonrpc = "2.0", id = request["id"], result }));
        }
    }
}
