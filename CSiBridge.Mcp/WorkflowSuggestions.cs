using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using static CSiBridge.Mcp.SchemaBuilder;

namespace CSiBridge.Mcp;

internal sealed class WorkflowSuggestions
{
    static readonly HashSet<string> Allowed = ["get_model_profile","query_objects","get_object_properties",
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

    internal void Register(McpServer server, ToolBaker baker, string product)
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
                return Task.FromResult<object?>(baker.Save(name,"Reviewed read-only batch",[],steps,product,createOnly:true));
            }
        });
        server.AddTool(new McpToolDef {
            Name="benchmark_tools", Toolset="inspection", ReadOnly=true,
            Description="Time a permitted inspection tool with fixed inputs. Includes UTF-8 JSON serialization. No warmup.",
            InputSchema=SchemaBuilder.Object(new(){ ["tool"]=Str("Inspection tool",Allowed.ToArray()),
                ["args"]=SchemaBuilder.Object(), ["runs"]=Int("1 to 10",3) },["tool"]),
            Handler=async a=>
            {
                var tool=(string)a["tool"]!;
                int runs=(int?)a["runs"]??3;
                if (!Allowed.Contains(tool) || runs is <1 or >10 || !server.TryGetTool(tool,out var def) || !def.ReadOnly)
                    throw new ArgumentException("Expected an enabled inspection tool and 1..10 runs");
                List<double> times=[];
                List<int> bytes=[];
                List<string> errors=[];
                for(int i=0;i<runs;i++)
                {
                    StaExecutor.Token.ThrowIfCancellationRequested();
                    var clock=Stopwatch.StartNew();
                    try
                    {
                        var result=await server.InvokeToolInternalAsync(tool,a["args"]?.DeepClone().AsObject()??new());
                        bytes.Add(JsonSerializer.SerializeToUtf8Bytes(result).Length);
                        times.Add(clock.Elapsed.TotalMilliseconds);
                    }
                    catch(Exception e) when (!StaExecutor.Token.IsCancellationRequested) { errors.Add(e.Message); }
                }
                double? P(double p)=>times.Count==0?null:times.Order().ElementAt((int)Math.Ceiling(p*times.Count)-1);
                return new { product,tool,runs,errors,bytes,elapsed_ms=times,p50_ms=P(.5),p95_ms=P(.95),p99_ms=P(.99) };
            }
        });
    }
}
