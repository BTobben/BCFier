using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;

public sealed class FakePlacedModel
{
    public string Path { get; set; }
    public double Angle { get; set; }
    public double[] Offset { get; set; }
    public double[] Map(double[] p)
    {
        double c = Math.Cos(Angle), s = Math.Sin(Angle);
        return new[] { c*p[0]-s*p[1]+Offset[0], s*p[0]+c*p[1]+Offset[1], p[2]+Offset[2] };
    }
}
internal sealed class FakeFederation
{
    private readonly string mode, state;
    private readonly JavaScriptSerializer json = new JavaScriptSerializer();
    private List<FakePlacedModel> models;
    private static readonly double[][] Points = { new[] { 0d, 0, 0 }, new[] { 3d, 0, 1 },
        new[] { 0d, 4, 2 }, new[] { 3d, 4, 3 } };
    internal FakeFederation(string mode)
    {
        this.mode = mode;
        state = Path.Combine(Environment.GetEnvironmentVariable("BCFIER_FAKE_ROOT"), "fake-session.json");
        models = File.Exists(state) ? json.Deserialize<List<FakePlacedModel>>(File.ReadAllText(state)) : new List<FakePlacedModel>();
    }
    internal object Tools() => new { tools = new[] { "open_file", "list_models", "find_elements", "place_model" }
        .Select(name => new { name, inputSchema = new { properties = new Dictionary<string, object> { { "paths", new { type = "array" } }, { "add", new { type = "boolean" } } } } }).ToArray() };
    private void Save() => File.WriteAllText(state, json.Serialize(models));
    private static FakePlacedModel Create(string path) => new FakePlacedModel { Path = path,
        Angle = 0, Offset = System.IO.Path.GetFileName(path).StartsWith("host-") ? new[] { 10d, -7, 3 } : new[] { 0d, 0, 0 } };

    internal object Call(string name, Dictionary<string, object> args)
    {
        switch (name)
        {
            case "open_file":
                models = ((IEnumerable)args["paths"]).Cast<string>().Select(Create).ToList(); Save();
                return new { loaded = true };
            case "list_models": return new { models = models.Select(m => new { file = Path.GetFileName(m.Path) }).ToArray() };
            case "find_elements":
                string guid = (string)((Dictionary<string, object>)args["where"])["GlobalId"];
                int n = int.Parse(guid);
                var model = models.SingleOrDefault(m => (n <= 4 && Path.GetFileName(m.Path).StartsWith("host-")) ||
                    (n >= 5 && n <= 8 && Path.GetFileName(m.Path) == "arch.ifc") ||
                    (n >= 9 && n <= 12 && Path.GetFileName(m.Path) == "struct.ifc"));
                return new { truncated = false, elements = model == null ? new object[0] : new object[] {
                    new { properties = new { GlobalId = guid }, bounds = new { center = model.Map(Points[(n-1)%4]) } } } };
            case "place_model":
                int index = models.FindIndex(m => Path.GetFileName(m.Path) == (string)args["model"]);
                if (index < 0) throw new InvalidOperationException("Unknown model");
                if ((string)args["action"] == "replace") models[index] = Create((string)args["path"]);
                else if ((string)args["action"] == "align" && mode != "federation-bad-align")
                {
                    var pair = ((IEnumerable)args["pairs"]).Cast<Dictionary<string, object>>().ToArray();
                    var a = Point(pair[0]["from"]); var b = Point(pair[1]["from"]);
                    var x = Point(pair[0]["to"]); var y = Point(pair[1]["to"]);
                    double angle = Math.Atan2(y[1]-x[1], y[0]-x[0]) - Math.Atan2(b[1]-a[1], b[0]-a[0]);
                    var old = models[index]; double c = Math.Cos(angle), s = Math.Sin(angle);
                    double tx = x[0] - (c*a[0]-s*a[1]), ty = x[1] - (s*a[0]+c*a[1]);
                    old.Offset = new[] { c*old.Offset[0]-s*old.Offset[1]+tx,
                        s*old.Offset[0]+c*old.Offset[1]+ty, old.Offset[2]+x[2]-a[2] };
                    old.Angle += angle;
                }
                Save(); return new { success = true };
            default: throw new InvalidOperationException("Unknown tool: " + name);
        }
    }
    private static double[] Point(object value) => ((IEnumerable)value).Cast<object>().Select(x => Convert.ToDouble(x)).ToArray();
}
