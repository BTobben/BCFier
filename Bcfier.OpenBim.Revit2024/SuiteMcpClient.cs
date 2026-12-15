using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace Bcfier.OpenBim.Revit2024
{
    // No AI, HTTP service or token handling is needed. The official MCP adapter handles
    // the local viewer connection (and starts the viewer if necessary).
    internal sealed class SuiteMcpClient : IDisposable
    {
        private readonly Process process;
        private readonly JavaScriptSerializer json = Json.Create();
        private int requestId;

        internal SuiteMcpClient(string executable)
        {
            if (!File.Exists(executable) || !string.Equals(Path.GetFileName(executable),
                "open-3d-viewer-mcp.exe", StringComparison.OrdinalIgnoreCase))
                throw new FileNotFoundException("Open BIM Suite MCP executable not found.", executable);
            process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = executable,
                    WorkingDirectory = Path.GetDirectoryName(executable),
                    UseShellExecute = false,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8,
                    CreateNoWindow = true
                }
            };
            // Do not inherit SuperCloud/prefixed mode or a development instance from the host.
            foreach (var variable in new[] { "OPENAEC_BEHEERD", "O3V_MCP_PREFIX", "O3V_INSTANCE",
                "OPENAEC_MAP", "OPENAEC_MCP_GEHEIM", "OPENAEC_MCP_POORT", "O3V_VIEWER" })
                process.StartInfo.EnvironmentVariables.Remove(variable);
            try
            {
                process.Start();
                process.ErrorDataReceived += (sender, args) => { }; // drain stderr without storing credentials
                process.BeginErrorReadLine();
                Request("initialize", new { protocolVersion = "2025-06-18", capabilities = new { },
                    clientInfo = new { name = "bcfier-openbim-revit2024", version = "0.2.0" } }, 30);
                Write(new { jsonrpc = "2.0", method = "notifications/initialized" });
            }
            catch { Dispose(); throw; }
        }

        internal void RequireTools(params string[] names)
        {
            var listed = Request("tools/list", new { }, 30);
            var available = new HashSet<string>(AsArray(listed["tools"]).Select(AsObject)
                .Select(t => Convert.ToString(t["name"])), StringComparer.Ordinal);
            var missing = names.Where(n => !available.Contains(n)).ToArray();
            if (missing.Length != 0) throw new InvalidOperationException("Installed Suite lacks required tools: " + string.Join(", ", missing));
        }

        internal void OpenFederation(string[] paths)
        {
            var listed = Request("tools/list", new { }, 30);
            var definitions = AsArray(listed["tools"]).Select(AsObject).ToArray();
            var open = definitions.FirstOrDefault(t => Named(t, "open_file", "viewer3d_open"));
            var list = definitions.FirstOrDefault(t => Named(t, "list_models", "viewer3d_list_models"));
            if (open == null || list == null)
                throw new InvalidOperationException("Installed MCP version lacks open_file/list_models.");
            var properties = AsObject(AsObject(open["inputSchema"])["properties"]);
            if (!properties.ContainsKey("paths") || !properties.ContainsKey("add"))
                throw new InvalidOperationException("Installed MCP version lacks batch federation support; update Open BIM Suite.");

            Call((string)open["name"], new { paths, add = false }, 930);
            VerifyModels(paths, (string)list["name"]);
        }

        internal void VerifyModels(string[] paths, string name = "list_models")
        {
            var result = Call(name, new { }, 60);
            var found = AsArray(result["models"]).Select(x => (string)AsObject(x)["file"])
                .OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray();
            var expected = paths.Select(Path.GetFileName).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray();
            if (!expected.SequenceEqual(found, StringComparer.OrdinalIgnoreCase))
                throw new InvalidOperationException("The viewer model list differs from the requested federation.");
        }

        private static bool Named(Dictionary<string, object> value, string first, string second)
        {
            object name;
            return value.TryGetValue("name", out name) && (Equals(name, first) || Equals(name, second));
        }

        internal Dictionary<string, object> Call(string name, object arguments, int timeout)
        {
            var result = Request("tools/call", new { name, arguments }, timeout);
            object failed;
            var texts = AsArray(result["content"]).Select(AsObject)
                .Where(c => c.ContainsKey("type") && Equals(c["type"], "text"))
                .Select(c => Convert.ToString(c["text"])).ToArray();
            if (result.TryGetValue("isError", out failed) && Equals(failed, true))
                throw new InvalidOperationException(name + ": " + string.Join("\n", texts));
            if (texts.Length != 1) throw new InvalidOperationException(name + ": unexpected MCP response.");
            return AsObject(json.DeserializeObject(texts[0]));
        }

        private Dictionary<string, object> Request(string method, object parameters, int seconds)
        {
            var id = ++requestId;
            Write(new { jsonrpc = "2.0", id, method, @params = parameters });
            var watch = Stopwatch.StartNew();
            while (watch.Elapsed < TimeSpan.FromSeconds(seconds))
            {
                var remaining = TimeSpan.FromSeconds(seconds) - watch.Elapsed;
                var read = process.StandardOutput.ReadLineAsync();
                if (remaining <= TimeSpan.Zero || !read.Wait(remaining))
                    throw new TimeoutException(method + " timed out.");
                if (read.Result == null) throw new IOException("MCP process closed its output.");
                var reply = AsObject(json.DeserializeObject(read.Result));
                object replyId;
                if (!reply.TryGetValue("id", out replyId) || !Equals(Convert.ToString(replyId), id.ToString()))
                    continue;
                object error;
                if (reply.TryGetValue("error", out error))
                    throw new InvalidOperationException(method + ": " + json.Serialize(error));
                return AsObject(reply["result"]);
            }
            throw new TimeoutException(method + " timed out.");
        }

        private void Write(object value)
        {
            // JSON-RPC is UTF-8 even when Windows is using a legacy system code page.
            var bytes = Encoding.UTF8.GetBytes(json.Serialize(value) + "\n");
            var stream = process.StandardInput.BaseStream;
            stream.Write(bytes, 0, bytes.Length);
            stream.Flush();
        }
        internal static Dictionary<string, object> AsObject(object o)
        {
            var result = o as Dictionary<string, object>;
            if (result == null) throw new InvalidDataException("Expected a JSON object in MCP response.");
            return result;
        }
        internal static IEnumerable<object> AsArray(object o)
        {
            var a = o as IEnumerable;
            if (a == null || o is string || o is IDictionary)
                throw new InvalidDataException("Expected a JSON array in MCP response.");
            return a.Cast<object>();
        }

        public void Dispose()
        {
            try
            {
                if (!process.HasExited)
                {
                    process.StandardInput.Close();
                    if (!process.WaitForExit(2000)) process.Kill();
                }
            }
            catch (InvalidOperationException) { }
            catch (IOException) { }
            catch (System.ComponentModel.Win32Exception) { }
            finally { process.Dispose(); }
        }
    }
}
