using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using static CSiBridge.Mcp.SchemaBuilder;

namespace CSiBridge.Mcp;

internal sealed class WorkflowSuggestions
{
    internal static readonly HashSet<string> Allowed = ["get_model_profile","query_objects","get_object_properties",
        "check_connectivity","get_design_summary","get_solver_diagnostics","check_load_combinations",
        "inspect_model_region","measure_distance","group_by_elevation","audit_structural_model"];
    readonly Dictionary<string,int> counts = new();
    internal void Observe(List<ToolBaker.Planned> plan)
    {
        if (plan.Count is <2 or >12 || plan.Any(p=>p.risk>Access.Read || !Allowed.Contains(p.tool))) return;
        var json=JsonSerializer.Serialize(plan.Select(p=>new BakedStep { Tool=p.tool, Args=p.args }));
        if (json.Length>16384 || json.Contains("confirm",StringComparison.OrdinalIgnoreCase) || json.Contains("{{")) return;
        lock(counts)
        {
            if (counts.Count>=64 && !counts.ContainsKey(json)) counts.Remove(counts.Keys.First());
            counts[json]=counts.GetValueOrDefault(json)+1;
        }
    }

    internal Dictionary<string,int> Repeated()
    {
        lock(counts) return counts.Where(x=>x.Value>=2).ToDictionary();
    }

    internal void Register(McpServer server, ToolBaker baker, string product) => Register(server, baker, () => product);

    internal void Register(McpServer server, ToolBaker baker, Func<string> productProvider)
    {
        server.AddTool(new McpToolDef {
            Name="list_bake_suggestions", Toolset="toolbaker", ReadOnly=true,
            Description="Preview repeated successful read-only batches in this session with literal parameters. No writes.",
            InputSchema=SchemaBuilder.Object(),
            Handler=_=>Task.FromResult<object?>(Repeated().Select(p=>new {
                steps=JsonNode.Parse(p.Key), occurrences=p.Value, writes=false }).ToArray())
        });
        server.AddTool(new McpToolDef {
            Name="accept_bake_suggestion", Toolset="toolbaker",
            Description="Save the exact reviewed steps from a session suggestion as a new local workflow. Does not execute it.",
            InputSchema=SchemaBuilder.Object(new(){ ["name"]=Str("New workflow name"),
                ["steps"]=ArrayOf("object","Copy the reviewed steps verbatim"), ["reviewed"]=Bool("Explicitly reviewed") },
                ["name","steps","reviewed"]),
            Handler=a=>
            {
                var steps=a["steps"]!.Deserialize<List<BakedStep>>()!;
                if ((bool?)a["reviewed"]!=true || !Repeated().ContainsKey(JsonSerializer.Serialize(steps)))
                    throw new ArgumentException("Review the exact repeated steps first");
                ToolBaker.Plan(server,steps,false);
                var name=(string)a["name"]!;
                if (baker.List().Any(x=>string.Equals(x.Name,name,StringComparison.OrdinalIgnoreCase)))
                    throw new ArgumentException("Name already in use");
                return Task.FromResult<object?>(baker.Save(name,"Reviewed read-only batch",[],steps,productProvider(),createOnly:true));
            }
        });
        Benchmark.Register(server, productProvider);
    }
}
